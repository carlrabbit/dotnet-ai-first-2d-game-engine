using System.Collections.ObjectModel;
using System.Numerics;

namespace Engine.Simulation;

/// <summary>A closed interval in metres.</summary>
public readonly record struct MeterRange(double Min, double Max);

/// <summary>An axis-aligned box in metres, in the definition's local frame (its produced scene-origin frame).</summary>
public readonly record struct LocalBox(MeterRange X, MeterRange Y, MeterRange Z);

/// <summary>
/// An immutable binary ground map as packed bits: a two dimensional projection, not a volume. Cell
/// (column, row) covers [OffsetX + column, +1] x [OffsetZ + row, +1] cells from the definition origin, columns
/// toward +X and rows toward +Z.
/// </summary>
public sealed class GroundMask
{
    public const int MaxCells = 1 << 24;

    private readonly ulong[] _bits;

    private GroundMask(double cellSizeMeters, int offsetX, int offsetZ, int width, int height, ulong[] bits)
    {
        CellSizeMeters = cellSizeMeters;
        CellCentimeters = cellSizeMeters * 100;
        OffsetX = offsetX;
        OffsetZ = offsetZ;
        Width = width;
        Height = height;
        _bits = bits;
        Stride = StrideOf(width);
        int minColumn = width, minRow = height, maxColumn = -1, maxRow = -1;
        for (var row = 0; row < height; row++)
        {
            for (var column = 0; column < width; column++)
            {
                if (!IsSet(column, row))
                {
                    continue;
                }

                Count++;
                minColumn = Math.Min(minColumn, column);
                maxColumn = Math.Max(maxColumn, column);
                minRow = Math.Min(minRow, row);
                maxRow = Math.Max(maxRow, row);
            }
        }

        (MinColumn, MinRow, MaxColumn, MaxRow) = (minColumn, minRow, maxColumn, maxRow);
    }

    public double CellSizeMeters { get; }

    public int OffsetX { get; }

    public int OffsetZ { get; }

    public int Width { get; }

    public int Height { get; }

    /// <summary>Occupied cells.</summary>
    public int Count { get; }

    public long ByteSize => _bits.LongLength * sizeof(ulong);

    internal double CellCentimeters { get; }

    internal int Stride { get; }

    internal int MinColumn { get; }

    internal int MinRow { get; }

    internal int MaxColumn { get; }

    internal int MaxRow { get; }

    public static GroundMask Create(double cellSizeMeters, int offsetX, int offsetZ, int width, int height, Func<int, int, bool> occupied)
    {
        ArgumentNullException.ThrowIfNull(occupied);
        if (!double.IsFinite(cellSizeMeters) || cellSizeMeters < 1e-4 || cellSizeMeters > 1e4)
        {
            throw new ArgumentOutOfRangeException(nameof(cellSizeMeters), "Cell size must be within 0.1 mm and 10 km.");
        }

        // An empty map is 0 x 0: a single zero side would leave the other unbounded by the cell limit.
        if (width < 0 || height < 0 || (width == 0) != (height == 0) || (long)width * height > MaxCells)
        {
            throw new ArgumentOutOfRangeException(nameof(width), $"A map is 0 x 0 or has positive sides and at most {MaxCells} cells.");
        }

        ArgumentOutOfRangeException.ThrowIfGreaterThan(Math.Abs((long)offsetX), MaxCells);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(Math.Abs((long)offsetZ), MaxCells);
        var stride = StrideOf(width);
        var bits = new ulong[(long)stride * height];
        for (var row = 0; row < height; row++)
        {
            for (var column = 0; column < width; column++)
            {
                if (occupied(column, row))
                {
                    bits[(row * stride) + (column >> 6)] |= 1UL << column;
                }
            }
        }

        return new GroundMask(cellSizeMeters, offsetX, offsetZ, width, height, bits);
    }

