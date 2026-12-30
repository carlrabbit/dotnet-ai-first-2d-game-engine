using Engine.Simulation;

namespace Engine.Gameplay.Activities;

// The immutable node table. A node runs inside one atomic scope, moves the branch in the same scope and
// returns a refusal to roll the whole step back. Nodes hold only shared immutable data and cached
// delegates, so running one allocates nothing.

/// <summary>Which continuation a step works on.</summary>
internal readonly record struct Cursor(ActivityGroup Group, CompiledActivity Activity, EntityId Actor, int Branch)
{
    public ComponentStore<ActivityBranch> Branches => Group.Branches[Branch];

    public ActivityBranch Read(SimContext context) => context.Read(Branches).Get(Actor);

    public void Write(SimContext context, in ActivityBranch branch) => context.Write(Branches).Set(Actor, branch);

    /// <summary>Moves past the current node, ready to run.</summary>
    public void MoveTo(SimContext context, int node) => Write(context, Read(context) with { Node = node, Phase = BranchPhase.Ready });

    /// <summary>Makes the request the only one that may advance the branch.</summary>
    public RequestHandle Schedule(SimContext context, SimulationInstant due, int branch) =>
        context.Write(Group.Queue).Schedule(due, new ActivityWake(Actor, branch, 0), order: branch);

    public void Cancel(SimContext context, RequestHandle wake)
    {
        // False for the request being handled and for finished ones.
        if (!wake.IsNone)
        {
            context.Write(Group.Queue).Cancel(wake);
        }
    }
}

internal abstract class Node
{
    public int Index { get; set; }

    public int Next { get; set; }

    /// <summary>Stable within one definition: the structural path of the step that produced it.</summary>
    public string Path { get; set; } = string.Empty;

    public string? Cue { get; set; }

    public abstract string Kind { get; }

    public abstract Decision Run(SimContext context, in Cursor cursor);

    /// <summary>Operations this node invokes, for access composition and discovery.</summary>
    public virtual IEnumerable<OperationReference> Operations => [];
}

internal abstract class Node<TState> : Node
    where TState : unmanaged
{
    public StateSlot<TState> State { get; set; } = null!;

    protected TState Get(SimContext context, EntityId actor) => context.Read(State.Store).Get(actor);

    protected void Set(SimContext context, EntityId actor, in TState state) => context.Write(State.Store).Set(actor, state);
}

internal sealed class CommandNode<TState, TArgs>(Operation<TArgs, CommitResult> command, Func<EntityId, TState, TArgs> args) : Node<TState>
    where TState : unmanaged
{
    public override string Kind => "command";

    public override IEnumerable<OperationReference> Operations => [OperationReference.Of("command", command)];

    public override Decision Run(SimContext context, in Cursor cursor)
    {
        var result = command.Invoke(context, args(cursor.Actor, Get(context, cursor.Actor)));
        if (!result.Succeeded())
        {
            return Decision.Reject(result.Reason!);
        }

        cursor.MoveTo(context, Next);
        return Decision.Commit;
    }
}

internal sealed class QueryNode<TState, TArgs, TResult>(
    Operation<TArgs, TResult> query,
    Func<EntityId, TState, TArgs> args,
    Func<TState, TResult, TState> bind) : Node<TState>
    where TState : unmanaged
{
    public override string Kind => "query";

    public override IEnumerable<OperationReference> Operations => [OperationReference.Of("query", query)];

    public override Decision Run(SimContext context, in Cursor cursor)
    {
        var state = Get(context, cursor.Actor);
        var result = query.Invoke(context, args(cursor.Actor, state));
        Set(context, cursor.Actor, bind(state, result));
        cursor.MoveTo(context, Next);
        return Decision.Commit;
    }
}

internal sealed class RequireNode<TState>(Func<TState, bool> predicate, string reason) : Node<TState>, IRequireNode
    where TState : unmanaged
{
    public override string Kind => "require";

    public string Reason => reason;

    public override Decision Run(SimContext context, in Cursor cursor)
    {
        if (!predicate(Get(context, cursor.Actor)))
        {
            return Decision.Reject(reason);
        }

        cursor.MoveTo(context, Next);
        return Decision.Commit;
    }
}

internal sealed class TestNode<TState>(string kind, Func<TState, bool> predicate) : Node<TState>, ITestNode
    where TState : unmanaged
{
    public int OnFalse { get; set; }

    public override string Kind => kind;

    public override Decision Run(SimContext context, in Cursor cursor)
    {
        cursor.MoveTo(context, predicate(Get(context, cursor.Actor)) ? Next : OnFalse);
        return Decision.Commit;
    }
}

