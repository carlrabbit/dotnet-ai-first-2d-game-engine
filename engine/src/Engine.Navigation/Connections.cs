using Engine.Simulation;

namespace Engine.Navigation;

/// <summary>One direction of a permitted connection, from the context of its entry.</summary>
/// <param name="Entry">Endpoint numbers, twice the connection plus 0 for its from end and 1 for its to end.</param>
internal readonly record struct Departure(int Connection, int Entry, int Exit, double X, double Z);

/// <summary>Where an authored endpoint lies in one geometry's partition; no component when it is not free there.</summary>
internal readonly record struct Anchor(RouteDependency Leaf, int Component, long Epoch);

/// <summary>
/// The departures of one profile in one context as a static two dimensional tree: each range's middle element
/// splits it, on X and Z in turn.
/// </summary>
internal sealed class DepartureIndex
{
    private readonly Departure[] _items;

    public DepartureIndex(Departure[] items)
    {
        _items = items;
        Arrange(0, items.Length, true);
    }

    public ReadOnlySpan<Departure> Items => _items;

    public void Query(double minX, double minZ, double maxX, double maxZ, List<int> into) =>
        Query(0, _items.Length, true, minX, minZ, maxX, maxZ, into);

    private void Arrange(int from, int to, bool onX)
    {
        if (to - from < 2)
        {
            return;
        }

        _items.AsSpan(from, to - from).Sort(onX
            ? static (a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Entry.CompareTo(b.Entry)
            : static (a, b) => a.Z != b.Z ? a.Z.CompareTo(b.Z) : a.Entry.CompareTo(b.Entry));
        var middle = (from + to) / 2;
        Arrange(from, middle, !onX);
        Arrange(middle + 1, to, !onX);
    }

    private void Query(int from, int to, bool onX, double minX, double minZ, double maxX, double maxZ, List<int> into)
    {
        if (from >= to)
        {
            return;
        }

        var middle = (from + to) / 2;
        ref readonly var item = ref _items[middle];
        if (item.X >= minX && item.X <= maxX && item.Z >= minZ && item.Z <= maxZ)
        {
            into.Add(middle);
        }

        var at = onX ? item.X : item.Z;
        if ((onX ? minX : minZ) <= at)
        {
            Query(from, middle, !onX, minX, minZ, maxX, maxZ, into);
        }

        if ((onX ? maxX : maxZ) >= at)
        {
            Query(middle + 1, to, !onX, minX, minZ, maxX, maxZ, into);
        }
    }
}

public sealed partial class NavigationService
{
    private long _anchorsResolved;

    private DepartureIndex?[] Index(int[] connections)
    {
        var lists = new List<Departure>?[Content.Contexts.Count];
        void Add(int context, Departure departure) => (lists[context] ??= []).Add(departure);
        foreach (var index in connections)
        {
            var connection = Content.Connections[index];
            var (a, b) = (connection.From, connection.To);
            Add(a.Context.Value - 1, new Departure(index, 2 * index, (2 * index) + 1, a.Position.X, a.Position.Z));
            if (connection.Bidirectional)
            {
                Add(b.Context.Value - 1, new Departure(index, (2 * index) + 1, 2 * index, b.Position.X, b.Position.Z));
            }
        }

        return [.. lists.Select(l => l is null ? null : new DepartureIndex([.. l]))];
    }

    private (TerrainContextId Context, double X, double Z) Endpoint(int endpoint)
    {
        var connection = Content.Connections[endpoint / 2];
        var end = endpoint % 2 == 0 ? connection.From : connection.To;
        return (end.Context, end.Position.X, end.Position.Z);
    }

    /// <summary>
    /// The leaf and component an endpoint stands in, resolved when a search first needs it. It is kept as values
    /// naming the leaf, so it holds nothing alive: there is at most one per authored endpoint. A change that
    /// could move the answer reaches that leaf, since the halo is far wider than the attachment tolerance.
    /// </summary>
    private bool Resolve(
        SimContext context, Profile profile, int endpoint, NavigationQuery query, out Summary leaf, out int component, ref bool failed)
    {
        var geometry = profile.Geometry;
        if (geometry.Anchors.TryGetValue(endpoint, out var anchor))
        {
            if (anchor.Component < 0 && anchor.Epoch == geometry.Epoch)
            {
                (leaf, component) = (null!, -1);
                return false;
            }

            if (anchor.Component >= 0 && Held(geometry, anchor.Leaf) is { Unknown: false } known)
            {
                (leaf, component) = (known, anchor.Component);
                return true;
            }
        }

        var (terrain, x, z) = Endpoint(endpoint);
        var unknown = false;
        _anchorsResolved++;
        var found = Attach(context, profile, terrain.Value - 1, x, z, query, out leaf, out component, ref unknown);
        if (unknown)
        {
            // Not an answer: ask again once the leaf can be derived.
            failed = true;
            geometry.Anchors.Remove(endpoint);
        }
        else
        {
            geometry.Anchors[endpoint] = new Anchor(found ? leaf.Dependency : default, found ? component : -1, geometry.Epoch);
        }

        return found;
    }
}
