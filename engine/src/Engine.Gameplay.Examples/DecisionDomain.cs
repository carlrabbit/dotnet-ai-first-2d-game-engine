using Engine.Gameplay.Coordination;
using System.Runtime.CompilerServices;
using Engine.Gameplay.Items;
using Engine.Gameplay.Projections;
using Engine.Search;
using Engine.Simulation;

namespace Engine.Gameplay.Examples;

public enum DecisionActionKind
{
    Walk = 1,
    Take,
    Cook,
    Eat,
    Put,
}

/// <summary>One step of a plan. Unused members are default.</summary>
public readonly record struct DecisionAction(
    DecisionActionKind Kind, EntityId Place, DefinitionId<GoodsDefinition> Good, DefinitionId<DecisionRecipe> Recipe, long Amount);

public enum DecisionGoal : byte
{
    None,

    /// <summary>Eat one meal.</summary>
    Eat,

    /// <summary>The work intention: bring water to the pantry.</summary>
    Supply,
}

public record struct DecisionState
{
    /// <summary>The place the actor is at, or -1 where it started.</summary>
    public int At;
    public long Elapsed;
    public long Energy;
    public long Spent;
    public bool Walked;
    public bool Done;
}

/// <summary>Everything the future of a state depends on.</summary>
public struct DecisionKey : IEquatable<DecisionKey>
{
    public int At;
    public long Energy;
    public bool Walked;
    public bool Done;
    public Amounts Stock;

    [InlineArray(DecisionView.StockEntries)]
    public struct Amounts
    {
        private int _first;
    }

    public readonly bool Equals(DecisionKey other) =>
        At == other.At && Energy == other.Energy && Walked == other.Walked && Done == other.Done &&
        ((ReadOnlySpan<int>)Stock).SequenceEqual(other.Stock);

    public readonly override bool Equals(object? obj) => obj is DecisionKey other && Equals(other);

    public readonly override int GetHashCode()
    {
        var hash = default(HashCode);
        hash.Add(At);
        hash.Add(Energy);
        hash.Add(Done);
        foreach (var amount in (ReadOnlySpan<int>)Stock)
        {
            hash.Add(amount);
        }

        return hash.ToHashCode();
    }
}

/// <summary>
/// The detached, subjective input of one evaluation: the actor, the places it knows of and what it believes is
/// there. Filled during gather; search reads nothing else.
/// </summary>
public sealed class DecisionView
{
    public const int Places = 8;
    public const int Goods = 8;
    public const int Recipes = 8;
    public const int StockEntries = 32;

    public EntityId Actor;
    public DecisionGoal Goal;
    public long Energy;
    public int Kitchen = -1;
    public int Pantry = -1;
    public int PlaceCount;
    public int GoodCount;
    public int RecipeCount;
    public int RouteQueries;
    public int Opportunities;

    /// <summary>Retained facts read, ones naming what was already listed, and ones that did not fit.</summary>
    public int Facts;
    public int Duplicates;
    public int Overflows;

    /// <summary>
    /// Facts this problem needs and the actor does not have: a relevant good at a known place with no belief
    /// about it, or a known place whose way could not be told. Places nobody knows of are not counted.
    /// </summary>
    public int Unknowns;

    public EntityId[] Place { get; } = new EntityId[Places];

    /// <summary>Microseconds from the start (row 0) or from place i (row i + 1) to each place.</summary>
    public long[] Travel { get; } = new long[(Places + 1) * Places];

    public DefinitionId<GoodsDefinition>[] Good { get; } = new DefinitionId<GoodsDefinition>[Goods];

    /// <summary>Where each good stands in the goods catalog, as claim pools name it.</summary>
    public int[] CatalogIndex { get; } = new int[Goods];

    /// <summary>How many of a good one recipe or the goal uses at once.</summary>
    public int[] Wanted { get; } = new int[Goods];

    public (DefinitionId<DecisionRecipe> Id, DecisionRecipe Recipe)[] Recipe { get; } =
        new (DefinitionId<DecisionRecipe>, DecisionRecipe)[Recipes];

    public StockBaseline<GoodsDefinition> Stock { get; } = new(StockEntries);

    public MassBaseline Mass { get; } = new(16);

    /// <summary>What others have promised themselves of the known stock, when claims are composed.</summary>
    public ClaimBaseline<PlaceGood> Claims { get; } = new(StockEntries);
    public bool Claiming;

    /// <summary>Every stove of the kitchen is promised to others.</summary>
    public bool NoStove;

    public long[] UnitMass { get; } = new long[Goods];

    public void Clear()
    {
        Actor = default;
        Goal = DecisionGoal.None;
        (Energy, Kitchen, Pantry, PlaceCount, GoodCount, RecipeCount, RouteQueries, Opportunities) = (0, -1, -1, 0, 0, 0, 0, 0);
        (Facts, Duplicates, Overflows, Unknowns) = (0, 0, 0, 0);
        Stock.Clear();
        Mass.Clear();
        Claims.Clear();
        (Claiming, NoStove) = (false, false);
    }

