using System.Numerics;

namespace Engine.Multimedia.Rendering;

/// <summary>
/// The producer's registration space: view-plane pixels at zoom one, x right and y down, with the world
/// origin at zero. Produced modules placed on their lattice have whole coordinates here and compose without
/// seams only if every one of them selects texels by the same rule, so the projection is taken in double
/// precision and the frame's sample phase is shared by all of them.
/// </summary>
internal readonly struct ProductionLattice
{
    /// <summary>
    /// An origin this close to a whole pixel is on the lattice. It absorbs the single precision of metre
    /// positions some kilometres from the origin; anything farther off is placed freely and left as it is.
    /// </summary>
    public const double Tolerance = 1.0 / 64;

    /// <summary>Added to the frame's phase, so that a sample on a texel boundary always takes the next texel.</summary>
    public const double TieBias = 1.0 / 1024;

    private readonly double _rightX;
    private readonly double _rightZ;
    private readonly double _upX;
    private readonly double _upY;
    private readonly double _upZ;
    private readonly double _pixelsPerUnit;

    public ProductionLattice(Camera view)
    {
        var (sinA, cosA) = Math.SinCos(view.AzimuthDegrees * Math.PI / 180);
        var (sinE, cosE) = Math.SinCos(view.ElevationDegrees * Math.PI / 180);
        (_rightX, _rightZ) = (cosA, -sinA);
        (_upX, _upY, _upZ) = (-sinA * sinE, cosE, -cosA * sinE);
        _pixelsPerUnit = view.PixelsPerUnit;
    }

    public (double X, double Y) Project(Vector3 world) => (
        ((world.X * _rightX) + (world.Z * _rightZ)) * _pixelsPerUnit,
        -((world.X * _upX) + (world.Y * _upY) + (world.Z * _upZ)) * _pixelsPerUnit);

    /// <summary>The whole lattice coordinates of an origin that lies on the lattice.</summary>
    public bool TrySnap(Vector3 world, out int x, out int y)
    {
        var (px, py) = Project(world);
        var (rx, ry) = (Math.Round(px), Math.Round(py));
        var on = Math.Abs(px - rx) <= Tolerance && Math.Abs(py - ry) <= Tolerance
            && Math.Abs(rx) < 1 << 23 && Math.Abs(ry) < 1 << 23;
        (x, y) = on ? ((int)rx, (int)ry) : (0, 0);
        return on;
    }
}