    /// <summary>A map written as text, one string per row toward +Z; <c>#</c> is occupied.</summary>
    public static GroundMask FromRows(double cellSizeMeters, int offsetX, int offsetZ, params string[] rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var width = rows.Length == 0 ? 0 : rows.Max(r => r.Length);
        return Create(cellSizeMeters, offsetX, offsetZ, width, rows.Length, (x, z) => x < rows[z].Length && rows[z][x] == '#');
    }

    private static int StrideOf(int width) => (int)(((long)width + 63) / 64);

    public bool IsSet(int column, int row) =>
        (uint)column < (uint)Width && (uint)row < (uint)Height &&
        (_bits[(row * Stride) + (column >> 6)] & (1UL << column)) != 0;

    /// <summary>The next occupied column of a row at or after <paramref name="from"/> and at most <paramref name="last"/>; -1 if none.</summary>
    internal int Next(int row, int from, int last)
    {
        while (from <= last)
        {
            var word = _bits[(row * Stride) + (from >> 6)] >> from;
            if (word != 0)
            {
                var found = from + BitOperations.TrailingZeroCount(word);
                return found <= last ? found : -1;
            }

            from = (from | 63) + 1;
        }

        return -1;
    }
}

/// <summary>
/// The geometry of one game-defined role: a ground map extruded over an elevation interval, a conservative
/// prism. A null mask declares that the role is explicitly empty.
/// </summary>
public sealed record RoleGeometry(string Role, GroundMask? Mask, MeterRange Elevation)
{
    public static RoleGeometry Empty(string role) => new(role, null, default);
}

/// <summary>
/// One authored physical state, such as open or closed. <see cref="Categories"/> are game-authored filter
/// bits. <see cref="BakedYawDegrees"/> is the heading the geometry was produced at; a body's yaw is applied
/// relative to it, so a pre-rotated sample is not rotated twice.
/// </summary>
public sealed record PhysicalState(string Name, uint Categories, LocalBox Bounds, IReadOnlyList<RoleGeometry> Geometry)
{
    public float BakedYawDegrees { get; init; }
}

public sealed record PhysicalDefinition(string Name, IReadOnlyList<PhysicalState> States);

/// <summary>
/// Immutable physical definitions shared by every body that references them. Every state declares every role
/// of the catalog, with a map or explicitly empty, so missing geometry is never silently solid or silently free.
/// </summary>
public sealed class PhysicalCatalog
{
    private readonly CompiledState[][] _states;
    private readonly Dictionary<string, int> _names = new(StringComparer.Ordinal);
    private readonly string[] _roles;

    public PhysicalCatalog(IEnumerable<string> roles, IEnumerable<PhysicalDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(roles);
        ArgumentNullException.ThrowIfNull(definitions);
        _roles = [.. roles];
        if (_roles.Distinct(StringComparer.Ordinal).Count() != _roles.Length || _roles.Any(string.IsNullOrEmpty))
        {
            throw Invalid("roles must be distinct non-empty names");
        }

        Roles = Array.AsReadOnly(_roles);
        var copied = new List<PhysicalDefinition>();
        var states = new List<CompiledState[]>();
        foreach (var definition in definitions)
        {
            ArgumentNullException.ThrowIfNull(definition);
            if (string.IsNullOrEmpty(definition.Name) || !_names.TryAdd(definition.Name, copied.Count + 1))
            {
                throw Invalid($"definition name '{definition.Name}' is empty or used twice");
            }

            if (definition.States.Count == 0 || definition.States.Select(s => s.Name).Distinct(StringComparer.Ordinal).Count() != definition.States.Count)
            {
                throw Invalid($"'{definition.Name}' needs states with distinct names");
            }

            var copy = definition with
            {
                States = Array.AsReadOnly(definition.States.Select(s => s with { Geometry = Array.AsReadOnly(s.Geometry.ToArray()) }).ToArray()),
            };
            copied.Add(copy);
            states.Add([.. copy.States.Select(s => Compile(copy.Name, s))]);
        }

        Definitions = copied.AsReadOnly();
        _states = [.. states];
    }

