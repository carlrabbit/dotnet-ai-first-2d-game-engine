using System.Collections.Immutable;
using Engine.Simulation;

namespace Engine.Gameplay.Activities;

/// <summary>Where a step is compiled: its typed state slot, its branch and what is live around it.</summary>
internal sealed record Scope<TState>(
    StateSlot<TState> State,
    string Path,
    int Branch,
    ImmutableHashSet<(Type, int)> States,
    ImmutableHashSet<int> Branches,
    ImmutableHashSet<ActivityDefinition> Calls)
    where TState : unmanaged
{
    public Scope<TState> In(string part) => this with { Path = $"{Path}/{part}" };
}

internal sealed class CompiledActivity
{
    public required string Name { get; init; }

    public required Type StateType { get; init; }

    public required int Index { get; init; }

    public required int Entry { get; init; }

    public required Node[] Nodes { get; init; }

    public required int BranchCount { get; init; }

    public required Slot[] Slots { get; init; }

    public required ObligationSlot[] Obligations { get; init; }
}

/// <summary>
/// Flattens one definition. Subactivities are inlined at their call sites, so there is no call stack at
/// runtime; branches, state, obligation and interest slots are assigned here and reused where the steps that
/// use them can never be live together.
/// </summary>
internal sealed class Compiler(ActivityGroup group)
{
    private readonly List<Node> _nodes = [];
    private readonly List<Slot> _slots = [];
    private readonly List<ObligationSlot> _obligations = [];
    private readonly List<(Type, int)> _stateLog = [];
    private readonly List<int> _branchLog = [];
    private readonly Dictionary<Type, int> _holds = [];
    private readonly Dictionary<Type, int> _interests = [];
    private int _branchCount = 1;

    public static void ReadOnly<TArgs, TResult>(Operation<TArgs, TResult> query)
    {
        if (query.Access.IsExclusive || query.Access.Claims.Any(c => c.Mode != AccessMode.Read))
        {
            throw new ActivityException("activity.query", $"'{query.Name}' is used as a query but does not declare read only access.");
        }
    }

    public CompiledActivity Compile<TState>(ActivityDefinition<TState> definition, int index)
        where TState : unmanaged
    {
        var steps = Defined(definition);
        var state = State<TState>(0);
        var scope = new Scope<TState>(
            state,
            definition.Name,
            0,
            [(typeof(TState), 0)],
            [0],
            [definition]);
        var end = Emit(new CompleteNode<TState>(), scope.In("complete"), 0);
        var entry = Sequence(steps, scope, end);
        return new CompiledActivity
        {
            Name = definition.Name,
            StateType = typeof(TState),
            Index = index,
            Entry = entry,
            Nodes = [.. _nodes],
            BranchCount = _branchCount,
            Slots = [.. _slots.Distinct()],
            Obligations = [.. _obligations],
        };
    }

    /// <summary>Compiles the steps back to front and returns the entry node.</summary>
    public int Sequence<TState>(IReadOnlyList<Step<TState>> steps, Scope<TState> scope, int next)
        where TState : unmanaged
    {
        if (steps.Count == 0)
        {
            throw new ActivityException("activity.empty", $"'{scope.Path}' has no steps.");
        }

        for (var i = steps.Count - 1; i >= 0; i--)
        {
            next = steps[i].Compile(this, scope.In($"{i}.{steps[i].Label}"), next);
        }

        return next;
    }

    public int Emit<TState>(Node<TState> node, Scope<TState> scope, int next)
        where TState : unmanaged
    {
        node.Index = _nodes.Count;
        node.Next = next;
        node.Path = scope.Path;
        node.State = scope.State;
        _nodes.Add(node);
        return node.Index;
    }

