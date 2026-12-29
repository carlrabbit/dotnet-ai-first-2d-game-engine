using System.Numerics;
using Engine.Multimedia.Assets;

namespace Engine.Multimedia.Rendering;

/// <summary>What one selection examined and submitted.</summary>
public readonly record struct SpriteFieldSelection(int Examined, int Submitted);

/// <summary>
/// Many sprites that never change, indexed once for one view so that a frame visits only those near the
/// viewport. The index is over the rectangle each sprite can draw on the camera's view plane: its
/// produced crop offsets and sizes, scale and yaw at its projected origin. Oblique projection and height
/// are therefore accounted for; no ground-plane assumption is made. Target and zoom are free, while
/// azimuth, elevation and pixel scale are fixed at construction. The index projects in double precision
/// and the camera in single precision relative to its target, so each test is widened by a bound on that
/// difference: selection may keep a sprite that is just off screen, never drop one that is drawn.
/// </summary>
public sealed class StaticSpriteField
{
    /// <summary>Screen pixels of fixed slack for rasterization.</summary>
    private const double MarginPixels = 2;

    /// <summary>
    /// Relative error allowed to single precision arithmetic. The camera rounds each relative component,
    /// product and sum of its dot product, the scale and the final addition, at most seven steps of 2^-24
    /// on any one term; the vertex stage adds a few more. Sixteen steps leaves better than a factor of two.
    /// </summary>
    private const double Rounding = 16.0 / (1 << 24);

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
    private readonly Vector3 _lowest;
    private readonly Vector3 _highest;

    /// <param name="view">Azimuth, elevation and pixel scale every later frame must use.</param>
    /// <param name="sprites">
    /// Sprites with ids unique among themselves; layer filters are not supported. The list is not retained.
    /// </param>
    public StaticSpriteField(Camera view, IReadOnlyList<SpriteInstance> sprites)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(sprites);
        _basis = view.Basis;
        var lattice = new ProductionLattice(view);
        _azimuth = view.AzimuthDegrees;
        _elevation = view.ElevationDegrees;
        _pixelsPerUnit = view.PixelsPerUnit;
        _items = new Item[sprites.Count];
        _bounds = new Bounds[sprites.Count];
        var ids = new HashSet<string>(sprites.Count, StringComparer.Ordinal);
        var drawable = 0;
        var lowest = new Vector3(float.MaxValue);
        var highest = new Vector3(float.MinValue);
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
            if (sprite.YawDegrees % 360 == 0 && sprite.Scale == 1 && lattice.TrySnap(sprite.Position, out var latticeX, out var latticeY))
            {
                _items[i] = _items[i] with { Registered = true, LatticeX = latticeX, LatticeY = latticeY };
            }

            _bounds[i] = Measure(_items[i]);
            if (!_bounds[i].IsEmpty)
            {
                drawable++;
                lowest = Vector3.Min(lowest, sprite.Position);
                highest = Vector3.Max(highest, sprite.Position);
                _reachX = Math.Max(_reachX, (_bounds[i].MaxX - (double)_bounds[i].MinX) / 2);
                _reachY = Math.Max(_reachY, (_bounds[i].MaxY - (double)_bounds[i].MinY) / 2);
            }
        }

        (_lowest, _highest) = drawable == 0 ? (default(Vector3), default(Vector3)) : (lowest, highest);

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

            // Rounding of the values near the viewport themselves, in the same units as the window.
            halfWidth += Rounding * (halfWidth + _reachX);
            halfHeight += Rounding * (halfHeight + _reachY);
            var target = camera.Target;

            // The error that grows with distance from the target, at most this much for any sprite here.
            var farthest = new Vector3(
                MathF.Max(MathF.Abs(_lowest.X - target.X), MathF.Abs(_highest.X - target.X)),
                MathF.Max(MathF.Abs(_lowest.Y - target.Y), MathF.Abs(_highest.Y - target.Y)),
                MathF.Max(MathF.Abs(_lowest.Z - target.Z), MathF.Abs(_highest.Z - target.Z)));
            var window = new Window(
                target,
                x - halfWidth,
                x + halfWidth,
                y - halfHeight,
                y + halfHeight,
                Error(farthest, _basis.Right),
                Error(farthest, _basis.Up));

            int firstColumn = Cell(window.Left - window.SpreadX - _reachX), lastColumn = Cell(window.Right + window.SpreadX + _reachX);
            int firstRow = Cell(window.Top - window.SpreadY - _reachY), lastRow = Cell(window.Bottom + window.SpreadY + _reachY);
            var examined = 0;
            var submitted = 0;
            if (((long)lastColumn - firstColumn + 1) * ((long)lastRow - firstRow + 1) > _cells.Count)
            {
                // A view wider than the content: walking the occupied cells' contents is cheaper.
                for (var i = 0; i < _order.Length; i++)
                {
                    Consider(frame, _order[i], in window, ref examined, ref submitted);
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
                            Consider(frame, _order[i], in window, ref examined, ref submitted);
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

    private void Consider(FramePreparer frame, int index, in Window window, ref int examined, ref int submitted)
    {
        examined++;
        ref readonly var bounds = ref _bounds[index];
        if (bounds.MaxX < window.Left - window.SpreadX || bounds.MinX > window.Right + window.SpreadX
            || bounds.MaxY < window.Top - window.SpreadY || bounds.MinY > window.Bottom + window.SpreadY)
        {
            return;
        }

        // This sprite's own distance bounds its error far more tightly than the farthest one's.
        var relative = Vector3.Abs(_items[index].Position - window.Target);
        var errorX = Error(relative, _basis.Right);
        var errorY = Error(relative, _basis.Up);
        if (bounds.MaxX < window.Left - errorX || bounds.MinX > window.Right + errorX
            || bounds.MaxY < window.Top - errorY || bounds.MinY > window.Bottom + errorY)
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
            Registered = item.Registered,
            LatticeX = item.LatticeX,
            LatticeY = item.LatticeY,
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

    /// <summary>
    /// How far, in view-plane pixels at zoom one, the camera's projection of a point this far from its
    /// target can be from the exact one. Zoom scales the error and the window alike.
    /// </summary>
    private double Error(Vector3 distance, Vector3 axis)
    {
        var magnitude = ((double)distance.X * Math.Abs(axis.X)) + ((double)distance.Y * Math.Abs(axis.Y)) + ((double)distance.Z * Math.Abs(axis.Z));
        return Rounding * magnitude * _pixelsPerUnit;
    }

    private static double Dot(Vector3 a, Vector3 b) => ((double)a.X * b.X) + ((double)a.Y * b.Y) + ((double)a.Z * b.Z);

    private int Cell(double pixels) => (int)Math.Clamp(Math.Floor(pixels / _cell), int.MinValue / 2, int.MaxValue / 2);

    private static long Key(int column, int row) => ((long)column << 32) | (uint)row;

    private readonly record struct Item(
        string Id, SpritePackage Package, Vector3 Position, float YawDegrees, float Scale, int Frame, int Orientation, int Direction, int Palette)
    {
        /// <summary>Drawn in registration with its produced neighbours, from a whole lattice origin.</summary>
        public bool Registered { get; init; }

        public int LatticeX { get; init; }

        public int LatticeY { get; init; }
    }

    /// <summary>The viewport on the view plane, and the widest error of any sprite from its target.</summary>
    private readonly record struct Window(Vector3 Target, double Left, double Right, double Top, double Bottom, double SpreadX, double SpreadY);

    private readonly record struct Bounds(float MinX, float MinY, float MaxX, float MaxY)
    {
        public bool IsEmpty => MinX > MaxX;
    }
}
