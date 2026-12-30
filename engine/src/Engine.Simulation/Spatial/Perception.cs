namespace Engine.Simulation;

/// <summary>
/// One authored way of sensing. Range is the horizontal distance between positions, in centimetres. The field
/// of view is the full horizontal angle around the observer's facing. <see cref="ObstructionRole"/> names the
/// geometry that blocks it, in the bodies' and the static field's catalogs; null means nothing does.
/// Heights are added to the observer's and the target's positions.
/// </summary>
public sealed record Sense(
    string Name,
    int Range,
    uint Categories = SpatialReader.AllCategories,
    float FieldOfViewDegrees = 360,
    string? ObstructionRole = null,
    int EyeHeight = 0,
    int TargetHeight = 0);

/// <summary>
/// Who senses, from where and facing what. <see cref="Facing"/> is the direction of local +X turned by that
/// yaw: at 0 it is world +X, at 90 it is world -Z. <see cref="Id"/> is left out of its own results.
/// </summary>
public readonly record struct Observer(EntityId Id, WorldPosition Position, Yaw Facing);

/// <summary>A detached fact of one evaluation: what was sensed, and where it was then.</summary>
public readonly record struct Detection(EntityId Target, WorldPosition Position, ulong DistanceSquared);

/// <summary>
/// Caller-owned working storage of one sensory evaluation at a time, with its latest detections and
/// accumulating work counters. Buffers keep their largest size.
/// </summary>
public sealed class PerceptionScratch
{
    private static readonly Comparison<Detection> Nearest = static (a, b) =>
        a.DistanceSquared != b.DistanceSquared ? a.DistanceSquared.CompareTo(b.DistanceSquared) : a.Target.Index.CompareTo(b.Target.Index);

    private Detection[] _detections = new Detection[16];
    private int _count;

    public SpatialResults Candidates { get; } = new();

    public SegmentScratch Segments { get; } = new();

    /// <summary>The detections of the latest evaluation, nearest first, ties by entity index.</summary>
    public ReadOnlySpan<Detection> Detections => _detections.AsSpan(0, _count);

    public int Capacity => _detections.Length;

    /// <summary>Candidate queries run.</summary>
    public long Queries { get; internal set; }

    /// <summary>Bodies those queries examined in their broad phase.</summary>
    public long Examined { get; internal set; }

    /// <summary>Segment obstruction tests run, one per candidate that passed range and field of view.</summary>
    public long SightTests { get; internal set; }

    /// <summary>Detections produced.</summary>
    public long Detected { get; internal set; }

    public void ResetCounters()
    {
        (Queries, Examined, SightTests, Detected) = (0, 0, 0, 0);
        Segments.ResetCounters();
    }

    internal void Clear() => _count = 0;

    internal void Add(in Detection detection)
    {
        if (_count == _detections.Length)
        {
            Array.Resize(ref _detections, checked(_count * 2));
        }

        _detections[_count++] = detection;
        Detected++;
    }

    internal void Sort() => _detections.AsSpan(0, _count).Sort(Nearest);
}

