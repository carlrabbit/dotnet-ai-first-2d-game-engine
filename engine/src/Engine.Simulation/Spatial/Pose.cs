namespace Engine.Simulation;

/// <summary>
/// Free heading about +Y in degrees, canonical in [0, 360). Positive turns right-handed about +Y: at 90
/// degrees local +X points to world -Z, which is counter-clockwise seen from above with +X to the right and
/// +Z down. This is the rotation of the producer's orientations and of the viewer's sprite yaw.
/// </summary>
public readonly record struct Yaw
{
    public Yaw(float degrees)
    {
        if (!float.IsFinite(degrees))
        {
            throw new ArgumentOutOfRangeException(nameof(degrees), "Yaw must be finite.");
        }

        var reduced = degrees % 360f;
        if (reduced < 0)
        {
            reduced += 360f;
        }

        // Adding to a tiny negative remainder can round up to a full turn; -0 becomes +0.
        Degrees = reduced >= 360f || reduced == 0f ? 0f : reduced;
    }

    public float Degrees { get; }
}

/// <summary>World position in integer centimetres. X and Z are horizontal, Y is up.</summary>
public readonly record struct WorldPosition(int X, int Y, int Z);

/// <summary>A definition of a <see cref="PhysicalCatalog"/>. <c>default</c> names none.</summary>
public readonly record struct PhysicalDefinitionId(int Value)
{
    public bool IsNone => Value == 0;
}

/// <summary>
/// The one authoritative physical value of a world-positioned entity: pose, shared definition and the
/// explicit state that selects its authored geometry. Entities without it have no place in the world.
/// </summary>
public readonly record struct SpatialBody(WorldPosition Position, Yaw Yaw, PhysicalDefinitionId Definition, int State = 0);
