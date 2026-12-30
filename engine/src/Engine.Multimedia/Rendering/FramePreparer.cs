using System.Numerics;
using Engine.Multimedia.Assets;

namespace Engine.Multimedia.Rendering;

/// <summary>
/// Reusable CPU frame preparation: compatibility checks, transforms, depth mapping and draw order.
/// <c>Begin</c>, any number of <c>Add</c> calls, then <c>Complete</c>. Buffers are kept between
/// frames, so a warmed preparer with enough capacity allocates nothing. Not thread safe.
/// A rejected submission invalidates the whole frame: further <c>Add</c> calls,
/// <c>Complete</c> and every result throw <c>scene.frame.rejected</c> until the next <c>Begin</c>.
/// </summary>
public sealed partial class FramePreparer
{
    private const float AngleTolerance = 1e-3f;

    private readonly HashSet<string> _ids = new(StringComparer.Ordinal);
    private Submission[] _submissions = new Submission[64];
    private SortKey[] _keys = new SortKey[64];
    private GpuSprite[] _unordered = new GpuSprite[64];
    private GpuSprite[] _quads = new GpuSprite[64];
    private bool[] _selected = new bool[64];
    private int _submissionCount;
    private int _count;
    private float _far;
    private float _near;
    private Camera? _camera;
    private int _width;
    private int _height;
    private bool _complete;
    private bool _rejected;
    private bool _fieldAdded;
    private int _staticInstances;
    private int _anchorX;
    private int _anchorY;
    private Vector2 _anchorScreen;

    /// <param name="effects">The resident effect visuals; null when no effect will be submitted.</param>
    public FramePreparer(AtlasLayout atlas, EffectAtlas? effects = null)
    {
        ArgumentNullException.ThrowIfNull(atlas);
        Atlas = atlas;
        Effects = effects;
    }

    public AtlasLayout Atlas { get; }

    /// <summary>Tints of this frame; null draws every material as produced.</summary>
    public PaletteSet? Palettes { get; private set; }

    /// <summary>Instances added since <c>Begin</c> (a composed character counts once).</summary>
    public int Instances => _ids.Count + _staticInstances;

    public int QuadCount => Completed()._count;

    public int TargetWidth => Completed()._width;

    public int TargetHeight => Completed()._height;

    /// <summary>The quads in draw order, ready for upload.</summary>
    public ReadOnlySpan<GpuSprite> Quads => Completed()._quads.AsSpan(0, _count);

    public DepthInterval Interval { get; private set; }

    /// <summary>
    /// The shared sample rule of registered sprites: xy the camera target's phase in lattice pixels, z the
    /// lattice pixels per target pixel.
    /// </summary>
    internal Vector4 Registration { get; private set; }

