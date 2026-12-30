using System.Collections.ObjectModel;
using System.Text.Json;

namespace Engine.Simulation;

/// <summary>A vertex of a navigation ring, in world centimetres on X/Z.</summary>
public readonly record struct TerrainPoint(int X, int Z);

/// <summary>A shell and its holes. Rings are implicitly closed; the shell winds positively in (x, z), holes negatively.</summary>
public sealed record NavigationPolygon(ReadOnlyCollection<TerrainPoint> Outer, ReadOnlyCollection<ReadOnlyCollection<TerrainPoint>> Holes);

/// <summary>
/// An authored positive extent of one context. Its polygons are unioned. It is the only source of
/// walkability: materials and placements imply none.
/// </summary>
public sealed record NavigationDomain(string Id, TerrainContextId Context, ReadOnlyCollection<NavigationPolygon> Polygons);

/// <summary>A half-open authored rectangle; <see cref="Value"/> is a material index, or zero for a restriction.</summary>
public readonly record struct TerrainRect(int MinX, int MinZ, int MaxX, int MaxZ, int Value);

public sealed partial class TerrainContent
{
    private static NavigationDomain[] ReadDomains(JsonElement manifest, Func<JsonElement, TerrainContextId> contextOf)
    {
        var array = Items(manifest, "navigationDomains");
        var domains = new NavigationDomain[array.GetArrayLength()];
        var ids = new HashSet<string>(domains.Length, StringComparer.Ordinal);
        foreach (var element in array.EnumerateArray())
        {
            var id = Text(element, "id");
            var index = ids.Count;
            if (!ids.Add(id))
            {
                throw Invalid($"navigation domain '{id}' is declared twice");
            }

            var context = contextOf(element);
            var polygons = Items(element, "polygons").EnumerateArray().Select(p => Polygon(p, id)).ToArray();
            if (polygons.Length == 0)
            {
                throw Invalid($"navigation domain '{id}' needs at least one polygon");
            }

            domains[index] = new NavigationDomain(id, context, Array.AsReadOnly(polygons));
        }

        return domains;
    }

    private static NavigationPolygon Polygon(JsonElement element, string domain)
    {
        var outer = Ring(element.GetProperty("outer"), domain, positive: true);
        var holes = Items(element, "holes").EnumerateArray().Select(h => Ring(h, domain, positive: false)).ToArray();
        for (var i = 0; i < holes.Length; i++)
        {
            // With no boundary contact, one vertex decides on which side a whole ring lies.
            if (Touch(holes[i], outer) || !Inside(outer, holes[i][0]))
            {
                throw Invalid($"navigation domain '{domain}': a hole must lie strictly inside its shell");
            }

            for (var j = 0; j < i; j++)
            {
                if (Touch(holes[i], holes[j]) || Inside(holes[i], holes[j][0]) || Inside(holes[j], holes[i][0]))
                {
                    throw Invalid($"navigation domain '{domain}': holes must be disjoint and must not touch");
                }
            }
        }

        return new NavigationPolygon(
            Array.AsReadOnly(outer),
            Array.AsReadOnly(holes.Select(Array.AsReadOnly).ToArray()));
    }

