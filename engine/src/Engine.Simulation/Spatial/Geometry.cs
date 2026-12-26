namespace Engine.Simulation;

/// <summary>A closed axis-aligned box in world centimetres.</summary>
public readonly record struct SpatialBounds(int MinX, int MinY, int MinZ, int MaxX, int MaxY, int MaxZ);

internal static class SpatialGeometry
{
    /// <summary>Overlap no deeper than this, one micrometre, is boundary contact, not occupancy.</summary>
    public const double Tolerance = 1e-4;

    /// <summary>Rounding slack of bounds; below <see cref="Tolerance"/>, so no counted overlap is lost.</summary>
    private const double Slack = 1e-6;

    /// <summary>Exact at multiples of 90 degrees so that aligned lattices have no residue.</summary>
    public static (double Sin, double Cos) Turn(double degrees)
    {
        var reduced = degrees % 360;
        if (reduced < 0)
        {
            reduced += 360;
        }

        return reduced switch
        {
            0 => (0, 1),
            90 => (1, 0),
            180 => (0, -1),
            270 => (-1, 0),
            _ => Math.SinCos(reduced * Math.PI / 180),
        };
    }

    public static (double X, double Z) Rotate((double Sin, double Cos) turn, double x, double z) =>
        ((x * turn.Cos) + (z * turn.Sin), (z * turn.Cos) - (x * turn.Sin));

    /// <summary>Conservative world bounds of a body; a reason when the body cannot be placed.</summary>
    public static string? Bounds(PhysicalCatalog catalog, in SpatialBody body, out SpatialBounds bounds, out CompiledState state)
    {
        bounds = default;
        var found = catalog.Find(body.Definition, body.State);
        state = found!;
        if (found is null)
        {
            return $"definition {body.Definition.Value} state {body.State} is not in the catalog";
        }

        var yaw = body.Yaw.Degrees;
        if (!(yaw >= 0 && yaw < 360))
        {
            return "yaw is not canonical";
        }

        var turn = Turn((double)yaw - found.BakedYaw);
        double minX = double.MaxValue, maxX = double.MinValue, minZ = double.MaxValue, maxZ = double.MinValue;
        for (var corner = 0; corner < 4; corner++)
        {
            var (x, z) = Rotate(turn, (corner & 1) == 0 ? found.MinX : found.MaxX, (corner & 2) == 0 ? found.MinZ : found.MaxZ);
            minX = Math.Min(minX, x);
            maxX = Math.Max(maxX, x);
            minZ = Math.Min(minZ, z);
            maxZ = Math.Max(maxZ, z);
        }

        var position = body.Position;
        minX = Math.Floor(position.X + minX + Slack);
        var lowY = Math.Floor(position.Y + found.MinY + Slack);
        minZ = Math.Floor(position.Z + minZ + Slack);
        maxX = Math.Ceiling(position.X + maxX - Slack);
        var highY = Math.Ceiling(position.Y + found.MaxY - Slack);
        maxZ = Math.Ceiling(position.Z + maxZ - Slack);
        if (!(minX >= int.MinValue && lowY >= int.MinValue && minZ >= int.MinValue && maxX <= int.MaxValue && highY <= int.MaxValue && maxZ <= int.MaxValue))
        {
            return "the body's extent is not representable in world centimetres";
        }

        bounds = new SpatialBounds((int)minX, (int)lowY, (int)minZ, (int)maxX, (int)highY, (int)maxZ);
        return null;
    }