    public int IndexOfGood(DefinitionId<GoodsDefinition> good) => Good.AsSpan(0, GoodCount).IndexOf(good);
}

/// <summary>The variable sized branch state: changed stock and changed carried mass.</summary>
public sealed class DecisionBranches(int slots) : IBranchStorage
{
    public BranchSlices<StockDelta> Stock { get; } = new(slots, DecisionView.StockEntries);

    public BranchSlices<MassDelta> Mass { get; } = new(slots, 16);

    public BranchSlices<ClaimDelta> Claims { get; } = new(slots, DecisionView.StockEntries);

    public void Initialize(int slot)
    {
        Claims.Initialize(slot);
        Stock.Initialize(slot);
        Mass.Initialize(slot);
    }

    public void Copy(int from, int to)
    {
        Claims.Copy(from, to);
        Stock.Copy(from, to);
        Mass.Copy(from, to);
    }

    public void Reset(int slot)
    {
        Claims.Reset(slot);
        Stock.Reset(slot);
        Mass.Reset(slot);
    }
}

/// <summary>
/// Walk, take, cook, eat or put, over one <see cref="DecisionView"/>. Clones and survivors differ only in what
/// their view holds. Cost is projected time plus one second for each unit of energy.
/// </summary>
public sealed class DecisionDomain(DecisionView view, DecisionBranches branches)
    : ISearchDomain<DecisionState, DecisionAction, long, DecisionKey>
{
    public static readonly long TakeTime = 200_000;
    public static readonly long EatTime = 500_000;
    public static readonly long PutTime = 200_000;
    private const long EnergyCost = 1_000_000;

    /// <summary>Missing beliefs, and anything gathered that did not fit, leave the answer open.</summary>
    public bool HasUnknowns => view.Unknowns > 0 || view.Overflows > 0;

    public void Initialize(BranchWriter<DecisionState> root) => root.Scalar = new DecisionState { At = -1, Energy = view.Energy };

    public void Expand(BranchView<DecisionState> parent, SearchExpansion<DecisionState, DecisionAction> expansion)
    {
        var state = parent.Scalar;
        var at = state.At;
        if (at >= 0)
        {
            var here = view.Place[at];
            for (var g = 0; g < view.GoodCount && !expansion.Stopped; g++)
            {
                Take(parent, expansion, here, g);
            }

            if (at == view.Kitchen && !view.NoStove)
            {
                for (var r = 0; r < view.RecipeCount && !expansion.Stopped; r++)
                {
                    Cook(parent, expansion, r);
                }
            }

            if (at == view.Pantry && view.Goal == DecisionGoal.Supply)
            {
                Put(parent, expansion, here);
            }
        }

        if (view.Goal == DecisionGoal.Eat)
        {
            Eat(parent, expansion);
        }

        // Walking straight on from a walk is never needed: the places are reached directly.
        if (!state.Walked)
        {
            for (var p = 0; p < view.PlaceCount && !expansion.Stopped; p++)
            {
                if (p != at && Useful(parent.Slot, p) &&
                    expansion.TryBegin(new(DecisionActionKind.Walk, view.Place[p], default, default, 0), out var child))
                {
                    var travel = view.Travel[((at + 1) * DecisionView.Places) + p];
                    if (travel < 0)
                    {
                        expansion.Unknown();
                        continue;
                    }

                    child.Scalar.Elapsed += travel;
                    child.Scalar.At = p;
                    child.Scalar.Walked = true;
                    expansion.Admit();
                }
            }
        }
    }

    public bool IsGoal(BranchView<DecisionState> state) => state.Scalar.Done;

    public long Rank(BranchView<DecisionState> state) => Score(state);

    public long Score(BranchView<DecisionState> state) => state.Scalar.Elapsed + (state.Scalar.Spent * EnergyCost);

    public int CompareRank(in long left, in long right) => left.CompareTo(right);

    public int CompareScore(in long left, in long right) => left.CompareTo(right);

    public bool TryBound(BranchView<DecisionState> state, out long optimistic)
    {
        // Costs only add up, and finishing takes at least the shortest finishing action.
        optimistic = Score(state) + (state.Scalar.Done ? 0 : PutTime);
        return true;
    }

    public bool TryKey(BranchView<DecisionState> state, out DecisionKey key)
    {
        key = new DecisionKey
        {
            At = state.Scalar.At,
            Energy = state.Scalar.Energy,
            Walked = state.Scalar.Walked,
            Done = state.Scalar.Done,
        };
        foreach (var delta in branches.Stock.Items(state.Slot))
        {
            key.Stock[delta.Entry] = (int)delta.Delta;
        }

        return true;
    }

    private long Amount(int slot, EntityId holder, int good) =>
        view.Stock.TryAmount(branches.Stock, slot, holder, view.Good[good], out var amount) ? amount : 0;

    private bool Useful(int slot, int place)
    {
        if (place == view.Kitchen || (place == view.Pantry && view.Goal == DecisionGoal.Supply))
        {
            return true;
        }

        for (var g = 0; g < view.GoodCount; g++)
        {
            if (Amount(slot, view.Place[place], g) > 0 && Amount(slot, view.Actor, g) < view.Wanted[g])
            {
                return true;
            }
        }

        return false;
    }

    private void Take(
        BranchView<DecisionState> parent, SearchExpansion<DecisionState, DecisionAction> expansion, EntityId here, int good)
    {
        // Taking from the pantry what is to be brought there would be no work at all.
        if (view.Goal == DecisionGoal.Supply && good == 0 && view.Pantry >= 0 && here == view.Place[view.Pantry])
        {
            return;
        }

        var missing = view.Wanted[good] - Amount(parent.Slot, view.Actor, good);
        var amount = Math.Min(missing, Amount(parent.Slot, here, good));
        var pool = new PlaceGood(here, good < view.GoodCount ? view.CatalogIndex[good] : 0);
        if (view.Claiming && view.Claims.TryFree(branches.Claims, parent.Slot, pool, out var free))
        {
            amount = Math.Min(amount, free);
        }

        if (amount <= 0 ||
            !expansion.TryBegin(new(DecisionActionKind.Take, here, view.Good[good], default, amount), out var child))
        {
            return;
        }

        if (((view.Claiming ? view.Claims.TryAdd(branches.Claims, child.Slot, pool, amount) : null) ??
            view.Stock.TryTransfer(branches.Stock, child.Slot, here, view.Actor, view.Good[good], amount) ??
            view.Mass.TryChange(branches.Mass, child.Slot, view.Actor, amount * view.UnitMass[good], default, 0)) is { } refused)
        {
            Discard(expansion, refused);
            return;
        }

        child.Scalar.Elapsed += TakeTime;
        child.Scalar.Walked = false;
        expansion.Admit();
    }

    private void Cook(BranchView<DecisionState> parent, SearchExpansion<DecisionState, DecisionAction> expansion, int index)
    {
        var (id, recipe) = view.Recipe[index];
        var output = view.IndexOfGood(recipe.Output);
        if (output < 0 || Amount(parent.Slot, view.Actor, output) >= view.Wanted[output] ||
            !expansion.TryBegin(new(DecisionActionKind.Cook, view.Place[view.Kitchen], recipe.Output, id, 0), out var child))
        {
            return;
        }

        if (child.Scalar.Energy < recipe.Energy)
        {
            expansion.Refuse();
            return;
        }

        if ((Change(child.Slot, recipe.First, -recipe.FirstAmount) ??
            Change(child.Slot, recipe.Second, -recipe.SecondAmount) ??
            Change(child.Slot, recipe.Output, recipe.OutputAmount)) is { } refused)
        {
            Discard(expansion, refused);
            return;
        }

        child.Scalar.Energy -= recipe.Energy;
        child.Scalar.Spent += recipe.Energy;
        child.Scalar.Elapsed += recipe.Duration.Microseconds;
        child.Scalar.Walked = false;
        expansion.Admit();
    }

    private void Eat(BranchView<DecisionState> parent, SearchExpansion<DecisionState, DecisionAction> expansion)
    {
        // The goal good is listed first.
        if (view.GoodCount == 0 || Amount(parent.Slot, view.Actor, 0) <= 0 ||
            !expansion.TryBegin(new(DecisionActionKind.Eat, default, view.Good[0], default, 1), out var child))
        {
            return;
        }

        if (Change(child.Slot, view.Good[0], -1) is { } refused)
        {
            Discard(expansion, refused);
            return;
        }

        child.Scalar.Elapsed += EatTime;
        child.Scalar.Done = true;
        expansion.Admit();
    }

    private void Put(BranchView<DecisionState> parent, SearchExpansion<DecisionState, DecisionAction> expansion, EntityId here)
    {
        // The goal good is listed first.
        var amount = Amount(parent.Slot, view.Actor, 0);
        if (amount <= 0 ||
            !expansion.TryBegin(new(DecisionActionKind.Put, here, view.Good[0], default, amount), out var child))
        {
            return;
        }

        if (view.Stock.TryTransfer(branches.Stock, child.Slot, view.Actor, here, view.Good[0], amount) is { } refused)
        {
            Discard(expansion, refused);
            return;
        }

        child.Scalar.Elapsed += PutTime;
        child.Scalar.Done = true;
        expansion.Admit();
    }

    // Not knowing, not fitting and not possible are three different answers.
    private static void Discard(SearchExpansion<DecisionState, DecisionAction> expansion, string reason)
    {
        if (reason == ProjectionRejection.Unknown)
        {
            expansion.Unknown();
        }
        else if (reason == ProjectionRejection.Scratch)
        {
            expansion.Overflow();
        }
        else
        {
            expansion.Refuse();
        }
    }

    private string? Change(int slot, DefinitionId<GoodsDefinition> good, long amount)
    {
        if (amount == 0)
        {
            return null;
        }

        var index = view.IndexOfGood(good);
        if (index < 0)
        {
            return ProjectionRejection.Unknown;
        }

        return view.Stock.TryChange(branches.Stock, slot, view.Actor, good, amount) ??
            view.Mass.TryChange(branches.Mass, slot, view.Actor, amount * view.UnitMass[index], default, 0);
    }
}