internal sealed class DelayNode<TState>(Func<EntityId, TState, SimulationDuration> duration) : Node<TState>
    where TState : unmanaged
{
    public override string Kind => "wait";

    public override Decision Run(SimContext context, in Cursor cursor)
    {
        var length = duration(cursor.Actor, Get(context, cursor.Actor));
        if (length < SimulationDuration.Zero)
        {
            return Decision.Reject(ActivityRejection.NegativeDuration);
        }

        var due = context.Now + length;
        cursor.Write(context, cursor.Read(context) with
        {
            Phase = BranchPhase.Delay,
            Due = due,
            Remaining = default,
            Wake = cursor.Schedule(context, due, cursor.Branch),
        });
        return Decision.Commit;
    }
}

internal sealed class DeadlineNode<TState>(Func<EntityId, TState, SimulationInstant> instant) : Node<TState>
    where TState : unmanaged
{
    public override string Kind => "wait-until";

    public override Decision Run(SimContext context, in Cursor cursor)
    {
        var due = instant(cursor.Actor, Get(context, cursor.Actor));
        if (due <= context.Now)
        {
            cursor.MoveTo(context, Next);
            return Decision.Commit;
        }

        cursor.Write(context, cursor.Read(context) with
        {
            Phase = BranchPhase.Deadline,
            Due = due,
            Wake = cursor.Schedule(context, due, cursor.Branch),
        });
        return Decision.Commit;
    }
}

internal interface ITestNode
{
    int OnFalse { get; }
}

internal interface IForkNode
{
    IReadOnlyList<int> Entries { get; }
}

internal interface IRequireNode
{
    string Reason { get; }
}

internal interface IWaitNode
{
    SimulationDuration? Fallback { get; }
}

internal interface IConditionNode : IWaitNode
{
    /// <summary>Withdraws this waiter's registration, if it has one.</summary>
    Decision Withdraw(SimContext context, in Cursor cursor);
}

/// <summary>A condition wait: runs on entry and again on every wakeup.</summary>
internal abstract class ConditionNode<TState>(SimulationDuration? fallback) : Node<TState>, IConditionNode
    where TState : unmanaged
{
    public SimulationDuration? Fallback { get; } = fallback;

    public override string Kind => "wait-for";

    public abstract Decision Withdraw(SimContext context, in Cursor cursor);

    protected abstract bool Holds(SimContext context, EntityId actor, in TState state);

    /// <summary>Registers interest unless already registered, and returns the wait's ticket.</summary>
    protected virtual Decision Register(SimContext context, in Cursor cursor, in TState state, ref long ticket) => Decision.Commit;

    public override Decision Run(SimContext context, in Cursor cursor)
    {
        var state = Get(context, cursor.Actor);
        var branch = cursor.Read(context);
        cursor.Cancel(context, branch.Wake);
        if (Holds(context, cursor.Actor, state))
        {
            var withdrawn = Withdraw(context, cursor);
            cursor.Write(context, branch with { Node = Next, Phase = BranchPhase.Ready, Wake = default, Ticket = 0 });
            return withdrawn;
        }

        var ticket = branch.Phase == BranchPhase.Condition ? branch.Ticket : 0;
        var registered = Register(context, cursor, state, ref ticket);
        if (registered.RejectionReason is not null)
        {
            return registered;
        }

        var due = Fallback is { } interval ? context.Now + interval : default;
        cursor.Write(context, branch with
        {
            Phase = BranchPhase.Condition,
            Due = due,
            Ticket = ticket,
            Wake = Fallback is null ? default : cursor.Schedule(context, due, cursor.Branch),
        });
        return Decision.Commit;
    }
}

internal sealed class PolledNode<TState, TArgs>(Operation<TArgs, bool> check, Func<EntityId, TState, TArgs> args, SimulationDuration interval)
    : ConditionNode<TState>(interval)
    where TState : unmanaged
{
    public override IEnumerable<OperationReference> Operations => [OperationReference.Of("check", check)];

    public override Decision Withdraw(SimContext context, in Cursor cursor) => Decision.Commit;

    protected override bool Holds(SimContext context, EntityId actor, in TState state) => check.Invoke(context, args(actor, state));
}