    /// <summary>
    /// Whether the role geometry of two placed bodies shares positive volume: the elevation intervals overlap
    /// by more than the tolerance, and so do an occupied cell of each as transformed rectangles.
    /// </summary>
    public static bool Overlaps(in SpatialBody a, CompiledState stateA, int roleA, in SpatialBody b, CompiledState stateB, int roleB)
    {
        var first = stateA.Geometry[roleA];
        var second = stateB.Geometry[roleB];
        if (first.Mask is not { Count: > 0 } maskA || second.Mask is not { Count: > 0 } maskB)
        {
            return false;
        }

        var low = Math.Max(a.Position.Y + (first.Elevation.Min * 100), b.Position.Y + (second.Elevation.Min * 100));
        var high = Math.Min(a.Position.Y + (first.Elevation.Max * 100), b.Position.Y + (second.Elevation.Max * 100));
        if (high - low <= Tolerance)
        {
            return false;
        }

        var yawA = (double)a.Yaw.Degrees - stateA.BakedYaw;
        var yawB = (double)b.Yaw.Degrees - stateB.BakedYaw;

        // Walk the map with fewer cells and look up candidates in the other one.
        return maskA.Count <= maskB.Count
            ? Cells(maskA, yawA, a.Position, maskB, yawB, b.Position)
            : Cells(maskB, yawB, b.Position, maskA, yawA, a.Position);
    }

    /// <summary>Tests every occupied cell of A, as a rectangle in B's local frame, against B's occupied cells.</summary>
    private static bool Cells(GroundMask a, double yawA, in WorldPosition originA, GroundMask b, double yawB, in WorldPosition originB)
    {
        var relative = Turn(yawA - yawB);
        var (tx, tz) = Rotate(Turn(-yawB), (long)originA.X - originB.X, (long)originA.Z - originB.Z);
        var sizeA = a.CellCentimeters;
        var sizeB = b.CellCentimeters;

        // A's edge directions in B's frame. A cell of A is its centre plus half a side along both.
        var (ux, uz) = Rotate(relative, 1, 0);
        var (vx, vz) = Rotate(relative, 0, 1);
        var halfA = sizeA / 2;
        var reachA = halfA * (Math.Abs(ux) + Math.Abs(uz)); // half width of A's cell on B's axes
        var halfB = sizeB / 2;
        var reachB = halfB * (Math.Abs(ux) + Math.Abs(uz)); // half width of B's cell on A's axes
        for (var row = a.MinRow; row <= a.MaxRow; row++)
        {
            for (var column = a.Next(row, a.MinColumn, a.MaxColumn); column >= 0; column = a.Next(row, column + 1, a.MaxColumn))
            {
                var (cx, cz) = Rotate(relative, ((a.OffsetX + column) * sizeA) + halfA, ((a.OffsetZ + row) * sizeA) + halfA);
                cx += tx;
                cz += tz;

                var firstColumn = Index((cx - reachA + Tolerance) / sizeB, b.OffsetX, b.MinColumn, b.MaxColumn + 1);
                var lastColumn = Index((cx + reachA - Tolerance) / sizeB, b.OffsetX, b.MinColumn - 1, b.MaxColumn);
                var firstRow = Index((cz - reachA + Tolerance) / sizeB, b.OffsetZ, b.MinRow, b.MaxRow + 1);
                var lastRow = Index((cz + reachA - Tolerance) / sizeB, b.OffsetZ, b.MinRow - 1, b.MaxRow);
                for (var otherRow = firstRow; otherRow <= lastRow; otherRow++)
                {
                    for (var other = b.Next(otherRow, firstColumn, lastColumn); other >= 0; other = b.Next(otherRow, other + 1, lastColumn))
                    {
                        // Separating axes: B's (guaranteed overlapping by the index range only up to
                        // rounding, so checked) and A's.
                        var dx = cx - (((b.OffsetX + other) * sizeB) + halfB);
                        var dz = cz - (((b.OffsetZ + otherRow) * sizeB) + halfB);
                        if (reachA + halfB - Math.Abs(dx) > Tolerance &&
                            reachA + halfB - Math.Abs(dz) > Tolerance &&
                            halfA + reachB - Math.Abs((dx * ux) + (dz * uz)) > Tolerance &&
                            halfA + reachB - Math.Abs((dx * vx) + (dz * vz)) > Tolerance)
                        {
                            return true;
                        }
                    }
                }
            }
        }

        return false;
    }

    /// <summary>The map index of a cell coordinate, clamped before conversion so huge distances cannot wrap.</summary>
    private static int Index(double cell, int offset, int min, int max) => (int)Math.Clamp(Math.Floor(cell) - offset, min, max);
}
