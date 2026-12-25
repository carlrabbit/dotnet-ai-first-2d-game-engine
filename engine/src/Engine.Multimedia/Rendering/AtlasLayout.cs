using Engine.Multimedia.Assets;

namespace Engine.Multimedia.Rendering;

public readonly record struct AtlasSlot(int Page, int X, int Y);

/// <summary>
/// Shelf packing of every non-empty sprite of a set of packages into equally sized pages. Color
/// and depth share one layout, and all pages are layers of one texture array, so a frame needs a
/// single instanced draw. Point sampling at texel centers needs no padding.
/// </summary>
public sealed class AtlasLayout
{
    private readonly Dictionary<(SpritePackage, int), AtlasSlot> _slots;

    private AtlasLayout(Dictionary<(SpritePackage, int), AtlasSlot> slots, int pageSize, int pageCount)
    {
        _slots = slots;
        PageSize = pageSize;
        PageCount = pageCount;
    }

    public int PageSize { get; }

    public int PageCount { get; }

    public int ImageCount => _slots.Count;

    /// <summary>Bytes of both RGBA8 texture arrays.</summary>
    public long TextureBytes => (long)PageSize * PageSize * PageCount * 4 * 2;

    public IEnumerable<((SpritePackage Package, int Index) Key, AtlasSlot Slot)> Entries =>
        _slots.Select(p => (p.Key, p.Value));

    public AtlasSlot Slot(SpritePackage package, int spriteIndex) =>
        _slots.TryGetValue((package, spriteIndex), out var slot)
            ? slot
            : throw new MultimediaException("atlas.not-resident", $"package '{package.Name}' was not loaded into this atlas");

    public static AtlasLayout Pack(IReadOnlyList<SpritePackage> packages, int maxPageSize = 2048)
    {
        ArgumentNullException.ThrowIfNull(packages);
        var images = packages.Distinct()
            .SelectMany(p => p.Sprites.Select((s, i) => (Package: p, Index: i, s.Color)))
            .Where(e => e.Color is not null)
            .OrderByDescending(e => e.Color!.Height)
            .ToList();
        var largest = images.Count == 0 ? 1 : images.Max(e => Math.Max(e.Color!.Width, e.Color!.Height));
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
            foreach (var (package, index, color) in images)
            {
                if (x + color!.Width > size)
                {
                    x = 0;
                    y += shelf;
                    shelf = 0;
                }

                if (y + color.Height > size)
                {
                    page++;
                    x = y = shelf = 0;
                }

                slots[(package, index)] = new AtlasSlot(page, x, y);
                x += color.Width;
                shelf = Math.Max(shelf, color.Height);
            }

            if (page == 0 || size >= maxPageSize)
            {
                return new AtlasLayout(slots, size, page + 1);
            }

            size *= 2;
        }
    }
}
