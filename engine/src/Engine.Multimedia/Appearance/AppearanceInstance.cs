using System.Numerics;
using Engine.Multimedia.Assets;
using Engine.Multimedia.Rendering;

namespace Engine.Multimedia.Appearance;

/// <summary>
/// The compact presentation state of one character or object: selected variants, visibility,
/// motion, clock and placement. The game decides them; this type samples and submits. Allocate one
/// per presented entity; no member allocates afterwards except to report an error.
/// </summary>
public sealed class AppearanceInstance
{
    private readonly int[] _variants;
    private readonly bool[] _hidden;
    private Playback _playback;
    private SharedTimeline? _shared;
    private string _setId = string.Empty;
    private string _role = string.Empty;
    private double _offset;
    private int _seeks;
    private int _class;
    private double _eventPosition = SpriteTimeline.BeforeStart;
    private double? _progress;

    public AppearanceInstance(string id, AppearanceDefinition definition, ReadOnlySpan<int> variants, int motion, double now)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        ArgumentNullException.ThrowIfNull(definition);
        Id = id;
        Definition = definition;
        _class = definition.Validate(variants, motion);
        _variants = variants.ToArray();
        _hidden = new bool[_variants.Length];
        Motion = motion;
        _playback = Playback.Start(now);
    }

    /// <summary>Stable instance id, the last tie rank of its sprites.</summary>
    public string Id { get; }

    public AppearanceDefinition Definition { get; }

    public int Motion { get; private set; }

    public Vector3 Position { get; set; }

    public float Scale { get; set; } = 1;

    /// <summary>Facing of an exact top-down view.</summary>
    public float YawDegrees { get; set; }

    /// <summary>Facing of an oblique view: a produced direction; null follows the camera.</summary>
    public int? Direction { get; set; }

    /// <summary>Produced whole-target orientation.</summary>
    public int Orientation { get; set; }

    public int Palette { get; set; }

    public SpriteTimeline Timeline => Definition.Class(_class).Timeline;

    /// <summary>True from a successful <see cref="TryJoin"/> until the next <see cref="Play"/>.</summary>
    public bool IsSynchronized => _shared is not null;

    public bool IsPaused => _shared?.IsPaused ?? _playback.IsPaused;

    public double Rate => _shared?.Rate ?? _playback.Rate;

    public int Variant(int component) => _variants[component];

    /// <summary>
    /// Replaces one component (-1 removes it) keeping the current phase. An incompatible choice
    /// throws and leaves the instance unchanged.
    /// </summary>
    public void SetVariant(int component, int variant)
    {
        if ((uint)component >= (uint)_variants.Length)
        {
            throw new MultimediaException("appearance.unknown", $"'{Definition.Name}' has no component index {component}");
        }

        var next = Definition.Validate(_variants, Motion, component, variant);
        KeepMembership(next);
        _class = next;
        _variants[component] = variant;
    }

    /// <summary>Replaces the whole selection atomically, keeping the current phase.</summary>
    public void SetVariants(ReadOnlySpan<int> variants)
    {
        var next = Definition.Validate(variants, Motion);
        KeepMembership(next);
        _class = next;
        variants.CopyTo(_variants);
    }

    /// <summary>Hides or shows a selected component without affecting its selection or the phase.</summary>
    public void SetVisible(int component, bool visible) => _hidden[component] = !visible;

    public bool IsVisible(int component) => !_hidden[component];

    /// <summary>
    /// Starts a motion at a clip position on the presentation clock. Events at time zero are
    /// reported when starting at zero; a later start position does not replay earlier events.
    /// A synchronized participant leaves its shared timeline.
    /// </summary>
    public void Play(int motion, double now, double position = 0, double rate = 1)
    {
        var next = Definition.Validate(_variants, motion);
        var playback = Playback.Start(now, position, rate);
        if (position < 0)
        {
            throw new MultimediaException("playback.position", "a start position must not be negative");
        }

        (_class, Motion, _playback, _progress, _shared) = (next, motion, playback, null, null);
        _eventPosition = position == 0 ? SpriteTimeline.BeforeStart : position;
    }

    public void Pause(double now)
    {
        Independent();
        _playback.Pause(now);
    }

    public void Resume(double now)
    {
        Independent();
        _playback.Resume(now);
    }

    /// <summary>Moves to a clip position. Events passed over, or at the target, are not replayed.</summary>
    public void Seek(double now, double position)
    {
        Independent();
        if (!(position >= 0))
        {
            throw new MultimediaException("playback.position", "a seek position must not be negative");
        }

        _playback.Seek(now, position);
        _eventPosition = position;
        _progress = null;
    }

    public void SetRate(double now, double rate)
    {
        Independent();
        _playback.SetRate(now, rate);
    }

    /// <summary>Samples by normalized progress instead of the clock until the next Play or Seek.</summary>
    public void SetProgress(double progress)
    {
        Independent();
        _progress = double.IsFinite(progress)
            ? Math.Clamp(progress, 0, 1)
            : throw new MultimediaException("playback.position", "progress must be finite");
    }

    public double PositionAt(double now) =>
        _shared is { } shared ? shared.TimeAt(now) + _offset
        : _progress is { } progress ? progress * Timeline.DurationSeconds
        : _playback.PositionAt(now);

    public int FrameAt(double now) => Timeline.FrameAt(PositionAt(now));

    /// <summary>
    /// Events passed since the previous call, up to and including the current position, and
    /// advances past them. Progress-driven sampling reports none. An instance that was not asked
    /// for a long time reports every occurrence of the gap, however many loops that is.
    /// </summary>
    public SpriteTimeline.EventRange EventsSince(double now)
    {
        if (_progress is not null)
        {
            return default;
        }

        if (_shared is { } shared && shared.Seeks != _seeks)
        {
            (_seeks, _eventPosition) = (shared.Seeks, shared.SeekTime + _offset);
        }

        var current = PositionAt(now);
        if (current <= _eventPosition)
        {
            return default;
        }

        var range = Timeline.EventsBetween(_eventPosition, current);
        _eventPosition = current;
        return range;
    }

    /// <summary>
    /// Joins an authored interaction on a shared timeline: the clip position is shared time minus
    /// the authored start offset, and <paramref name="anchor"/> is the origin of the shared frame.
    /// While joined, playback is controlled through the timeline only; the instance's own pause,
    /// resume, seek, rate and progress members throw <c>sync.controlled</c>. A standalone participant is
    /// placed at its authored position in its produced orientation; a composed package is already
    /// placed and only takes the anchor. Returns false, changing nothing, when the selection has no
    /// such membership: play concurrently or show a static target instead.
    /// </summary>
    public bool TryJoin(int motion, string setId, string role, Vector3 anchor, SharedTimeline timeline, double now)
    {
        ArgumentNullException.ThrowIfNull(timeline);
        var next = Definition.Validate(_variants, motion);
        if (Find(next, setId, role) is not { } membership)
        {
            return false;
        }

        if (!membership.Composed && membership.Orientation < 0)
        {
            throw new MultimediaException(
                "sync.orientation.unavailable",
                $"'{Id}': the profile produced no orientation for the authored rotation {membership.Rotation} of '{role}'");
        }

        var position = timeline.TimeAt(now) + membership.Offset;
        (_class, Motion, _shared, _progress) = (next, motion, timeline, null);
        (_setId, _role, _offset, _seeks) = (setId, role, membership.Offset, timeline.Seeks);

        // Joining late does not replay what already happened on the shared timeline.
        _eventPosition = position <= 0 ? SpriteTimeline.BeforeStart : position;
        if (membership.Composed)
        {
            Position = anchor;
        }
        else
        {
            Position = anchor + (membership.Position * Scale);
            Orientation = membership.Orientation;
            YawDegrees = 0;
        }

        return true;
    }

    private AppearanceDefinition.Membership? Find(int motionClass, string setId, string role)
    {
        AppearanceDefinition.Membership? found = null;
        foreach (var membership in Definition.Class(motionClass).Memberships)
        {
            if (membership.SetId != setId || membership.Role != role)
            {
                continue;
            }

            if (found is { } first && Math.Abs(first.Offset - membership.Offset) > 1e-9)
            {
                throw new MultimediaException("sync.composed.inconsistent", $"'{Id}': role '{role}' of '{setId}' has two different timelines");
            }

            found = membership;
        }

        return found;
    }

    /// <summary>A replacement while joined must keep the same timeline and placement.</summary>
    private void KeepMembership(int next)
    {
        if (_shared is null || next == _class)
        {
            return;
        }

        var current = Find(_class, _setId, _role)!.Value;
        if (Find(next, _setId, _role) is not { } replacement || !replacement.Equals(current))
        {
            throw new MultimediaException(
                "sync.membership.changed",
                $"'{Id}': the replacement does not keep role '{_role}' of '{_setId}'; leave the interaction with Play first");
        }
    }

    private void Independent()
    {
        if (_shared is not null)
        {
            throw new MultimediaException("sync.controlled", $"'{Id}' follows a shared timeline; control that timeline, or Play to leave it");
        }
    }

    /// <summary>
    /// Submits the visible components, sampled at <paramref name="now"/>, to a frame. A rejected
    /// submission invalidates the frame until its next <c>Begin</c>.
    /// </summary>
    public void AddTo(FramePreparer frame, double now)
    {
        ArgumentNullException.ThrowIfNull(frame);
        try
        {
            Submit(frame, now);
        }
        catch
        {
            frame.Reject();
            throw;
        }
    }

    private void Submit(FramePreparer frame, double now)
    {
        var index = FrameAt(now);
        frame.Claim(Id);
        for (var c = 0; c < _variants.Length; c++)
        {
            if (_variants[c] < 0 || _hidden[c])
            {
                continue;
            }

            frame.AddPart(new FramePreparer.Submission
            {
                Id = Id,
                Part = c,
                Package = Definition.Package(c, _variants[c], Motion),
                Frame = index,
                Orientation = Orientation,
                Direction = Direction,
                Position = Position,
                YawDegrees = YawDegrees,
                Scale = Scale,
                Palette = Palette,
            });
        }
    }
}