internal sealed class NotifiedNode<TState, TArgs, TWatch>(
    Operation<TArgs, bool> check,
    Func<EntityId, TState, TArgs> args,
    Operation<Watch<TWatch>, CommitResult> register,
    Operation<Watch<TWatch>, CommitResult> unregister,
    Func<EntityId, TState, TWatch> watch,
    SimulationDuration? fallback,
    InterestSlot<TWatch> slot) : ConditionNode<TState>(fallback)
    where TState : unmanaged
    where TWatch : unmanaged
{
    public override IEnumerable<OperationReference> Operations =>
    [
        OperationReference.Of("check", check),
        OperationReference.Of("register", register),
        OperationReference.Of("unregister", unregister),
    ];

    public override Decision Withdraw(SimContext context, in Cursor cursor)
    {
        var interest = context.Read(slot.Store).Get(cursor.Actor);
        if (!interest.Active)
        {
            return Decision.Commit;
        }

        var result = unregister.Invoke(context, new Watch<TWatch>(interest.Args, interest.Waiter));
        if (!result.Succeeded())
        {
            return Decision.Reject(result.Reason!);
        }

        context.Write(slot.Store).Set(cursor.Actor, default);
        return Decision.Commit;
    }

    protected override bool Holds(SimContext context, EntityId actor, in TState state) => check.Invoke(context, args(actor, state));

    protected override Decision Register(SimContext context, in Cursor cursor, in TState state, ref long ticket)
    {
        if (context.Read(slot.Store).Get(cursor.Actor).Active)
        {
            return Decision.Commit;
        }

        var roots = context.Write(cursor.Group.Roots);
        var root = roots.Get(cursor.Actor);
        ticket = root.Tickets + 1;
        roots.Set(cursor.Actor, root with { Tickets = ticket });
        var interest = new Interest<TWatch>(true, watch(cursor.Actor, state), new ActivityWaiter(cursor.Actor, cursor.Branch, ticket));
        var result = register.Invoke(context, new Watch<TWatch>(interest.Args, interest.Waiter));
        if (!result.Succeeded())
        {
            return Decision.Reject(result.Reason!);
        }

        context.Write(slot.Store).Set(cursor.Actor, interest);
        return Decision.Commit;
    }
}

internal sealed class PolledCondition<TState, TArgs>(Operation<TArgs, bool> check, Func<EntityId, TState, TArgs> args, SimulationDuration interval)
    : ActivityCondition<TState>(interval)
    where TState : unmanaged
{
    internal override Node<TState> Compile(Compiler compiler)
    {
        Compiler.ReadOnly(check);
        return new PolledNode<TState, TArgs>(check, args, interval);
    }
}

internal sealed class NotifiedCondition<TState, TArgs, TWatch>(
    Operation<TArgs, bool> check,
    Func<EntityId, TState, TArgs> args,
    Operation<Watch<TWatch>, CommitResult> register,
    Operation<Watch<TWatch>, CommitResult> unregister,
    Func<EntityId, TState, TWatch> watch,
    SimulationDuration? fallback) : ActivityCondition<TState>(fallback)
    where TState : unmanaged
    where TWatch : unmanaged
{
    internal override Node<TState> Compile(Compiler compiler)
    {
        Compiler.ReadOnly(check);
        return new NotifiedNode<TState, TArgs, TWatch>(check, args, register, unregister, watch, Fallback, compiler.InterestSlot<TWatch>());
    }
}

internal sealed class EnterNode<TState, TSub>(Func<EntityId, TState, TSub> parameters, StateSlot<TSub> sub) : Node<TState>
    where TState : unmanaged
    where TSub : unmanaged
{
    public override string Kind => "call";

    public override Decision Run(SimContext context, in Cursor cursor)
    {
        // Overwrites whatever an earlier call left in the reused slot.
        context.Write(sub.Store).Set(cursor.Actor, parameters(cursor.Actor, Get(context, cursor.Actor)));
        cursor.MoveTo(context, Next);
        return Decision.Commit;
    }
}

internal sealed class ReturnNode<TState, TSub>(Func<TState, TSub, TState>? result, StateSlot<TSub> sub) : Node<TState>
    where TState : unmanaged
    where TSub : unmanaged
{
    public override string Kind => "return";

    public override Decision Run(SimContext context, in Cursor cursor)
    {
        if (result is not null)
        {
            Set(context, cursor.Actor, result(Get(context, cursor.Actor), context.Read(sub.Store).Get(cursor.Actor)));
        }

        cursor.MoveTo(context, Next);
        return Decision.Commit;
    }
}

