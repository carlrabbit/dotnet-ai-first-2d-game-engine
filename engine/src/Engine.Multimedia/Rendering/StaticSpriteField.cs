using System.Numerics;
using Engine.Multimedia.Assets;

namespace Engine.Multimedia.Rendering;

/// <summary>What one selection examined and submitted.</summary>
public readonly record struct SpriteFieldSelection(int Examined, int Submitted);

/// <summary>
/// Many sprites that never change, indexed once for one view so that a frame visits only those near the
/// viewport. The index is over the rectangle each sprite can draw on the camera's view plane: its
/// produced crop offsets and sizes, scale and yaw at its projected origin. Oblique projection and height
/// are therefore accounted for exactly; no ground-plane assumption is made. Target and zoom are free,
/// while azimuth, elevation and pixel scale are fixed at construction.
/// </summary>
public sealed class StaticSpriteField
{
    /// <summary>Screen pixels of slack against rounding between this index and the vertex arithmetic.</summary>
    private const double MarginPixels = 2;

    private const double MinimumCellPixels = 256;

    private readonly Item[] _items;
    private readonly Bounds[] _bounds;
    private readonly int[] _order;
    private readonly Dictionary<long, (int Start, int Count)> _cells = [];
    private readonly double _cell;
    private readonly double _reachX;
    private readonly double _reachY;
    private readonly ViewBasis _basis;
    private readonly float _azimuth;
    private readonly float _elevation;
    private readonly float _pixelsPerUnit;

    /// <param name="view">Azimuth, elevation and pixel scale every later frame must use.</param>
    /// <param name="sprites">
    /// Sprites with ids unique among themselves; layer filters are not supported. The list is not retained.
    /// </param>
    public StaticSpriteField(Camera view, IReadOnlyList<SpriteInstance> sprites)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(sprites);
        _basis = view.Basis;
        _azimuth = view.AzimuthDegrees;
        _elevation = view.ElevationDegrees;
        _pixelsPerUnit = view.PixelsPerUnit;
        _items = new Item[sprites.Count];
        _bounds = new Bounds[sprites.Count];
        var ids = new HashSet<string>(sprites.Count, StringComparer.Ordinal);
        var drawable = 0;
        for (var i = 0; i < sprites.Count; i++)
        {
            var sprite = sprites[i] ?? throw new ArgumentException("a sprite is null", nameof(sprites));
            if (sprite.Layers is not null)
            {
                throw new MultimediaException("scene.field.layers", $"'{sprite.Id}': a static field draws all layers");
            }

            if (!ids.Add(sprite.Id))
            {
                throw new MultimediaException("scene.instance.duplicate", $"instance id '{sprite.Id}' is used twice");
            }

            var submission = new FramePreparer.Submission
            {
                Id = sprite.Id,
                Package = sprite.Package,
                Frame = sprite.Frame,
                Orientation = sprite.Orientation,
                Direction = sprite.Direction,
                Position = sprite.Position,
                YawDegrees = sprite.YawDegrees,
                Scale = sprite.Scale,
                Palette = sprite.Palette,
            };
            FramePreparer.ValidatePlacement(view, in submission);
            var direction = sprite.Direction ?? FramePreparer.MatchingDirection(in submission, view);
            _items[i] = new Item(sprite.Id, sprite.Package, sprite.Position, sprite.YawDegrees, sprite.Scale, sprite.Frame, sprite.Orientation, direction, sprite.Palette);
            _bounds[i] = Measure(_items[i]);
            if (!_bounds[i].IsEmpty)
            {
                drawable++;
                _reachX = Math.Max(_reachX, (_bounds[i].MaxX - (double)_bounds[i].MinX) / 2);
                _reachY = Math.Max(_reachY, (_bounds[i].MaxY - (double)_bounds[i].MinY) / 2);
            }
        }

        // Each sprite is filed once, under the cell of its center; queries reach out by the largest half extent.
        _cell = Math.Max(MinimumCellPixels, 2 * Math.Max(_reachX, _reachY));
        var keys = new long[drawable];
        _order = new int[drawable];
        var at = 0;
        for (var i = 0; i < _items.Length; i++)
        {
            var bounds = _bounds[i];
            if (!bounds.IsEmpty)
            {
                keys[at] = Key(Cell((bounds.MinX + (double)bounds.MaxX) / 2), Cell((bounds.MinY + (double)bounds.MaxY) / 2));
                _order[at++] = i;
            }
        }

        Array.Sort(keys, _order);
        for (var start = 0; start < keys.Length;)
        {
            var end = start + 1;
            while (end < keys.Length && keys[end] == keys[start])
            {
                end++;
            }

            _cells.Add(keys[start], (start, end - start));
            start = end;
        }

