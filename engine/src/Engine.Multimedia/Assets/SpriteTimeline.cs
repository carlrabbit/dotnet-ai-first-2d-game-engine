namespace Engine.Multimedia.Assets;

/// <summary>A presentation event at an authored clip time, in seconds.</summary>
public readonly record struct TimelineEvent(double TimeSeconds, string Name, string? Payload);

/// <summary>
/// The producer's authored frame schedule of one package and the events on it. Positions are clip
/// seconds; sampling takes the last frame whose timestamp is not after the position. Nothing is
/// inferred from a frame rate and no images are interpolated.
/// </summary>
public sealed class SpriteTimeline
{
    /// <summary>A "previous" event position that lies before the start, so time-zero events are included.</summary>
    public const double BeforeStart = -1;

    /// <summary>Slack for clock arithmetic only; authored timestamps are rounded to 1e-9 by the producer.</summary>
    private const double Tolerance = 1e-9;

    private readonly double[] _times;
    private readonly double[] _durations;
    private readonly TimelineEvent[] _events;

    private SpriteTimeline(double[] times, double[] durations, TimelineEvent[] events, double? duration, bool loop)
    {
        _times = times;
        _durations = durations;
        _events = events;
        IsStatic = duration is null;
        DurationSeconds = duration ?? 0;
        Loop = loop;
        FrameTimes = Array.AsReadOnly(times);
        FrameDurations = Array.AsReadOnly(durations);
        Events = Array.AsReadOnly(events);
    }

    public bool IsStatic { get; }

    public bool Loop { get; }

    public double DurationSeconds { get; }

    public int FrameCount => _times.Length;

    public IReadOnlyList<double> FrameTimes { get; }

    /// <summary>Authored hold of each frame; zero for the terminal sample and for a static package.</summary>
    public IReadOnlyList<double> FrameDurations { get; }

    /// <summary>Events in time order (authored order among equal times).</summary>
    public IReadOnlyList<TimelineEvent> Events { get; }

    /// <summary>
    /// Frame at a clip position. Before zero the first frame holds. A looping clip wraps, so its
    /// duration is frame zero again; a one-shot holds its terminal sample from its duration on.
    /// A static package is always frame zero.
    /// </summary>
    public int FrameAt(double positionSeconds)
    {
        if (!double.IsFinite(positionSeconds))
        {
            throw new MultimediaException("playback.position", "position must be finite");
        }

        if (IsStatic || positionSeconds <= 0 || DurationSeconds <= 0)
        {
            return 0;
        }

        var at = positionSeconds;
        if (Loop)
        {
            at %= DurationSeconds;
            if (at + Tolerance >= DurationSeconds)
            {
                return 0;
            }
        }

        var low = 0;
        var high = _times.Length - 1;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (_times[middle] <= at + Tolerance)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        return low;
    }

    /// <summary>
    /// Frame at a normalized progress, independent of any clock: 0 is the start, 1 the duration (the
    /// terminal sample of a one-shot, frame zero of a loop). Values outside [0, 1] are clamped.
    /// </summary>
    public int FrameAtProgress(double progress) =>
        double.IsFinite(progress)
            ? FrameAt(Math.Clamp(progress, 0, 1) * DurationSeconds)
            : throw new MultimediaException("playback.position", "progress must be finite");

    /// <summary>
    /// Event occurrences in (<paramref name="previous"/>, <paramref name="current"/>] of unwrapped
    /// clip time, over every cycle of a loop. Adjacent ranges never repeat or lose an occurrence.
    /// The result enumerates without allocating.
    /// </summary>
    public EventRange EventsBetween(double previous, double current) =>
        double.IsFinite(previous) && double.IsFinite(current)
            ? new EventRange(this, previous, current)
            : throw new MultimediaException("playback.position", "event positions must be finite");

    public readonly struct EventRange
    {
        private readonly SpriteTimeline? _timeline;
        private readonly double _previous;
        private readonly double _current;

        internal EventRange(SpriteTimeline timeline, double previous, double current)
        {
            _timeline = timeline;
            _previous = previous;
            _current = current;
        }

        public Enumerator GetEnumerator() => new(_timeline, _previous, _current);
    }