internal sealed class AcquireNode<TState, TAcquire, TRelease>(
    Operation<TAcquire, CommitResult> acquire,
    Func<EntityId, TState, TAcquire> acquireArgs,
    Func<EntityId, TState, TRelease> releaseArgs,
    ObligationSlot<TRelease> slot) : Node<TState>
    where TState : unmanaged
    where TRelease : unmanaged
{
    public override string Kind => "acquire";

    public override IEnumerable<OperationReference> Operations =>
        [OperationReference.Of("acquire", acquire), slot.ReleaseReference];

    public override Decision Run(SimContext context, in Cursor cursor)
    {
        var state = Get(context, cursor.Actor);
        var result = acquire.Invoke(context, acquireArgs(cursor.Actor, state));
        if (!result.Succeeded())
        {
            return Decision.Reject(result.Reason!);
        }

        var roots = context.Write(cursor.Group.Roots);
        var root = roots.Get(cursor.Actor);
        var order = root.Acquisitions + 1;
        roots.Set(cursor.Actor, root with { Acquisitions = order });
        context.Write(slot.Store).Set(cursor.Actor, new Obligation<TRelease>(order, Index, releaseArgs(cursor.Actor, state)));
        cursor.MoveTo(context, Next);
        return Decision.Commit;
    }
}

/// <summary>The normal end of a holding scope. A refusal blocks the branch instead of failing the activity.</summary>
internal sealed class ReleaseNode<TState, TRelease>(ObligationSlot<TRelease> slot) : Node<TState>, IReleaseNode
    where TState : unmanaged
    where TRelease : unmanaged
{
    public override string Kind => "release";

    public override IEnumerable<OperationReference> Operations => [slot.ReleaseReference];

    public override Decision Run(SimContext context, in Cursor cursor)
    {
        var released = slot.Settle(context, cursor.Actor);
        if (released.RejectionReason is null)
        {
            cursor.MoveTo(context, Next);
        }

        return released;
    }
}

internal interface IReleaseNode;

/// <summary>A forked branch reached its end. The last one resumes the parent.</summary>
internal sealed class JoinNode<TState>(int parent, int[] siblings) : Node<TState>
    where TState : unmanaged
{
    public override string Kind => "join";

    public override Decision Run(SimContext context, in Cursor cursor)
    {
        cursor.Write(context, cursor.Read(context) with { Phase = BranchPhase.Done, Wake = default });
        foreach (var sibling in siblings)
        {
            if (context.Read(cursor.Group.Branches[sibling]).Get(cursor.Actor).Phase != BranchPhase.Done)
            {
                return Decision.Commit;
            }
        }

        var branches = context.Write(cursor.Group.Branches[parent]);
        var joined = branches.Get(cursor.Actor);
        branches.Set(cursor.Actor, joined with
        {
            Node = Next,
            Phase = BranchPhase.Ready,
            Wake = cursor.Schedule(context, context.Now, parent),
        });
        return Decision.Commit;
    }
}

internal sealed class ForkNode<TState>(int[] children, int[] entries) : Node<TState>, IForkNode
    where TState : unmanaged
{
    public IReadOnlyList<int> Entries => entries;

    public override string Kind => "fork";

    public override Decision Run(SimContext context, in Cursor cursor)
    {
        cursor.Write(context, cursor.Read(context) with { Phase = BranchPhase.Joining, Wake = default });
        for (var i = 0; i < children.Length; i++)
        {
            context.Write(cursor.Group.Branches[children[i]]).Set(cursor.Actor, new ActivityBranch(
                entries[i],
                BranchPhase.Ready,
                cursor.Schedule(context, context.Now, children[i]),
                default,
                default,
                0));
        }

        return Decision.Commit;
    }
}

internal sealed class CompleteNode<TState> : Node<TState>
    where TState : unmanaged
{
    public override string Kind => "complete";

    public override Decision Run(SimContext context, in Cursor cursor)
    {
        cursor.Write(context, cursor.Read(context) with { Phase = BranchPhase.Done, Wake = default });
        var roots = context.Write(cursor.Group.Roots);
        roots.Set(cursor.Actor, roots.Get(cursor.Actor) with { Status = ActivityStatus.Completed, Outcome = ActivityStatus.Completed });
        cursor.Group.Publish(context, cursor.Actor, ActivityNoticeKind.Terminated);
        return Decision.Commit;
    }
}