        _cells.TrimExcess();
    }

    public int Count => _items.Length;

    public int CellCount => _cells.Count;

    /// <summary>
    /// Submits to a begun frame every sprite that may touch its viewport. Allocates nothing once the frame
    /// has capacity. At most one field per frame; its ids are a namespace apart from the frame's others.
    /// </summary>
    public SpriteFieldSelection AddTo(FramePreparer frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        try
        {
            var camera = Accept(frame);
            var zoom = (double)camera.Zoom;
            var halfWidth = (frame.BegunWidth * 0.5 + MarginPixels) / zoom;
            var halfHeight = (frame.BegunHeight * 0.5 + MarginPixels) / zoom;
            var x = Dot(camera.Target, _basis.Right) * _pixelsPerUnit;
            var y = -Dot(camera.Target, _basis.Up) * _pixelsPerUnit;
            double left = x - halfWidth, right = x + halfWidth, top = y - halfHeight, bottom = y + halfHeight;

            int firstColumn = Cell(left - _reachX), lastColumn = Cell(right + _reachX);
            int firstRow = Cell(top - _reachY), lastRow = Cell(bottom + _reachY);
            var examined = 0;
            var submitted = 0;
            if (((long)lastColumn - firstColumn + 1) * ((long)lastRow - firstRow + 1) > _cells.Count)
            {
                // A view wider than the content: walking the occupied cells' contents is cheaper.
                for (var i = 0; i < _order.Length; i++)
                {
                    Consider(frame, _order[i], left, right, top, bottom, ref examined, ref submitted);
                }
            }
            else
            {
                for (var row = firstRow; row <= lastRow; row++)
                {
                    for (var column = firstColumn; column <= lastColumn; column++)
                    {
                        if (!_cells.TryGetValue(Key(column, row), out var range))
                        {
                            continue;
                        }

                        for (var i = range.Start; i < range.Start + range.Count; i++)
                        {
                            Consider(frame, _order[i], left, right, top, bottom, ref examined, ref submitted);
                        }
                    }
                }
            }

            return new SpriteFieldSelection(examined, submitted);
        }
        catch
        {
            frame.Reject();
            throw;
        }
    }

    /// <summary>Submits every sprite, whatever the viewport: the reference that selection is compared with.</summary>
    public void AddAllTo(FramePreparer frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        try
        {
            Accept(frame);
            for (var i = 0; i < _items.Length; i++)
            {
                Submit(frame, i);
            }
        }
        catch
        {
            frame.Reject();
            throw;
        }
    }

    private Camera Accept(FramePreparer frame)
    {
        var camera = frame.ClaimField();
        return camera.AzimuthDegrees == _azimuth && camera.ElevationDegrees == _elevation && camera.PixelsPerUnit == _pixelsPerUnit
            ? camera
            : throw new MultimediaException("scene.field.view", "the field was indexed for another azimuth, elevation or pixel scale");
    }

    private void Consider(FramePreparer frame, int index, double left, double right, double top, double bottom, ref int examined, ref int submitted)
    {
        examined++;
        ref readonly var bounds = ref _bounds[index];
        if (bounds.MaxX < left || bounds.MinX > right || bounds.MaxY < top || bounds.MinY > bottom)
        {
            return;
        }

        Submit(frame, index);
        submitted++;
    }

    private void Submit(FramePreparer frame, int index)
    {
        ref readonly var item = ref _items[index];
        frame.AddStatic(new FramePreparer.Submission
        {
            Id = item.Id,
            Part = -1,
            Package = item.Package,
            Frame = item.Frame,
            Orientation = item.Orientation,
            Direction = item.Direction,
            Position = item.Position,
            YawDegrees = item.YawDegrees,
            Scale = item.Scale,
            Palette = item.Palette,
        });
    }

    /// <summary>The union of the registered crops of all layers, in view-plane pixels at zoom one.</summary>
    private Bounds Measure(in Item item)
    {
        var (sin, cos) = Trig.Degrees(item.YawDegrees);
        var anchorX = Dot(item.Position, _basis.Right) * _pixelsPerUnit;
        var anchorY = -Dot(item.Position, _basis.Up) * _pixelsPerUnit;
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        var first = item.Package.IndexOf(item.Frame, item.Orientation, item.Direction, 0);
        for (var layer = 0; layer < item.Package.Layers.Count; layer++)
        {
            var sprite = item.Package.Images[first + layer];
            if (sprite.Color is null)
            {
                continue;
            }

            for (var corner = 0; corner < 4; corner++)
            {
                double u = sprite.OffsetX + ((corner & 1) == 0 ? 0 : sprite.Color.Width);
                double v = sprite.OffsetY + ((corner & 2) == 0 ? 0 : sprite.Color.Height);
                var px = anchorX + (((u * cos) + (v * sin)) * item.Scale);
                var py = anchorY + (((v * cos) - (u * sin)) * item.Scale);
                minX = Math.Min(minX, px);
                maxX = Math.Max(maxX, px);
                minY = Math.Min(minY, py);
                maxY = Math.Max(maxY, py);
            }
        }

        // Rounded outward, so single precision never narrows a rectangle.
        return minX > maxX
            ? new Bounds(1, 1, 0, 0)
            : new Bounds(MathF.BitDecrement((float)minX), MathF.BitDecrement((float)minY), MathF.BitIncrement((float)maxX), MathF.BitIncrement((float)maxY));
    }

    private static double Dot(Vector3 a, Vector3 b) => ((double)a.X * b.X) + ((double)a.Y * b.Y) + ((double)a.Z * b.Z);

    private int Cell(double pixels) => (int)Math.Clamp(Math.Floor(pixels / _cell), int.MinValue / 2, int.MaxValue / 2);

    private static long Key(int column, int row) => ((long)column << 32) | (uint)row;

    private readonly record struct Item(
        string Id, SpritePackage Package, Vector3 Position, float YawDegrees, float Scale, int Frame, int Orientation, int Direction, int Palette);

    private readonly record struct Bounds(float MinX, float MinY, float MaxX, float MaxY)
    {
        public bool IsEmpty => MinX > MaxX;
    }
}
