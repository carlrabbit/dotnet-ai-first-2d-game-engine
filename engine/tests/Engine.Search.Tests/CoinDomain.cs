namespace Engine.Search.Tests;

public record struct Coins(int Sum, long Cost);

public record struct Coin(int Value, int Price);

/// <summary>Reach exactly a target sum at the least price. Small enough to check exhaustively.</summary>
public sealed class CoinDomain(int target, params Coin[] coins)
    : ISearchDomain<Coins, int, long, int>
{
    public bool Keys { get; set; } = true;

    public bool Bounds { get; set; } = true;

    public CancellationTokenSource? CancelOnExpand { get; set; }

    public void Initialize(BranchWriter<Coins> root) => root.Scalar = default;

    public void Expand(BranchView<Coins> parent, SearchExpansion<Coins, int> expansion)
    {
        CancelOnExpand?.Cancel();
        for (var i = 0; i < coins.Length; i++)
        {
            if (!expansion.TryBegin(i, out var child))
            {
                return;
            }

            child.Scalar.Sum += coins[i].Value;
            child.Scalar.Cost += coins[i].Price;
            if (child.Scalar.Sum > target)
            {
                expansion.Refuse();
            }
            else
            {
                expansion.Admit();
            }
        }
    }

    public bool IsGoal(BranchView<Coins> state) => state.Scalar.Sum == target;

    public long Rank(BranchView<Coins> state) => state.Scalar.Cost;

    public long Score(BranchView<Coins> state) => state.Scalar.Cost;

    public int CompareRank(in long left, in long right) => left.CompareTo(right);

    public int CompareScore(in long left, in long right) => left.CompareTo(right);

    public bool TryBound(BranchView<Coins> state, out long optimistic)
    {
        // Every further coin costs at least one; a goal state is its own best.
        optimistic = state.Scalar.Sum == target ? state.Scalar.Cost : state.Scalar.Cost + 1;
        return Bounds;
    }

    public bool TryKey(BranchView<Coins> state, out int key)
    {
        key = state.Scalar.Sum;
        return Keys;
    }

    /// <summary>The cheapest price within <paramref name="depth"/> coins, by exhaustion.</summary>
    public long? Oracle(int depth, int sum = 0, long cost = 0)
    {
        if (sum == target)
        {
            return cost;
        }

        if (depth == 0 || sum > target)
        {
            return null;
        }

        long? best = null;
        foreach (var coin in coins)
        {
            if (Oracle(depth - 1, sum + coin.Value, cost + coin.Price) is { } found && (best is null || found < best))
            {
                best = found;
            }
        }

        return best;
    }
}
