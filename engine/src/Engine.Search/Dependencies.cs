namespace Engine.Search;

/// <summary>A finite graph of numbered nodes, each with ordered dependencies.</summary>
public interface IDependencyGraph
{
    /// <summary>Whether a node is already available, so that its dependencies are not needed.</summary>
    bool IsAvailable(int node);

    /// <summary>The dependency at <paramref name="ordinal"/>, or false after the last one.</summary>
    bool TryGetDependency(int node, int ordinal, out int dependency);
}

public readonly record struct TraversalResult(
    int Ordered, int Nodes, int Edges, int Cycles, int Duplicates, bool Truncated);

/// <summary>
/// Iterative depth first traversal with preallocated marks and stack. The order places every dependency before
/// what needs it, except along an edge that closes a cycle, which is counted and not followed.
/// </summary>
public sealed class DependencyTraversal
{
    private const byte Unseen = 0;
    private const byte Active = 1;
    private const byte Done = 2;

    private readonly byte[] _marks;
    private readonly (int Node, int Next)[] _stack;
    private readonly int[] _order;
    private readonly int[] _touched;
    private int _touchedCount;
    private int _ordered;

    public DependencyTraversal(int nodes, int depth)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(nodes, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(depth, 1);
        _marks = new byte[nodes];
        _stack = new (int, int)[depth];
        _order = new int[nodes];
        _touched = new int[nodes];
    }

    /// <summary>The nodes of the last traversal, dependencies first.</summary>
    public ReadOnlySpan<int> Order => _order.AsSpan(0, _ordered);

    public TraversalResult Run<TGraph>(ReadOnlySpan<int> roots, TGraph graph, int maxEdges = int.MaxValue)
        where TGraph : IDependencyGraph
    {
        for (var i = 0; i < _touchedCount; i++)
        {
            _marks[_touched[i]] = Unseen;
        }

        _touchedCount = 0;
        _ordered = 0;
        int edges = 0, cycles = 0, duplicates = 0;
        var truncated = false;
        foreach (var root in roots)
        {
            if (_marks[root] != Unseen)
            {
                duplicates++;
                continue;
            }

            var top = 0;
            Enter(root, ref top);
            while (top > 0)
            {
                ref var frame = ref _stack[top - 1];
                var dependency = 0;
                var more = !graph.IsAvailable(frame.Node) && graph.TryGetDependency(frame.Node, frame.Next, out dependency);
                if (more && edges == maxEdges)
                {
                    truncated = true;
                    more = false;
                }

                if (!more)
                {
                    _marks[frame.Node] = Done;
                    _order[_ordered++] = frame.Node;
                    top--;
                    continue;
                }

                frame.Next++;
                edges++;
                switch (_marks[dependency])
                {
                    case Active:
                        cycles++;
                        break;
                    case Done:
                        duplicates++;
                        break;
                    default:
                        if (top == _stack.Length)
                        {
                            truncated = true;
                        }
                        else
                        {
                            Enter(dependency, ref top);
                        }

                        break;
                }
            }
        }

        return new TraversalResult(_ordered, _touchedCount, edges, cycles, duplicates, truncated);
    }

    private void Enter(int node, ref int top)
    {
        _marks[node] = Active;
        _touched[_touchedCount++] = node;
        _stack[top++] = (node, 0);
    }
}
