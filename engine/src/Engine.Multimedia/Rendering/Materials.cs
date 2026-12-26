using System.Numerics;

namespace Engine.Multimedia.Rendering;

/// <summary>A recolorable material resolved to its dense index in a <see cref="MaterialTable"/>.</summary>
public readonly record struct MaterialHandle(int Index);

/// <summary>
/// The recolorable materials of a set of packages, keyed by declaration identity. Package-local ids
/// are remapped to these dense indices when the atlas is loaded, so one declaration is one material
/// in every package. Index zero means untinted.
/// </summary>
public sealed class MaterialTable
{
    private readonly string[] _identities;

    internal MaterialTable(IEnumerable<string> identities)
    {
        _identities = [.. identities.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        if (_identities.Length > ushort.MaxValue)
        {
            throw new MultimediaException("recolor.material.limit", "more than 65535 recolorable materials");
        }
    }

    public IReadOnlyList<string> Identities => Array.AsReadOnly(_identities);

    public int Count => _identities.Length;

    public MaterialHandle Resolve(string materialId)
    {
        var at = Array.BinarySearch(_identities, materialId, StringComparer.Ordinal);
        return at >= 0
            ? new MaterialHandle(at + 1)
            : throw new MultimediaException("recolor.material.unknown", $"no loaded package declares material '{materialId}'");
    }
}

/// <summary>
/// Tints of any number of palettes over one material table. Palette zero is the identity. A tint is
/// an sRGB color; the renderer multiplies the decoded source color by it in linear space. Changing a
/// tint only updates a small GPU buffer, never a texture.
/// </summary>
public sealed class PaletteSet
{
    private Vector4[] _entries;

    public PaletteSet(MaterialTable materials, int capacity = 16)
    {
        ArgumentNullException.ThrowIfNull(materials);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        Materials = materials;
        _entries = new Vector4[checked(capacity * Stride)];
        Count = 1;
    }

    public MaterialTable Materials { get; }

    /// <summary>Palettes in use, including the identity palette zero.</summary>
    public int Count { get; private set; }

    /// <summary>Changes whenever the GPU contents must be refreshed.</summary>
    public int Version { get; private set; }

    internal int Stride => Materials.Count + 1;

    /// <summary>Linear RGB and a tinted flag per (palette, material), palette-major.</summary>
    public ReadOnlySpan<Vector4> Entries => _entries.AsSpan(0, Count * Stride);

    /// <summary>Adds an untinted palette and returns its id.</summary>
    public int Add()
    {
        if ((Count + 1) * Stride > _entries.Length)
        {
            Array.Resize(ref _entries, checked(_entries.Length * 2 + Stride));
        }

        Version++;
        return Count++;
    }

    public void Set(int palette, MaterialHandle material, byte red, byte green, byte blue) =>
        Write(palette, material, new Vector4(Linear(red), Linear(green), Linear(blue), 1));

    /// <summary>Returns a material of a palette to its produced color.</summary>
    public void Clear(int palette, MaterialHandle material) => Write(palette, material, default);

    private void Write(int palette, MaterialHandle material, Vector4 value)
    {
        if (palette <= 0 || palette >= Count)
        {
            throw new MultimediaException("recolor.palette.range", $"palette {palette} cannot be changed; 1..{Count - 1} exist");
        }

        if (material.Index <= 0 || material.Index > Materials.Count)
        {
            throw new MultimediaException("recolor.material.unknown", "the material handle does not belong to this table");
        }

        ref var entry = ref _entries[(palette * Stride) + material.Index];
        if (entry != value)
        {
            entry = value;
            Version++;
        }
    }

    private static float Linear(byte value)
    {
        var v = value / 255f;
        return v <= 0.04045f ? v / 12.92f : MathF.Pow((v + 0.055f) / 1.055f, 2.4f);
    }
}