    public ReadOnlyCollection<string> Roles { get; }

    /// <summary>Definition <c>i</c> has id <c>i + 1</c>.</summary>
    public IReadOnlyList<PhysicalDefinition> Definitions { get; }

    public PhysicalDefinitionId Id(string definition) =>
        _names.TryGetValue(definition, out var id) ? new(id) : throw Invalid($"no definition '{definition}'");

    public int State(string definition, string state)
    {
        var states = Definitions[Id(definition).Value - 1].States;
        for (var i = 0; i < states.Count; i++)
        {
            if (states[i].Name == state)
            {
                return i;
            }
        }

        throw Invalid($"'{definition}' has no state '{state}'");
    }

    public int Role(string name)
    {
        var index = Array.IndexOf(_roles, name);
        return index >= 0 ? index : throw Invalid($"no role '{name}'");
    }

    internal CompiledState? Find(PhysicalDefinitionId id, int state)
    {
        var index = id.Value - 1;
        return (uint)index < (uint)_states.Length && (uint)state < (uint)_states[index].Length ? _states[index][state] : null;
    }

    private static SimulationException Invalid(string message) => new("spatial.catalog", message);

    private CompiledState Compile(string definition, PhysicalState state)
    {
        var what = $"'{definition}' state '{state.Name}'";
        static bool Ordered(MeterRange r) => double.IsFinite(r.Min) && double.IsFinite(r.Max) && r.Min <= r.Max;
        if (!Ordered(state.Bounds.X) || !Ordered(state.Bounds.Y) || !Ordered(state.Bounds.Z) || !float.IsFinite(state.BakedYawDegrees))
        {
            throw Invalid($"{what}: bounds and baked yaw must be finite and ordered");
        }

        var geometry = new RoleGeometry[_roles.Length];
        foreach (var item in state.Geometry)
        {
            var role = Array.IndexOf(_roles, item.Role);
            if (role < 0 || geometry[role] is not null)
            {
                throw Invalid($"{what}: role '{item.Role}' is unknown or declared twice");
            }

            if (item.Mask is not null && !Ordered(item.Elevation))
            {
                throw Invalid($"{what}: elevation of '{item.Role}' must be finite and ordered");
            }

            geometry[role] = item;
        }

        // Broad phase extents enclose the bounds and every map, which may be larger than the bounds.
        double minX = state.Bounds.X.Min * 100, maxX = state.Bounds.X.Max * 100;
        double minY = state.Bounds.Y.Min * 100, maxY = state.Bounds.Y.Max * 100;
        double minZ = state.Bounds.Z.Min * 100, maxZ = state.Bounds.Z.Max * 100;
        for (var role = 0; role < geometry.Length; role++)
        {
            var item = geometry[role] ?? throw Invalid($"{what}: role '{_roles[role]}' is not declared; give it a map or declare it empty");
            if (item.Mask is not { Count: > 0 } mask)
            {
                continue;
            }

            var cell = mask.CellCentimeters;
            minX = Math.Min(minX, (mask.OffsetX + mask.MinColumn) * cell);
            maxX = Math.Max(maxX, (mask.OffsetX + mask.MaxColumn + 1) * cell);
            minZ = Math.Min(minZ, (mask.OffsetZ + mask.MinRow) * cell);
            maxZ = Math.Max(maxZ, (mask.OffsetZ + mask.MaxRow + 1) * cell);
            minY = Math.Min(minY, item.Elevation.Min * 100);
            maxY = Math.Max(maxY, item.Elevation.Max * 100);
        }

        return new CompiledState(state.Categories, state.BakedYawDegrees, geometry, minX, minY, minZ, maxX, maxY, maxZ);
    }
}

/// <summary>A state ready for queries; extents are local centimetres.</summary>
internal sealed record CompiledState(
    uint Categories,
    float BakedYaw,
    RoleGeometry[] Geometry,
    double MinX,
    double MinY,
    double MinZ,
    double MaxX,
    double MaxY,
    double MaxZ);
