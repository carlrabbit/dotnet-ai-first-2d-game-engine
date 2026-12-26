using Engine.Multimedia.Effects;

namespace Engine.Multimedia.Rendering;

/// <summary>
/// Shelf packing of the visible crops of a set of effect visuals into one RGBA texture array,
/// apart from the opaque color/depth pages.
/// </summary>
public sealed class EffectAtlas
{
    private readonly Dictionary<EffectVisual, AtlasSlot[]> _slots;

    private EffectAtlas(EffectVisual[] visuals, Dictionary<EffectVisual, AtlasSlot[]> slots, int pageSize, int pageCount, int imageCount)
    {
        Visuals = Array.AsReadOnly(visuals);
        _slots = slots;
        PageSize = pageSize;
        PageCount = pageCount;
        ImageCount = imageCount;
    }

    public IReadOnlyList<EffectVisual> Visuals { get; }

    public int PageSize { get; }

    /// <summary>Zero when no visual has a visible pixel.</summary>
    public int PageCount { get; }

    public int ImageCount { get; }

    public long TextureBytes => (long)PageSize * PageSize * PageCount * 4;

    internal AtlasSlot[] Slots(EffectVisual visual) =>
        _slots.TryGetValue(visual, out var slots)
            ? slots
            : throw new MultimediaException("atlas.not-resident", $"effect '{visual.Name}' was not loaded into this atlas");

    public static EffectAtlas Pack(IReadOnlyList<EffectVisual> visuals, int maxPageSize = 2048)
    {
        ArgumentNullException.ThrowIfNull(visuals);
        var distinct = visuals.Distinct().ToArray();
        var images = new List<((EffectVisual Visual, int Index) Key, int Width, int Height)>();
        foreach (var visual in distinct)
        {
            ArgumentNullException.ThrowIfNull(visual, nameof(visuals));
            for (var i = 0; i < visual.ImageCount; i++)
            {
                if (visual.Image(i).Pixels is { } pixels)
                {
                    images.Add(((visual, i), pixels.Width, pixels.Height));
                }
            }
        }

        var (placed, size, pages) = AtlasLayout.Shelves(images, maxPageSize);
        var slots = distinct.ToDictionary(
            v => v,
            v => Enumerable.Range(0, v.ImageCount).Select(i => placed.GetValueOrDefault((v, i), ResidentPackage.NoSlot)).ToArray());
        return images.Count == 0
            ? new EffectAtlas(distinct, slots, 0, 0, 0)
            : new EffectAtlas(distinct, slots, size, pages, images.Count);
    }
}
