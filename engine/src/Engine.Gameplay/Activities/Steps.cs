using Engine.Simulation;

namespace Engine.Gameplay.Activities;

// The authored tree. Each step knows how to flatten itself in front of the node index that follows it.

internal abstract class Step<TState>
    where TState : unmanaged
{
    public abstract string Label { get; }

    public abstract int Compile(Compiler compiler, Scope<TState> scope, int next);
}

internal sealed class CommandStep<TState, TArgs>(Operation<TArgs, CommitResult> command, Func<EntityId, TState, TArgs> args) : Step<TState>
    where TState : unmanaged
{
    public override string Label => command.Name;

    public override int Compile(Compiler compiler, Scope<TState> scope, int next) =>
        compiler.Emit(new CommandNode<TState, TArgs>(command, args), scope, next);
}

internal sealed class QueryStep<TState, TArgs, TResult>(
    Operation<TArgs, TResult> query,
    Func<EntityId, TState, TArgs> args,
    Func<TState, TResult, TState> bind) : Step<TState>
    where TState : unmanaged
{
    public override string Label => query.Name;

    public override int Compile(Compiler compiler, Scope<TState> scope, int next)
    {
        Compiler.ReadOnly(query);
        return compiler.Emit(new QueryNode<TState, TArgs, TResult>(query, args, bind), scope, next);
    }
}

internal sealed class RequireStep<TState>(Func<TState, bool> predicate, string reason) : Step<TState>
    where TState : unmanaged
{
    public override string Label => "require";

    public override int Compile(Compiler compiler, Scope<TState> scope, int next) =>
        compiler.Emit(new RequireNode<TState>(predicate, reason), scope, next);
}

internal sealed class IfStep<TState>(Func<TState, bool> predicate, IReadOnlyList<Step<TState>> then, IReadOnlyList<Step<TState>>? otherwise)
    : Step<TState>
    where TState : unmanaged
{
    public override string Label => "if";

    public override int Compile(Compiler compiler, Scope<TState> scope, int next)
    {
        var no = otherwise is null ? next : compiler.Sequence(otherwise, scope.In("else"), next);
        var yes = compiler.Sequence(then, scope.In("then"), next);
        var test = new TestNode<TState>("if", predicate) { OnFalse = no };
        return compiler.Emit(test, scope, yes);
    }
}

internal sealed class WhileStep<TState>(Func<TState, bool> predicate, IReadOnlyList<Step<TState>> body) : Step<TState>
    where TState : unmanaged
{
    public override string Label => "while";

    public override int Compile(Compiler compiler, Scope<TState> scope, int next)
    {
        var test = new TestNode<TState>("while", predicate) { OnFalse = next };
        var head = compiler.Emit(test, scope, next);
        test.Next = compiler.Sequence(body, scope.In("body"), head);
        return head;
    }
}

internal sealed class DelayStep<TState>(Func<EntityId, TState, SimulationDuration> duration, string? cue) : Step<TState>
    where TState : unmanaged
{
    public override string Label => "wait";

    public override int Compile(Compiler compiler, Scope<TState> scope, int next) =>
        compiler.Emit(new DelayNode<TState>(duration) { Cue = cue }, scope, next);
}

internal sealed class DeadlineStep<TState>(Func<EntityId, TState, SimulationInstant> instant, string? cue) : Step<TState>
    where TState : unmanaged
{
    public override string Label => "wait-until";

    public override int Compile(Compiler compiler, Scope<TState> scope, int next) =>
        compiler.Emit(new DeadlineNode<TState>(instant) { Cue = cue }, scope, next);
}

internal sealed class ConditionStep<TState>(ActivityCondition<TState> condition, string? cue) : Step<TState>
    where TState : unmanaged
{
    public override string Label => "wait-for";

    public override int Compile(Compiler compiler, Scope<TState> scope, int next)
    {
        if (condition.Fallback is { } interval && interval <= SimulationDuration.Zero)
        {
            throw new ActivityException("activity.interval", $"A reevaluation interval is positive ({scope.Path}).");
        }

        var node = condition.Compile(compiler);
        node.Cue = cue;
        return compiler.Emit(node, scope, next);
    }
}

internal abstract class CallStep<TState> : Step<TState>
    where TState : unmanaged;

internal sealed class CallStep<TState, TSub>(
    ActivityDefinition<TSub> activity,
    Func<EntityId, TState, TSub> parameters,
    Func<TState, TSub, TState>? result) : CallStep<TState>
    where TState : unmanaged
    where TSub : unmanaged
{
    public override string Label => "call";

    public ActivityDefinition<TSub> Activity => activity;

    public Func<EntityId, TState, TSub> Parameters => parameters;

    public Func<TState, TSub, TState>? Result => result;

    public override int Compile(Compiler compiler, Scope<TState> scope, int next) =>
        Activity.CompileCall(compiler, this, scope, next);
}

internal sealed class ForkStep<TState>(IReadOnlyList<Step<TState>>[] branches) : Step<TState>
    where TState : unmanaged
{
    public override string Label => "fork";

    public override int Compile(Compiler compiler, Scope<TState> scope, int next) => compiler.Fork(branches, scope, next);
}

internal sealed class HoldingStep<TState, TAcquire, TRelease>(
    Operation<TAcquire, CommitResult> acquire,
    Func<EntityId, TState, TAcquire> acquireArgs,
    Operation<TRelease, CommitResult> release,
    Func<EntityId, TState, TRelease> releaseArgs,
    IReadOnlyList<Step<TState>> body) : Step<TState>
    where TState : unmanaged
    where TRelease : unmanaged
{
    public override string Label => "holding";

    public override int Compile(Compiler compiler, Scope<TState> scope, int next)
    {
        var slot = compiler.ObligationSlot(release);
        var exit = compiler.Emit(new ReleaseNode<TState, TRelease>(slot), scope.In("release"), next);
        var entry = compiler.Sequence(body, scope.In("body"), exit);
        return compiler.Emit(new AcquireNode<TState, TAcquire, TRelease>(acquire, acquireArgs, releaseArgs, slot), scope, entry);
    }
}
