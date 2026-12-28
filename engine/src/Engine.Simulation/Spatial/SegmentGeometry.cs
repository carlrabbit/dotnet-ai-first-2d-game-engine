namespace Engine.Simulation;

/// <summary>
/// Whether a finite segment runs through the interior of placed role geometry: the occupied cells of one map,
/// extruded over one elevation interval. Cells are tested in the body's local frame.
/// </summary>
internal static class SegmentGeometry
{
    private const double Tolerance = SpatialGeometry.Tolerance;

    /// <summary>Rounding slack of faces shared by two occupied cells, so that nothing slips through a seam.</summary>
    private const double Seam = 1e-6;

    /// <summary>
    /// True when more than <see cref="SpatialGeometry.Tolerance"/> of the segment lies deeper than that
    /// inside the geometry. Running along or touching an exterior face is clear; a face with occupied cells on
    /// both sides is interior.
    /// </summary>
    public static bool Blocks(in WorldPosition from, in WorldPosition to, in SpatialBody body, CompiledState state, int role)
    {
        var geometry = state.Geometry[role];
        if (geometry.Mask is not { Count: > 0 } mask)
        {
            return false;
        }

        // Differences of 32 bit coordinates are exact, and stay so after conversion.
        double ax = (long)from.X - body.Position.X, ay = (long)from.Y - body.Position.Y, az = (long)from.Z - body.Position.Z;
        double bx = (long)to.X - body.Position.X, by = (long)to.Y - body.Position.Y, bz = (long)to.Z - body.Position.Z;
        var turn = SpatialGeometry.Turn(-((double)body.Yaw.Degrees - state.BakedYaw));
        (ax, az) = SpatialGeometry.Rotate(turn, ax, az);
        (bx, bz) = SpatialGeometry.Rotate(turn, bx, bz);
        double dx = bx - ax, dy = by - ay, dz = bz - az;
        var length = Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
        if (!(length > Tolerance))
        {
            return false;
        }

        var size = mask.CellCentimeters;
        double t0 = 0, t1 = 1;
        if (!Clip(ref t0, ref t1, ay, dy, (geometry.Elevation.Min * 100) + Tolerance, (geometry.Elevation.Max * 100) - Tolerance) ||
            !Clip(ref t0, ref t1, ax, dx, (mask.OffsetX + mask.MinColumn) * size, (mask.OffsetX + mask.MaxColumn + 1) * size) ||
            !Clip(ref t0, ref t1, az, dz, (mask.OffsetZ + mask.MinRow) * size, (mask.OffsetZ + mask.MaxRow + 1) * size) ||
            (t1 - t0) * length <= Tolerance)
        {
            return false;
        }

        // Row by row: only the columns the segment passes within one row are looked at.
        double za = az + (dz * t0), zb = az + (dz * t1);
        var firstRow = Index((Math.Min(za, zb) - Tolerance) / size, mask.OffsetZ, mask.MinRow, mask.MaxRow);
        var lastRow = Index((Math.Max(za, zb) + Tolerance) / size, mask.OffsetZ, mask.MinRow, mask.MaxRow);
        for (var row = firstRow; row <= lastRow; row++)
        {
            double s0 = t0, s1 = t1;
            var top = (mask.OffsetZ + row) * size;
            if (!Clip(ref s0, ref s1, az, dz, top - Tolerance, top + size + Tolerance))
            {
                continue;
            }

            double xa = ax + (dx * s0), xb = ax + (dx * s1);
            var first = Index((Math.Min(xa, xb) - Tolerance) / size, mask.OffsetX, mask.MinColumn, mask.MaxColumn + 1);
            var last = Index((Math.Max(xa, xb) + Tolerance) / size, mask.OffsetX, mask.MinColumn - 1, mask.MaxColumn);
            for (var column = mask.Next(row, first, last); column >= 0; column = mask.Next(row, column + 1, last))
            {
                // Exterior faces are pulled in, faces shared with an occupied neighbour are closed.
                var x0 = ((mask.OffsetX + column) * size) + (mask.IsSet(column - 1, row) ? -Seam : Tolerance);
                var x1 = ((mask.OffsetX + column + 1) * size) - (mask.IsSet(column + 1, row) ? -Seam : Tolerance);
                var z0 = top + (mask.IsSet(column, row - 1) ? -Seam : Tolerance);
                var z1 = top + size - (mask.IsSet(column, row + 1) ? -Seam : Tolerance);
                double c0 = t0, c1 = t1;
                if (Clip(ref c0, ref c1, ax, dx, x0, x1) && Clip(ref c0, ref c1, az, dz, z0, z1) && (c1 - c0) * length > Tolerance)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>Whether the segment meets a closed box: the conservative test before the narrow phase.</summary>
    public static bool Meets(in WorldPosition from, in WorldPosition to, in SpatialBounds bounds)
    {
        double t0 = 0, t1 = 1;
        return Clip(ref t0, ref t1, from.X, (double)to.X - from.X, bounds.MinX, bounds.MaxX) &&
            Clip(ref t0, ref t1, from.Z, (double)to.Z - from.Z, bounds.MinZ, bounds.MaxZ) &&
            Clip(ref t0, ref t1, from.Y, (double)to.Y - from.Y, bounds.MinY, bounds.MaxY);
    }

    /// <summary>Narrows a parameter interval of <c>origin + t * delta</c> to a closed slab; false when empty.</summary>
    public static bool Clip(ref double t0, ref double t1, double origin, double delta, double min, double max)
    {
        if (min > max)
        {
            return false;
        }

        if (delta == 0)
        {
            return origin >= min && origin <= max;
        }

        var near = (min - origin) / delta;
        var far = (max - origin) / delta;
        if (near > far)
        {
            (near, far) = (far, near);
        }

        t0 = Math.Max(t0, near);
        t1 = Math.Min(t1, far);
        return t0 <= t1;
    }

    private static int Index(double cell, int offset, int min, int max) => (int)Math.Clamp(Math.Floor(cell) - offset, min, max);
}
