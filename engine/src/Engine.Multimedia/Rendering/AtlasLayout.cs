using Engine.Multimedia.Assets;

namespace Engine.Multimedia.Rendering;

public readonly record struct AtlasSlot(int Page, int X, int Y);

/// <summary>What preparation needs about one resident package, resolved once at packing.</summary>
internal sealed record ResidentPackage(AtlasSlot[] Slots, AtlasSlot[] RecolorSlots, int[] LayerRanks)
{
    public static readonly AtlasSlot NoSlot = new(-1, 0, 0);
}

/// <summary>
/// Shelf packing of every non-empty sprite of a set of packages into equally sized pages. Color
/// and depth share one layout, and all pages are layers of one texture array, so a frame needs a
/// single instanced draw. Material-id rasters are packed separately, so only recolorable
/// sprites cost extra memory. Point sampling at texel centers needs no padding.
/// </summary>
public sealed class AtlasLayout
{
    private readonly Dictionary<SpritePackage, ResidentPackage> _resident;

    private AtlasLayout(
        Dictionary<SpritePackage, ResidentPackage> resident,
        MaterialTable materials,
        (int Size, int Pages, int Images) color,
        (int Size, int Pages, int Images) recolor)
    {
        _resident = resident;
        Materials = materials;
        (PageSize, PageCount, ImageCount) = color;
        (RecolorPageSize, RecolorPageCount, RecolorImageCount) = recolor;
    }

    public int PageSize { get; }

    public int PageCount { get; }

    public int ImageCount { get; }

    /// <summary>Zero pages when no package has a material raster.</summary>
    public int RecolorPageSize { get; }

    public int RecolorPageCount { get; }

    public int RecolorImageCount { get; }

    public MaterialTable Materials { get; }

    /// <summary>Bytes of the R8G8 material-id texture array.</summary>
    public long RecolorTextureBytes => (long)RecolorPageSize * RecolorPageSize * RecolorPageCount * 2;

    /// <summary>Bytes of both RGBA8 texture arrays and the material-id array.</summary>
    public long TextureBytes => ((long)PageSize * PageSize * PageCount * 4 * 2) + RecolorTextureBytes;

    internal IEnumerable<SpritePackage> Packages => _resident.Keys;

    public AtlasSlot Slot(SpritePackage package, int spriteIndex) =>
        Resident(package).Slots is var slots && spriteIndex >= 0 && spriteIndex < slots.Length && slots[spriteIndex].Page >= 0
            ? slots[spriteIndex]
            : throw new MultimediaException("atlas.not-resident", $"sprite {spriteIndex} of package '{package.Name}' is not in this atlas");

    internal ResidentPackage Resident(SpritePackage package) =>
        _resident.TryGetValue(package, out var resident)
            ? resident
            : throw new MultimediaException("atlas.not-resident", $"package '{package.Name}' was not loaded into this atlas");

    public static AtlasLayout Pack(IReadOnlyList<SpritePackage> packages, int maxPageSize = 2048)
    {
        ArgumentNullException.ThrowIfNull(packages);
        var distinct = packages.Distinct().ToList();
        var color = Shelves(
            [.. distinct.SelectMany(p => p.Sprites.Select((s, i) => (Package: p, Index: i, Image: s.Color)))
                .Where(e => e.Image is not null)
                .Select(e => (e.Package, e.Index, e.Image!.Width, e.Image.Height))],
            maxPageSize);
        var recolor = Shelves(
            [.. distinct.SelectMany(p => p.Sprites.Select((s, i) => (Package: p, Index: i, Image: s.Recolor)))
                .Where(e => e.Image is not null)
                .Select(e => (e.Package, e.Index, e.Image!.Width, e.Image.Height))],
            maxPageSize);

        // Tie rank among equal priorities is the ordinal order of qualified layer ids over all packages.
        var ranks = distinct.SelectMany(p => p.Layers.Select(l => l.Id))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select((id, rank) => (id, rank))
            .ToDictionary(p => p.id, p => p.rank, StringComparer.Ordinal);
        var resident = distinct.ToDictionary(
            p => p,
            p => new ResidentPackage(
                [.. Enumerable.Range(0, p.Sprites.Count).Select(i => color.Slots.GetValueOrDefault((p, i), ResidentPackage.NoSlot))],
                [.. Enumerable.Range(0, p.Sprites.Count).Select(i => recolor.Slots.GetValueOrDefault((p, i), ResidentPackage.NoSlot))],
                [.. p.Layers.Select(l => ranks[l.Id])]));
        return new AtlasLayout(
            resident,
            new MaterialTable(distinct.SelectMany(p => p.Materials)),
            (color.Size, color.Pages, color.Slots.Count),
            recolor.Slots.Count == 0 ? (0, 0, 0) : (recolor.Size, recolor.Pages, recolor.Slots.Count));
    }

    private static (Dictionary<(SpritePackage, int), AtlasSlot> Slots, int Size, int Pages) Shelves(
        List<(SpritePackage Package, int Index, int Width, int Height)> images, int maxPageSize)
    {
        images = [.. images.OrderByDescending(e => e.Height)];
        var largest = images.Count == 0 ? 1 : images.Max(e => Math.Max(e.Width, e.Height));
        if (largest > maxPageSize)
        {
            throw new MultimediaException("atlas.too-large", $"a {largest} px sprite exceeds the {maxPageSize} px page");
        }

        // Prefer the smallest power-of-two page that holds everything once.
        var size = 64;
        while (size < largest)
        {
            size *= 2;
        }

        while (true)
        {
            var slots = new Dictionary<(SpritePackage, int), AtlasSlot>();
            int page = 0, x = 0, y = 0, shelf = 0;
            foreach (var (package, index, width, height) in images)
            {
                if (x + width > size)
                {
                    x = 0;
                    y += shelf;
                    shelf = 0;
                }

                if (y + height > size)
                {
                    page++;
                    x = y = shelf = 0;
                }

                slots[(package, index)] = new AtlasSlot(page, x, y);
                x += width;
                shelf = Math.Max(shelf, height);
            }

            if (page == 0 || size >= maxPageSize)
            {
                return (slots, size, page + 1);
            }

            size *= 2;
        }
    }
}