    public int Call<TParent, TSub>(ActivityDefinition<TSub> definition, CallStep<TParent, TSub> call, Scope<TParent> scope, int next)
        where TParent : unmanaged
        where TSub : unmanaged
    {
        if (scope.Calls.Contains(definition))
        {
            throw new ActivityException("activity.recursive", $"'{definition.Name}' calls itself at {scope.Path}.");
        }

        var steps = Defined(definition);
        var index = 0;
        while (scope.States.Contains((typeof(TSub), index)))
        {
            index++;
        }

        var sub = State<TSub>(index);
        _stateLog.Add((typeof(TSub), index));
        var inner = new Scope<TSub>(
            sub,
            $"{scope.Path}/{definition.Name}",
            scope.Branch,
            scope.States.Add((typeof(TSub), index)),
            scope.Branches,
            scope.Calls.Add(definition));
        var back = Emit(new ReturnNode<TParent, TSub>(call.Result, sub), scope.In("return"), next);
        var entry = Sequence(steps, inner, back);
        return Emit(new EnterNode<TParent, TSub>(call.Parameters, sub), scope, entry);
    }

    public int Fork<TState>(IReadOnlyList<Step<TState>>[] branches, Scope<TState> scope, int next)
        where TState : unmanaged
    {
        if (branches.Length < 2)
        {
            throw new ActivityException("activity.fork", $"'{scope.Path}' forks fewer than two branches.");
        }

        var children = new int[branches.Length];
        var entries = new int[branches.Length];
        var statesBefore = _stateLog.Count;
        var branchesBefore = _branchLog.Count;
        for (var i = 0; i < branches.Length; i++)
        {
            // What earlier siblings use is live at the same time.
            var usedStates = scope.States.Union(_stateLog.Skip(statesBefore));
            var usedBranches = scope.Branches.Union(_branchLog.Skip(branchesBefore));
            var child = 0;
            while (usedBranches.Contains(child))
            {
                child++;
            }

            children[i] = child;
            _branchLog.Add(child);
            _branchCount = Math.Max(_branchCount, child + 1);
            var inner = scope.In($"branch{i}") with { Branch = child, Branches = usedBranches.Add(child), States = usedStates };
            var join = Emit(new JoinNode<TState>(scope.Branch, children), inner.In("join"), next);
            entries[i] = Sequence(branches[i], inner, join);
        }

        return Emit(new ForkNode<TState>(children, entries), scope, next);
    }

    public ObligationSlot<TArgs> ObligationSlot<TArgs>(Operation<TArgs, CommitResult> release)
        where TArgs : unmanaged
    {
        var index = _holds.GetValueOrDefault(typeof(TArgs));
        _holds[typeof(TArgs)] = index + 1;
        var records = group.Slot(("hold", typeof(TArgs), index), static (world, name) => new Slot<Obligation<TArgs>>(world.RegisterComponent<Obligation<TArgs>>(name)));
        var slot = new ObligationSlot<TArgs>(records, release);
        _slots.Add(records);
        _obligations.Add(slot);
        return slot;
    }

    public InterestSlot<TWatch> InterestSlot<TWatch>()
        where TWatch : unmanaged
    {
        var index = _interests.GetValueOrDefault(typeof(TWatch));
        _interests[typeof(TWatch)] = index + 1;
        var slot = group.Slot(("interest", typeof(TWatch), index), static (world, name) => new InterestSlot<TWatch>(world.RegisterComponent<Interest<TWatch>>(name)));
        _slots.Add(slot);
        return slot;
    }

    private static IReadOnlyList<Step<TState>> Defined<TState>(ActivityDefinition<TState> definition)
        where TState : unmanaged =>
        definition.Steps ?? throw new ActivityException("activity.undefined", $"'{definition.Name}' is declared but not defined.");

    private StateSlot<TState> State<TState>(int index)
        where TState : unmanaged
    {
        var slot = group.Slot(("state", typeof(TState), index), static (world, name) => new StateSlot<TState>(world.RegisterComponent<TState>(name)));
        _slots.Add(slot);
        return slot;
    }
}