    private static TerrainPoint[] Ring(JsonElement element, string domain, bool positive)
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            throw Invalid($"navigation domain '{domain}': a ring is an array of points");
        }

        var ring = element.EnumerateArray().Select(p => new TerrainPoint(Integer(p, "x"), Integer(p, "z"))).ToArray();
        SimulationException Bad(string why) => Invalid($"navigation domain '{domain}': {why}");
        if (ring.Length < 3 || ring.Distinct().Count() < 3)
        {
            throw Bad("a ring needs three distinct vertices");
        }

        if (ring[0] == ring[^1])
        {
            throw Bad("a ring closes implicitly and must not repeat its first point");
        }

        Int128 area = 0;
        for (var i = 0; i < ring.Length; i++)
        {
            var a = ring[i];
            var b = ring[(i + 1) % ring.Length];
            if (a == b)
            {
                throw Bad("a ring has a zero length edge");
            }

            area += ((Int128)a.X * b.Z) - ((Int128)b.X * a.Z);
        }

        if (area == 0)
        {
            throw Bad("a ring has no area");
        }

        if (SelfIntersects(ring))
        {
            throw Bad("a ring intersects itself");
        }

        if (area > 0 != positive)
        {
            Array.Reverse(ring);
        }

        return ring;
    }

    /// <summary>Edges sorted by their least X, so only edges with overlapping X extents are compared.</summary>
    private static (int Ring, int Index, TerrainPoint A, TerrainPoint B)[] Edges(TerrainPoint[] ring, int tag) =>
        [.. ring.Select((a, i) => (tag, i, a, ring[(i + 1) % ring.Length]))];

    private static bool SelfIntersects(TerrainPoint[] ring)
    {
        var edges = Edges(ring, 0);
        Array.Sort(edges, static (l, r) => Math.Min(l.A.X, l.B.X).CompareTo(Math.Min(r.A.X, r.B.X)));
        for (var i = 0; i < edges.Length; i++)
        {
            var e = edges[i];
            var right = Math.Max(e.A.X, e.B.X);
            for (var j = i + 1; j < edges.Length && Math.Min(edges[j].A.X, edges[j].B.X) <= right; j++)
            {
                var f = edges[j];
                var next = (e.Index + 1) % ring.Length == f.Index;
                var previous = (f.Index + 1) % ring.Length == e.Index;
                if (next || previous)
                {
                    // Neighbours share one vertex; they must not fold back onto each other.
                    var (shared, a, b) = next ? (e.B, e.A, f.B) : (e.A, e.B, f.A);
                    if (Orientation(shared, a, b) == 0 &&
                        ((long)a.X - shared.X) * ((long)b.X - shared.X) >= 0 &&
                        ((long)a.Z - shared.Z) * ((long)b.Z - shared.Z) >= 0)
                    {
                        return true;
                    }
                }
                else if (Intersects(e.A, e.B, f.A, f.B))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool Touch(TerrainPoint[] first, TerrainPoint[] second)
    {
        var edges = Edges(first, 0).Concat(Edges(second, 1)).ToArray();
        Array.Sort(edges, static (l, r) => Math.Min(l.A.X, l.B.X).CompareTo(Math.Min(r.A.X, r.B.X)));
        for (var i = 0; i < edges.Length; i++)
        {
            var e = edges[i];
            var right = Math.Max(e.A.X, e.B.X);
            for (var j = i + 1; j < edges.Length && Math.Min(edges[j].A.X, edges[j].B.X) <= right; j++)
            {
                if (edges[j].Ring != e.Ring && Intersects(e.A, e.B, edges[j].A, edges[j].B))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>Exact: differences of 32 bit coordinates multiply without loss in 128 bits.</summary>
    private static int Orientation(TerrainPoint a, TerrainPoint b, TerrainPoint c) => Int128.Sign(
        ((Int128)((long)b.X - a.X) * ((long)c.Z - a.Z)) - ((Int128)((long)b.Z - a.Z) * ((long)c.X - a.X)));

    private static bool Within(TerrainPoint a, TerrainPoint b, TerrainPoint p) =>
        p.X >= Math.Min(a.X, b.X) && p.X <= Math.Max(a.X, b.X) && p.Z >= Math.Min(a.Z, b.Z) && p.Z <= Math.Max(a.Z, b.Z);

    /// <summary>Whether two closed segments share a point.</summary>
    private static bool Intersects(TerrainPoint a, TerrainPoint b, TerrainPoint c, TerrainPoint d)
    {
        int abc = Orientation(a, b, c), abd = Orientation(a, b, d), cda = Orientation(c, d, a), cdb = Orientation(c, d, b);
        return (abc != abd && cda != cdb) ||
            (abc == 0 && Within(a, b, c)) || (abd == 0 && Within(a, b, d)) ||
            (cda == 0 && Within(c, d, a)) || (cdb == 0 && Within(c, d, b));
    }

    /// <summary>Even-odd containment of a point that is known not to lie on the ring.</summary>
    private static bool Inside(TerrainPoint[] ring, TerrainPoint p)
    {
        var inside = false;
        for (var i = 0; i < ring.Length; i++)
        {
            var a = ring[i];
            var b = ring[(i + 1) % ring.Length];
            if ((a.Z > p.Z) != (b.Z > p.Z) && Orientation(a, b, p) == (b.Z > a.Z ? 1 : -1))
            {
                inside = !inside;
            }
        }

        return inside;
    }
}
