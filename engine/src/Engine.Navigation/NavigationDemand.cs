namespace Engine.Navigation;

/// <summary>
/// Caller owned demand for detail meshes across related searches. A search given it keeps each mesh it used
/// until the owner lets it go, so repeating the search derives nothing. It holds only what its own searches
/// needed: <see cref="Advance"/> gives up what the round just ended did not use, <see cref="Reset"/> and
/// <see cref="Dispose"/> everything. Nothing releases it otherwise, so an owner that is done must say so. A
/// structural change drops the meshes it reaches, held or not. Scopes of one navigation share each mesh.
/// </summary>
public sealed class NavigationDemand : IDisposable
{
    private readonly NavigationService _navigation;
    private readonly Dictionary<Summary, long> _held = [];
    private readonly List<Summary> _stale = [];
    private long _round;
    private bool _disposed;

    internal NavigationDemand(NavigationService navigation) => _navigation = navigation;

    /// <summary>Meshes held now.</summary>
    public int Count
    {
        get
        {
            lock (_navigation.Gate)
            {
                return _held.Count;
            }
        }
    }

    /// <summary>Bytes of the meshes held now; a mesh other holders share is counted in full.</summary>
    public long Bytes
    {
        get
        {
            lock (_navigation.Gate)
            {
                long sum = 0;
                foreach (var (leaf, _) in _held)
                {
                    sum += leaf.Detail?.Bytes ?? 0;
                }

                return sum;
            }
        }
    }

    public int Capacity
    {
        get
        {
            lock (_navigation.Gate)
            {
                return _held.Capacity;
            }
        }
    }

    /// <summary>
    /// Ends a round of work: releases the meshes not used since the previous call, keeping the rest.
    /// </summary>
    public void Advance()
    {
        lock (_navigation.Gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _stale.Clear();
            foreach (var (leaf, used) in _held)
            {
                if (used < _round)
                {
                    _stale.Add(leaf);
                }
            }

            foreach (var leaf in _stale)
            {
                Release(leaf);
            }

            _stale.Clear();
            _round++;
            _navigation.Reclaim();
        }
    }

    /// <summary>Releases everything; the scope stays usable.</summary>
    public void Reset()
    {
        lock (_navigation.Gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ReleaseAll();
        }
    }

    public void TrimExcess()
    {
        lock (_navigation.Gate)
        {
            _held.TrimExcess();
            _stale.Clear();
            _stale.TrimExcess();
        }
    }

    public void Dispose()
    {
        lock (_navigation.Gate)
        {
            if (_disposed)
            {
                return;
            }

            ReleaseAll();
            _disposed = true;
        }
    }

    internal void CheckUsable(NavigationService navigation)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!ReferenceEquals(navigation, _navigation))
        {
            throw new ArgumentException("The demand scope belongs to another navigation.");
        }
    }

    internal void Note(Summary leaf)
    {
        if (!_held.ContainsKey(leaf))
        {
            leaf.Demand++;
            leaf.Scopes.Add(this);
        }

        _held[leaf] = _round;
    }

    /// <summary>The leaf was replaced; its mesh is gone already. Allocates nothing.</summary>
    internal void Forget(Summary leaf)
    {
        if (_held.Remove(leaf))
        {
            leaf.Demand--;
        }
    }

    private void Release(Summary leaf)
    {
        Forget(leaf);
        leaf.Scopes.Remove(this);
    }

    private void ReleaseAll()
    {
        foreach (var (leaf, _) in _held)
        {
            leaf.Demand--;
            leaf.Scopes.Remove(this);
        }

        _held.Clear();
        _navigation.Reclaim();
    }
}
