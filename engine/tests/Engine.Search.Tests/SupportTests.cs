namespace Engine.Search.Tests;

public class SupportTests
{
    private readonly record struct Option(int Cost, int Value, bool Allowed);

    private readonly struct IsAllowed : IPredicate<Option>
    {
        public bool Matches(in Option value) => value.Allowed;
    }

    private readonly struct Cost : IKeySelector<Option, int>
    {
        public int Select(in Option value) => value.Cost;
    }

    private readonly struct Value : IKeySelector<Option, int>
    {
        public int Select(in Option value) => value.Value;
    }

    [Test]
    public async Task Selection_orders_lexicographically_and_keeps_the_earliest_tie()
    {
        var buffer = new CandidateBuffer<Option>(4);
        buffer.TryAdd(new(1, 1, false));
        buffer.TryAdd(new(2, 3, true));
        buffer.TryAdd(new(2, 5, true));
        buffer.TryAdd(new(2, 5, true));
        await Assert.That(buffer.TryAdd(new(0, 9, true))).IsFalse();
        await Assert.That(buffer.Refused).IsEqualTo(1);
        var rank = new Then<Option, Ascending<Option, int, Cost>, Descending<Option, int, Value>>(new(default), new(default));
        await Assert.That(Selection.TryBest(buffer.Items, default(IsAllowed), rank, out var index)).IsTrue();
        await Assert.That(index).IsEqualTo(2);
        var none = new Not<Option, Or<Option, IsAllowed, Always<Option>>>(default);
        await Assert.That(Selection.TryBest(buffer.Items, none, rank, out _)).IsFalse();
        await Assert.That(buffer.TryCopyTo(new Option[2], out var required)).IsFalse();
        await Assert.That(required).IsEqualTo(4);
    }

    [Test]
    public async Task Forks_copy_only_their_own_state_and_stale_handles_are_refused()
    {
        var slices = new BranchSlices<int>(3, 2);
        var workspace = new BranchWorkspace<int>(3, slices);
        var other = new BranchWorkspace<int>(3);
        workspace.Begin();
        other.Begin();
        workspace.TryRoot(out var root);
        workspace.Write(root).Scalar = 7;
        slices.TryAdd(root.Slot, 1);
        workspace.TryFork(root, out var child);
        workspace.Write(child).Scalar++;
        slices.TryAdd(child.Slot, 2);
        await Assert.That(slices.TryAdd(child.Slot, 3)).IsFalse();
        await Assert.That(workspace.Read(root).Scalar).IsEqualTo(7);
        await Assert.That(slices.Count(root.Slot)).IsEqualTo(1);
        await Assert.That(slices.Items(child.Slot).ToArray()).IsEquivalentTo(new[] { 1, 2 });

        await Assert.That(() => other.Read(root).Scalar).Throws<InvalidOperationException>();
        workspace.Release(child);
        await Assert.That(() => workspace.Release(child)).Throws<InvalidOperationException>();
        workspace.TryFork(root, out var reused);
        await Assert.That(reused.Slot).IsEqualTo(child.Slot);
        await Assert.That(workspace.IsLive(child)).IsFalse();
        workspace.TryFork(root, out _);
        await Assert.That(workspace.TryFork(root, out _)).IsFalse();
        workspace.Begin();
        await Assert.That(workspace.IsLive(root)).IsFalse();
        await Assert.That(workspace.Live).IsEqualTo(0);
    }

    [Test]
    public async Task An_exhausted_pool_refuses_and_a_lease_returns_once()
    {
        var pool = new WorkspacePool<object>(1, _ => new object());
        await Assert.That(pool.TryLease(out var first)).IsTrue();
        await Assert.That(pool.TryLease(out _)).IsFalse();
        first.Dispose();
        await Assert.That(pool.TryLease(out var second)).IsTrue();
        first.Dispose();
        await Assert.That(pool.Leased).IsEqualTo(1);
        await Assert.That(() => first.Value).Throws<InvalidOperationException>();
        second.Dispose();
    }

    private sealed class Graph(int[][] edges, params int[] available) : IDependencyGraph
    {
        public bool IsAvailable(int node) => available.Contains(node);

        public bool TryGetDependency(int node, int ordinal, out int dependency)
        {
            dependency = ordinal < edges[node].Length ? edges[node][ordinal] : -1;
            return dependency >= 0;
        }
    }

    [Test]
    public async Task Dependencies_come_first_and_shared_ones_and_cycles_are_counted()
    {
        // 0 needs 1 and 2, both need 3, and 3 needs 0 again.
        int[][] edges = [[1, 2], [3], [3], [0]];
        var traversal = new DependencyTraversal(4, 4);
        var result = traversal.Run([0], new Graph(edges));
        await Assert.That(traversal.Order.ToArray()).IsEquivalentTo(new[] { 3, 1, 2, 0 }, TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(result.Cycles).IsEqualTo(1);
        await Assert.That(result.Duplicates).IsEqualTo(1);
        await Assert.That(result.Truncated).IsFalse();

        var seeded = traversal.Run([0], new Graph(edges, 3));
        await Assert.That(seeded.Cycles).IsEqualTo(0);
        await Assert.That(traversal.Run([0], new Graph(edges), maxEdges: 1).Truncated).IsTrue();
        await Assert.That(new DependencyTraversal(4, 1).Run([0], new Graph(edges)).Truncated).IsTrue();
    }
}