    public PreparedSprite this[int index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)Completed()._count);
            var key = _keys[index];
            ref var submission = ref _submissions[key.Submission];
            var layer = submission.Package.LayerArray[key.Layer];
            return new PreparedSprite(submission.Id, layer.Id, layer.Priority, _quads[index]);
        }
    }

    public void Begin(Camera camera, int viewportWidth, int viewportHeight, PaletteSet? palettes = null)
    {
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(viewportWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(viewportHeight);
        if (palettes is not null && !ReferenceEquals(palettes.Materials, Atlas.Materials))
        {
            throw new MultimediaException("recolor.palette.table", "the palettes belong to another material table");
        }

        _camera = camera;
        _width = viewportWidth;
        _height = viewportHeight;
        Palettes = palettes;
        _ids.Clear();
        Array.Clear(_submissions, 0, _submissionCount);
        _submissionCount = 0;
        _count = 0;
        _far = float.PositiveInfinity;
        _near = float.NegativeInfinity;
        _complete = false;
        _rejected = false;
        _fieldAdded = false;
        _staticInstances = 0;
        var (targetX, targetY) = new ProductionLattice(camera).Project(camera.Target);
        var (floorX, floorY) = (Math.Floor(targetX), Math.Floor(targetY));
        (_anchorX, _anchorY) = ((int)floorX, (int)floorY);
        _anchorScreen = new Vector2(
            (float)((viewportWidth * 0.5) - ((targetX - floorX) * camera.Zoom)),
            (float)((viewportHeight * 0.5) - ((targetY - floorY) * camera.Zoom)));
        Registration = new Vector4(
            (float)(targetX - floorX + ProductionLattice.TieBias),
            (float)(targetY - floorY + ProductionLattice.TieBias),
            1 / camera.Zoom,
            0);
        BeginEffects();
    }

    public void Add(SpriteInstance instance)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(instance);
            Submit(instance);
        }
        catch
        {
            Reject();
            throw;
        }
    }

    internal void Reject()
    {
        _rejected = true;
        _complete = false;
    }

    private void Submit(SpriteInstance instance)
    {
        Claim(instance.Id);
        AddPart(new Submission
        {
            Id = instance.Id,
            Package = instance.Package,
            Frame = instance.Frame,
            Orientation = instance.Orientation,
            Direction = instance.Direction,
            Position = instance.Position,
            YawDegrees = instance.YawDegrees,
            Scale = instance.Scale,
            Layers = instance.Layers,
            Palette = instance.Palette,
        });
    }

    /// <summary>The camera of the begun frame, reserved for its one static field.</summary>
    internal Camera ClaimField()
    {
        ThrowIfRejected();
        if (_camera is null || _complete)
        {
            throw new MultimediaException("scene.frame.state", "Add needs Begin and must precede Complete");
        }

        if (_fieldAdded)
        {
            throw new MultimediaException("scene.field.duplicate", "a frame takes one static field");
        }

        _fieldAdded = true;
        return _camera;
    }

    internal int BegunWidth => _width;

    internal int BegunHeight => _height;

    /// <summary>A static field's sprite: its field already holds the ids unique and passes a negative part.</summary>
    internal void AddStatic(in Submission submission)
    {
        AddPart(submission);
        _staticInstances++;
    }

    /// <summary>Reserves an instance id; the parts of one composed instance share it.</summary>
    internal void Claim(string id)
    {
        ThrowIfRejected();
        if (_camera is null || _complete)
        {
            throw new MultimediaException("scene.frame.state", "Add needs Begin and must precede Complete");
        }

        if (!_ids.Add(id))
        {
            throw new MultimediaException("scene.instance.duplicate", $"instance id '{id}' is used twice");
        }
    }

    internal void AddPart(in Submission submission)
    {
        Validate(submission);
        var origin = _camera!.DepthOf(submission.Position);
        var profile = submission.Package.Profile;
        _far = MathF.Min(_far, origin + (submission.Scale * profile.DepthMin));
        _near = MathF.Max(_near, origin + (submission.Scale * profile.DepthMax));
        if (_submissionCount == _submissions.Length)
        {
            Array.Resize(ref _submissions, _submissions.Length * 2);
        }

        _submissions[_submissionCount++] = submission;
    }

    public void Complete()
    {
        ThrowIfRejected();
        if (_camera is null || _complete)
        {
            throw new MultimediaException("scene.frame.state", "Complete needs Begin");
        }

        // One unit of margin keeps the farthest sample strictly above the cleared depth.
        Interval = _submissionCount == 0 ? new DepthInterval(-1, 1) : new DepthInterval(_far - 1, _near + 1);
        var camera = _camera;
        var span = Interval.Near - Interval.Far;
        var stride = Palettes?.Stride ?? 0;
        _count = 0;
        for (var s = 0; s < _submissionCount; s++)
        {
            ref var submission = ref _submissions[s];
            var package = submission.Package;
            var resident = Atlas.Resident(package);
            var direction = submission.Direction ?? MatchingDirection(submission, camera);
            var screen = camera.WorldToScreen(submission.Position, _width, _height);
            var (sin, cos) = Trig.Degrees(submission.YawDegrees);
            var scale = camera.Zoom * submission.Scale;

            // Positive yaw about +Y is counter-clockwise on a top-down screen (y points down).
            var basis = new Vector4(cos * scale, -sin * scale, sin * scale, cos * scale);
            var depthBase = (camera.DepthOf(submission.Position) + (submission.Scale * package.Profile.DepthMin) - Interval.Far) / span;
            var depthStep = submission.Scale * (package.Profile.DepthMax - package.Profile.DepthMin) / 65535f / span;
            var paletteOffset = submission.Palette * stride;
            var layers = package.LayerArray;
            var filtered = submission.Layers is not null;
            if (filtered)
            {
                Select(package, submission.Layers!);
            }

            var first = package.IndexOf(submission.Frame, submission.Orientation, direction, 0);
            EnsureQuads(_count + layers.Length);
            for (var layer = 0; layer < layers.Length; layer++)
            {
                if (filtered && !_selected[layer])
                {
                    continue;
                }

                var index = first + layer;
                var sprite = package.Images[index];
                if (sprite.Color is null)
                {
                    continue;
                }

                var slot = resident.Slots[index];
                var recolor = resident.RecolorSlots[index];
                // A registered sprite states its crop in whole lattice pixels from the frame's anchor; every
                // one of them then shares one screen point and one sample phase.
                var placement = submission.Registered
                    ? new Vector4(
                        _anchorScreen.X,
                        _anchorScreen.Y,
                        submission.LatticeX - _anchorX + sprite.OffsetX,
                        submission.LatticeY - _anchorY + sprite.OffsetY)
                    : new Vector4(screen.X, screen.Y, sprite.OffsetX, sprite.OffsetY);
                _unordered[_count] = new GpuSprite(
                    placement,
                    basis,
                    new Vector4(sprite.Color.Width, sprite.Color.Height, slot.X, slot.Y),
                    new Vector4(slot.Page, depthBase, depthStep, submission.Registered ? 1 : 0),
                    new Vector4(recolor.X, recolor.Y, recolor.Page, paletteOffset));
                _keys[_count] = new SortKey(layers[layer].Priority, resident.LayerRanks[layer], submission.Id, submission.Part, s, layer, _count);
                _count++;
            }
        }

        // The depth test keeps the first sample drawn when depths are equal, so draw order is the
        // tie rank: higher layer priority, then ascending qualified layer id, then instance id.
        _keys.AsSpan(0, _count).Sort();
        for (var i = 0; i < _count; i++)
        {
            _quads[i] = _unordered[_keys[i].Source];
        }

        CompleteEffects();
        _complete = true;
    }

    private FramePreparer Completed()
    {
        ThrowIfRejected();
        return _complete ? this : throw new MultimediaException("scene.frame.state", "the frame has not been completed");
    }

    private void ThrowIfRejected()
    {
        if (_rejected)
        {
            throw new MultimediaException("scene.frame.rejected", "a submission to this frame was rejected; Begin a new frame");
        }
    }

    private void EnsureQuads(int count)
    {
        if (count <= _keys.Length)
        {
            return;
        }

        var capacity = (int)BitOperations.RoundUpToPowerOf2((uint)count);
        Array.Resize(ref _keys, capacity);
        Array.Resize(ref _unordered, capacity);
        _quads = new GpuSprite[capacity];
    }

    private void Select(SpritePackage package, IReadOnlyCollection<string> names)
    {
        if (package.Layers.Count > _selected.Length)
        {
            _selected = new bool[package.Layers.Count];
        }

        Array.Clear(_selected, 0, package.Layers.Count);
        if (names is IReadOnlyList<string> list)
        {
            for (var i = 0; i < list.Count; i++)
            {
                _selected[package.LayerIndex(list[i])] = true;
            }

            return;
        }

        foreach (var name in names)
        {
            _selected[package.LayerIndex(name)] = true;
        }
    }

    private void Validate(in Submission submission)
    {
        ValidatePlacement(_camera!, in submission);
        if (submission.Palette != 0 && (Palettes is null || submission.Palette < 0 || submission.Palette >= Palettes.Count))
        {
            throw new MultimediaException("recolor.palette.range", $"'{submission.Id}': palette {submission.Palette} is not in this frame's palette set");
        }

        if (submission.Layers is IReadOnlyList<string> list)
        {
            for (var i = 0; i < list.Count; i++)
            {
                _ = submission.Package.LayerIndex(list[i]);
            }
        }
    }

    /// <summary>The checks that need only the view: everything but palettes and layer names.</summary>
    internal static void ValidatePlacement(Camera camera, in Submission submission)
    {
        var package = submission.Package;
        var profile = package.Profile;
        if (!float.IsFinite(submission.Scale) || submission.Scale <= 0)
        {
            throw new MultimediaException("scene.scale", $"'{submission.Id}': scale must be positive and uniform");
        }

        if (!float.IsFinite(submission.YawDegrees) || !float.IsFinite(submission.Position.LengthSquared()))
        {
            throw new MultimediaException("scene.transform", $"'{submission.Id}': transform must be finite");
        }

        if (MathF.Abs(profile.PixelsPerUnit - camera.PixelsPerUnit) > AngleTolerance)
        {
            throw new MultimediaException("scene.incompatible.scale", $"'{submission.Id}' was produced at {profile.PixelsPerUnit} px/unit, the camera uses {camera.PixelsPerUnit}");
        }

        if (MathF.Abs(profile.ElevationDegrees - camera.ElevationDegrees) > AngleTolerance)
        {
            throw new MultimediaException("scene.incompatible.elevation", $"'{submission.Id}' was produced at elevation {profile.ElevationDegrees}, the camera uses {camera.ElevationDegrees}");
        }

        if (submission.YawDegrees % 360 != 0 && MathF.Abs(camera.ElevationDegrees - 90) > AngleTolerance)
        {
            throw new MultimediaException("scene.incompatible.yaw", $"'{submission.Id}': yaw needs an exact top-down view; oblique facing selects a produced view");
        }

        if (submission.Direction is { } direction && (direction < 0 || direction >= package.DirectionArray.Length))
        {
            throw new MultimediaException("asset.selection.range", $"'{submission.Id}': direction {direction} does not exist");
        }
    }

    internal static int MatchingDirection(in Submission submission, Camera camera)
    {
        var directions = submission.Package.DirectionArray;
        for (var i = 0; i < directions.Length; i++)
        {
            var difference = MathF.IEEERemainder(directions[i].AzimuthDegrees - camera.AzimuthDegrees, 360);
            if (MathF.Abs(difference) <= AngleTolerance)
            {
                return i;
            }
        }

        throw new MultimediaException("scene.incompatible.view", $"'{submission.Id}' has no produced view for camera azimuth {camera.AzimuthDegrees}");
    }

    internal struct Submission
    {
        public string Id;
        public int Part;
        public SpritePackage Package;
        public int Frame;
        public int Orientation;
        public int? Direction;
        public Vector3 Position;
        public float YawDegrees;
        public float Scale;
        public IReadOnlyCollection<string>? Layers;
        public int Palette;

        /// <summary>Set only for static sprites on the production lattice.</summary>
        public bool Registered;
        public int LatticeX;
        public int LatticeY;
    }

    private readonly struct SortKey(int priority, int layerRank, string id, int part, int submission, int layer, int source)
        : IComparable<SortKey>
    {
        // Higher priority first, then ascending layer rank, in one comparison.
        private readonly long _major = (((long)int.MaxValue - priority) << 31) + layerRank;
        private readonly string _id = id;
        private readonly int _part = part;

        public int Submission { get; } = submission;

        public int Layer { get; } = layer;

        public int Source { get; } = source;

        public int CompareTo(SortKey other)
        {
            var order = _major.CompareTo(other._major);
            if (order == 0)
            {
                order = string.CompareOrdinal(_id, other._id);
            }

            return order != 0 ? order : _part.CompareTo(other._part);
        }
    }
}
