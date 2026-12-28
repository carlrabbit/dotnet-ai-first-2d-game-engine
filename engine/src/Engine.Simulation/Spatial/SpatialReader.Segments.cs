namespace Engine.Simulation;

/// <summary>Finite segment obstruction by the role geometry of bodies.</summary>
public readonly ref partial struct SpatialReader
{
    /// <summary>
    /// Whether the segment passes through <paramref name="role"/> geometry of any body other than the two
    /// ignored ones. A zero length segment is never obstructed; touching an exterior face is clear.
    /// </summary>
    public bool IsObstructed(
        WorldPosition from, WorldPosition to, int role, SegmentScratch scratch, EntityId ignore = default, EntityId alsoIgnore = default) =>
        TryFindObstruction(from, to, role, scratch, out _, ignore, alsoIgnore);

    /// <summary>As <see cref="IsObstructed"/>, naming one obstructing body, not necessarily the nearest.</summary>
    public bool TryFindObstruction(
        WorldPosition from,
        WorldPosition to,
        int role,
        SegmentScratch scratch,
        out EntityId blocker,
        EntityId ignore = default,
        EntityId alsoIgnore = default)
    {
        ArgumentNullException.ThrowIfNull(scratch);
        blocker = default;
        if ((uint)role >= (uint)Catalog.Roles.Count)
        {
            throw _frame.Fail("spatial.role", $"'{_store.Name}' has roles 0 to {Catalog.Roles.Count - 1}.");
        }

        if (from == to)
        {
            return false;
        }

        scratch.Begin();
        var search = new Segment(from, to, role, ignore, alsoIgnore);
        var journal = _frame.ActiveJournal(_store);

        // One centimetre of slack around the segment covers rounding; bounds are whole centimetres.
        long minZ = (long)Math.Min(from.Z, to.Z) - 1, maxZ = (long)Math.Max(from.Z, to.Z) + 1;
        int firstRow = _index.CellOf(minZ), lastRow = _index.CellOf(maxZ);
        var rows = (long)lastRow - firstRow + 1;
        var columns = (long)_index.CellOf((long)Math.Max(from.X, to.X) + 1) - _index.CellOf((long)Math.Min(from.X, to.X) - 1) + 1;

        // A segment crosses at most about rows + columns cells; past the population a walk over bodies is cheaper.
        if (rows + columns > Math.Max(64, _store.ValueCount))
        {
            return ScanSegment(in search, journal is not null, scratch, out blocker);
        }

        double ax = from.X, az = from.Z, dx = (double)to.X - from.X, dz = (double)to.Z - from.Z;
        var size = _index.CellSize;
        for (var z = (long)firstRow; z <= lastRow; z++)
        {
            double t0 = 0, t1 = 1;
            if (!SegmentGeometry.Clip(ref t0, ref t1, az, dz, ((double)z * size) - 1, ((double)(z + 1) * size) + 1))
            {
                continue;
            }

            double xa = ax + (dx * t0), xb = ax + (dx * t1);
            var first = _index.CellOf((long)Math.Floor(Math.Min(xa, xb)) - 1);
            var last = _index.CellOf((long)Math.Ceiling(Math.Max(xa, xb)) + 1);
            for (var x = (long)first; x <= last; x++)
            {
                scratch.CellsVisited++;
                if (!_index.TryGetCell((int)x, (int)z, out var node))
                {
                    continue;
                }

                for (; node >= 0; node = _index.NodeAt(node).Next)
                {
                    var key = _index.NodeAt(node).Key;
                    if (!scratch.Mark(key) || (journal is not null && _store.TouchedRef(key) != 0))
                    {
                        continue;
                    }

                    if (Obstructs(in search, key, _index.EntryAt(key).Bounds, scratch, out blocker))
                    {
                        return true;
                    }
                }
            }
        }

        foreach (var key in _index.Oversize)
        {
            if ((journal is null || _store.TouchedRef(key) == 0) &&
                Obstructs(in search, key, _index.EntryAt(key).Bounds, scratch, out blocker))
            {
                return true;
            }
        }

        // Touched keys as they are now; the committed entries above were skipped.
        for (var i = 0; journal is not null && i < journal.Count; i++)
        {
            var key = journal.KeyAt(i);
            var slot = _store.SlotOf(key);
            if (slot < 0)
            {
                continue;
            }

            Evaluate(in _store.ValueRef(slot), out var bounds);
            if (Obstructs(in search, key, bounds, scratch, out blocker))
            {
                return true;
            }
        }

        return false;
    }

    private bool ScanSegment(in Segment search, bool staged, SegmentScratch scratch, out EntityId blocker)
    {
        scratch.Scans++;
        blocker = default;
        for (var slot = 0; slot < _store.ValueCount; slot++)
        {
            var key = _store.OwnerAt(slot).Index;
            SpatialBounds bounds;
            if (staged && _store.TouchedRef(key) != 0)
            {
                Evaluate(in _store.ValueRef(slot), out bounds);
            }
            else
            {
                bounds = _index.EntryAt(key).Bounds;
            }

            if (Obstructs(in search, key, bounds, scratch, out blocker))
            {
                return true;
            }
        }

        return false;
    }

    private bool Obstructs(in Segment search, int key, in SpatialBounds bounds, SegmentScratch scratch, out EntityId blocker)
    {
        blocker = default;
        var slot = _store.SlotOf(key);
        var id = _store.OwnerAt(slot);
        if (id == search.Ignore || id == search.AlsoIgnore)
        {
            return false;
        }

        scratch.Candidates++;
        if (!SegmentGeometry.Meets(in search.From, in search.To, in bounds))
        {
            return false;
        }

        ref var body = ref _store.ValueRef(slot);
        scratch.ShapeTests++;
        if (!SegmentGeometry.Blocks(in search.From, in search.To, in body, Catalog.Find(body.Definition, body.State)!, search.Role))
        {
            return false;
        }

        blocker = id;
        return true;
    }

    private readonly struct Segment(WorldPosition from, WorldPosition to, int role, EntityId ignore, EntityId alsoIgnore)
    {
        public readonly WorldPosition From = from;
        public readonly WorldPosition To = to;
        public readonly int Role = role;
        public readonly EntityId Ignore = ignore;
        public readonly EntityId AlsoIgnore = alsoIgnore;
    }
}