/// <summary>Sensory candidate queries with authored filters, and obstruction by bodies and static content together.</summary>
public readonly ref partial struct SpatialReader
{
    /// <summary>
    /// Fills <see cref="PerceptionScratch.Detections"/> with the bodies the sense reaches now. The result
    /// is what is currently perceived: it says nothing about what is known or what can be done, and a body
    /// missing from it is not evidence that it is gone.
    /// </summary>
    public void Perceive(in Observer observer, Sense sense, StaticPhysicalField? statics, PerceptionScratch scratch)
    {
        ArgumentNullException.ThrowIfNull(sense);
        ArgumentNullException.ThrowIfNull(scratch);
        Check(sense);
        scratch.Clear();
        var candidates = scratch.Candidates;
        QueryRadius(observer.Position, sense.Range, candidates, sense.Categories);
        scratch.Queries++;
        scratch.Examined += candidates.Examined;
        var view = new View(in observer, sense);
        for (var i = 0; i < candidates.Count; i++)
        {
            var id = candidates.Items[i];
            if (id == observer.Id)
            {
                continue;
            }

            var position = _store.ValueRef(_store.SlotOf(id.Index)).Position;
            if (!view.Covers(position, out var distance))
            {
                continue;
            }

            if (sense.ObstructionRole is { } role)
            {
                scratch.SightTests++;
                if (IsObstructed(Raised(observer.Position, sense.EyeHeight), Raised(position, sense.TargetHeight), role, statics, scratch.Segments, observer.Id, id))
                {
                    continue;
                }
            }

            scratch.Add(new Detection(id, position, distance));
        }

        scratch.Sort();
    }

    /// <summary>
    /// Whether the sense reaches a point: in range, in view and unobstructed. With no detection of a subject
    /// this is what lets a game record that it was not at a place; nondetection alone does not.
    /// </summary>
    public bool CanSense(
        in Observer observer, Sense sense, WorldPosition point, StaticPhysicalField? statics, PerceptionScratch scratch, EntityId ignore = default)
    {
        ArgumentNullException.ThrowIfNull(sense);
        ArgumentNullException.ThrowIfNull(scratch);
        Check(sense);
        if (!new View(in observer, sense).Covers(point, out _))
        {
            return false;
        }

        if (sense.ObstructionRole is not { } role)
        {
            return true;
        }

        scratch.SightTests++;
        return !IsObstructed(Raised(observer.Position, sense.EyeHeight), Raised(point, sense.TargetHeight), role, statics, scratch.Segments, observer.Id, ignore);
    }

    /// <summary>
    /// Obstruction of a role, by name, by these bodies or by static content. Static placements cannot be
    /// ignored: only the named bodies are.
    /// </summary>
    public bool IsObstructed(
        WorldPosition from,
        WorldPosition to,
        string role,
        StaticPhysicalField? statics,
        SegmentScratch scratch,
        EntityId ignore = default,
        EntityId alsoIgnore = default) =>
        (statics is not null && statics.IsObstructed(from, to, statics.Catalog.Role(role), scratch)) ||
        IsObstructed(from, to, Catalog.Role(role), scratch, ignore, alsoIgnore);

    private static WorldPosition Raised(WorldPosition position, int height) =>
        position with { Y = Saturate((long)position.Y + height) };

    private void Check(Sense sense)
    {
        if (sense.Range < 0 || !(sense.FieldOfViewDegrees > 0 && sense.FieldOfViewDegrees <= 360))
        {
            throw _frame.Fail("perception.sense", $"'{sense.Name}' needs a range of at least 0 and a field of view in (0, 360] degrees.");
        }
    }

    /// <summary>Range and field of view of one observer, without obstruction.</summary>
    private readonly struct View
    {
        private const double Slack = 1e-9;

        private readonly WorldPosition _origin;
        private readonly ulong _range;
        private readonly double _forwardX;
        private readonly double _forwardZ;
        private readonly double _minCosine;
        private readonly bool _all;

        public View(in Observer observer, Sense sense)
        {
            _origin = observer.Position;
            _range = (ulong)sense.Range;
            _all = sense.FieldOfViewDegrees >= 360;
            (_forwardX, _forwardZ) = SpatialGeometry.Rotate(SpatialGeometry.Turn(observer.Facing.Degrees), 1, 0);
            _minCosine = Math.Cos(sense.FieldOfViewDegrees * Math.PI / 360);
        }

        public bool Covers(WorldPosition point, out ulong distanceSquared)
        {
            long dx = (long)point.X - _origin.X, dz = (long)point.Z - _origin.Z;
            ulong ax = (ulong)Math.Abs(dx), az = (ulong)Math.Abs(dz);
            distanceSquared = 0;
            if (ax > _range || az > _range)
            {
                return false;
            }

            // Both are at most the range, so below 2^31: the sum fits.
            distanceSquared = (ax * ax) + (az * az);
            if (distanceSquared > _range * _range)
            {
                return false;
            }

            return _all || distanceSquared == 0 ||
                (dx * _forwardX) + (dz * _forwardZ) >= (_minCosine - Slack) * Math.Sqrt(distanceSquared);
        }
    }
}