    public struct Enumerator
    {
        private readonly TimelineEvent[] _events;
        private readonly double _previous;
        private readonly double _current;
        private readonly double _period;
        private readonly long _lastCycle;
        private long _cycle;
        private int _index;

        internal Enumerator(SpriteTimeline? timeline, double previous, double current)
        {
            _events = timeline?._events ?? [];
            _previous = previous;
            _current = current;
            var loop = timeline is { Loop: true, DurationSeconds: > 0 };
            _period = loop ? timeline!.DurationSeconds : 0;

            // One cycle earlier than the range, so an event authored at the loop endpoint is not missed.
            _cycle = loop ? Math.Max(0, (long)Math.Floor(previous / _period) - 1) : 0;
            _lastCycle = loop ? (long)Math.Floor(Math.Max(0, current) / _period) : 0;
            _index = -1;
            Current = default;
        }

        /// <summary>The occurrence; its time is unwrapped clip time.</summary>
        public TimelineEvent Current { get; private set; }

        public bool MoveNext()
        {
            if (_events.Length == 0 || _current <= _previous)
            {
                return false;
            }

            while (_cycle <= _lastCycle)
            {
                while (++_index < _events.Length)
                {
                    var time = _events[_index].TimeSeconds + (_cycle * _period);
                    if (time > _previous && time <= _current)
                    {
                        Current = _events[_index] with { TimeSeconds = time };
                        return true;
                    }
                }

                _index = -1;
                _cycle++;
            }

            return false;
        }
    }

    /// <summary>Validates an authored schedule. <paramref name="duration"/> is null for a static package.</summary>
    public static SpriteTimeline Create(
        IReadOnlyList<double> times,
        IReadOnlyList<double?> durations,
        IEnumerable<TimelineEvent> events,
        double? duration,
        bool loop)
    {
        ArgumentNullException.ThrowIfNull(times);
        ArgumentNullException.ThrowIfNull(durations);
        ArgumentNullException.ThrowIfNull(events);
        const double Join = 1e-6;
        static MultimediaException Bad(string why) => new("asset.timeline", why);

        if (times.Count == 0 || times.Count != durations.Count)
        {
            throw Bad("a package needs at least one frame");
        }

        if (duration is null)
        {
            if (times.Count != 1 || times[0] != 0 || durations[0] is not null || loop)
            {
                throw Bad("a static package is one untimed, non-looping frame at time zero");
            }
        }
        else
        {
            var total = duration.Value;
            if (!double.IsFinite(total) || total < 0)
            {
                throw Bad("duration must be finite and not negative");
            }

            for (var i = 0; i < times.Count; i++)
            {
                if (durations[i] is not { } hold || !double.IsFinite(hold) || hold < 0 || !double.IsFinite(times[i]))
                {
                    throw Bad($"frame {i} needs a finite time and a non-negative duration");
                }

                if (i == 0 ? times[0] != 0 : times[i] <= times[i - 1])
                {
                    throw Bad($"frame {i} is not ordered after time zero and its predecessor");
                }

                var end = i + 1 < times.Count ? times[i + 1] : total;
                if (Math.Abs(times[i] + hold - end) > Join)
                {
                    throw Bad($"frame {i} does not end where the next one starts");
                }
            }

            if (loop && (total <= 0 || times[^1] >= total))
            {
                throw Bad("a loop has a positive duration and no terminal duplicate");
            }

            if (!loop && Math.Abs(times[^1] - total) > Join)
            {
                throw Bad("a one-shot ends with its terminal sample");
            }
        }

        var limit = duration ?? 0;
        var ordered = events.ToArray();
        if (ordered.Any(e => !double.IsFinite(e.TimeSeconds) || e.TimeSeconds < 0 || e.TimeSeconds > limit + Join || string.IsNullOrEmpty(e.Name)))
        {
            throw Bad("events need a name and a time inside the clip");
        }

        // Stable: authored order is kept among equal times.
        return new SpriteTimeline(
            [.. times],
            [.. durations.Select(d => d ?? 0)],
            [.. ordered.OrderBy(e => e.TimeSeconds)],
            duration,
            loop);
    }
}
