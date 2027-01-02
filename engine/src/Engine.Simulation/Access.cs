using System.Collections.ObjectModel;

namespace Engine.Simulation;

public enum AccessMode
{
    Read,

    /// <summary>Read and write values of existing members in a key range.</summary>
    Write,

    /// <summary>
    /// Add and remove members of a component store, pairs of a relationship store, or schedule, cancel and
    /// reschedule requests of a request queue. Always covers the whole store.
    /// </summary>
    Structure,
}

/// <summary>One declared access to one store.</summary>
public readonly record struct Claim(Store Store, AccessMode Mode, KeyRange Keys);

/// <summary>Factories for claims.</summary>
public static class Access
{
    public static Claim Read(Store store) => new(store, AccessMode.Read, KeyRange.All);

    public static Claim Read(Store store, KeyRange keys) => new(store, AccessMode.Read, keys);

    public static Claim Write(Store store) => new(store, AccessMode.Write, KeyRange.All);

    public static Claim Write(Store store, KeyRange keys) => new(store, AccessMode.Write, keys);

    public static Claim Structure(Store store) => new(store, AccessMode.Structure, KeyRange.All);
}

/// <summary>
/// The normalized access of an operation. The same object decides admission (which operations may run
/// together) and runtime enforcement (what a running operation may touch), so the two cannot disagree.
/// </summary>
public sealed class AccessSet
{
    private readonly Claim[] _claims;
    private readonly ReadOnlyCollection<Claim> _view;

    private AccessSet(bool exclusive, Claim[] claims, SimulationWorld? world, StoreAccess[] stores)
    {
        IsExclusive = exclusive;
        _claims = claims;
        _view = Array.AsReadOnly(claims);
        World = world;
        Stores = stores;
    }

    /// <summary>Everything, including entity lifecycle. Conflicts with every other access set.</summary>
    public static AccessSet Exclusive { get; } = new(true, [], null, []);

    /// <summary>Touches no store.</summary>
    public static AccessSet None { get; } = new(false, [], null, []);

    public bool IsExclusive { get; }

    public IReadOnlyList<Claim> Claims => _view;

    internal bool CanWrite => IsExclusive || Array.Exists(_claims, c => c.Mode != AccessMode.Read);

    internal SimulationWorld? World { get; }

    internal StoreAccess[] Stores { get; }

    public static AccessSet Of(params Claim[] claims)
    {
        ArgumentNullException.ThrowIfNull(claims);
        if (claims.Length == 0)
        {
            return None;
        }

        SimulationWorld? world = null;
        foreach (var claim in claims)
        {
            ArgumentNullException.ThrowIfNull(claim.Store);
            world ??= claim.Store.World;
            if (!ReferenceEquals(world, claim.Store.World))
            {
                throw new SimulationException("world.mismatch", "One access set cannot span two worlds.");
            }

            if (!claim.Store.AllowsKeyRanges && claim.Keys != KeyRange.All)
            {
                throw new SimulationException("access.keys", $"Store '{claim.Store.Name}' is claimed as a whole.");
            }

            if (claim.Mode == AccessMode.Structure && !claim.Store.AllowsStructure)
            {
                throw new SimulationException("access.structure", $"Store '{claim.Store.Name}' has fixed addresses.");
            }
        }

        var stores = claims.GroupBy(c => c.Store).OrderBy(g => g.Key.Id).Select(StoreAccess.From).ToArray();
        return new AccessSet(false, (Claim[])claims.Clone(), world, stores);
    }

    /// <summary>The transitive access of a composed operation is the union of its parts.</summary>
    public static AccessSet Union(params AccessSet[] sets)
    {
        ArgumentNullException.ThrowIfNull(sets);
        return sets.Any(s => s.IsExclusive) ? Exclusive : Of([.. sets.SelectMany(s => s._claims)]);
    }

    public bool ConflictsWith(AccessSet other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (IsExclusive || other.IsExclusive)
        {
            return true;
        }

        int i = 0, j = 0;
        while (i < Stores.Length && j < other.Stores.Length)
        {
            var a = Stores[i];
            var b = other.Stores[j];
            if (a.Store.Id < b.Store.Id)
            {
                i++;
            }
            else if (a.Store.Id > b.Store.Id)
            {
                j++;
            }
            else
            {
                if (a.Structure || b.Structure || Overlap(a.Written, b.Readable) || Overlap(b.Written, a.Readable))
                {
                    return true;
                }

                i++;
                j++;
            }
        }

        return false;
    }

    internal StoreAccess? Find(Store store)
    {
        foreach (var access in Stores)
        {
            if (ReferenceEquals(access.Store, store))
            {
                return access;
            }
        }

        return null;
    }

    private static bool Overlap(KeyRange[] a, KeyRange[] b)
    {
        foreach (var x in a)
        {
            foreach (var y in b)
            {
                if (x.Overlaps(y))
                {
                    return true;
                }
            }
        }

        return false;
    }
}

/// <summary>Merged, sorted, disjoint ranges of one store. Writable keys are also readable.</summary>
internal sealed class StoreAccess(Store store, bool structure, KeyRange[] readable, KeyRange[] written)
{
    public static StoreAccess Unrestricted(Store store) => new(store, true, [KeyRange.All], [KeyRange.All]);

    public Store Store { get; } = store;

    public bool Structure { get; } = structure;

    public KeyRange[] Readable { get; } = readable;

    public KeyRange[] Written { get; } = written;

    public static StoreAccess From(IGrouping<Store, Claim> claims)
    {
        if (claims.Any(c => c.Mode == AccessMode.Structure))
        {
            return Unrestricted(claims.Key);
        }

        return new StoreAccess(
            claims.Key,
            false,
            Merge(claims.Select(c => c.Keys)),
            Merge(claims.Where(c => c.Mode == AccessMode.Write).Select(c => c.Keys)));
    }

    public static bool Contains(KeyRange[] ranges, int key)
    {
        // Almost every operation claims one range per store.
        for (var i = 0; i < ranges.Length; i++)
        {
            if (ranges[i].Contains(key))
            {
                return true;
            }
        }

        return false;
    }

    private static KeyRange[] Merge(IEnumerable<KeyRange> ranges)
    {
        var result = new List<KeyRange>();
        foreach (var range in ranges.Where(r => !r.IsEmpty).OrderBy(r => r.Start))
        {
            if (result.Count > 0 && range.Start <= result[^1].End)
            {
                result[^1] = new KeyRange(result[^1].Start, Math.Max(result[^1].End, range.End));
            }
            else
            {
                result.Add(range);
            }
        }

        return [.. result];
    }
}
