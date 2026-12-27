using Engine.Simulation;

namespace Engine.Gameplay.Activities;

// Authoring. A definition is an immutable tree of structured steps over one typed unmanaged state record,
// which holds the activity's parameters and locals. It executes nothing by itself: an execution group
// compiles it into a flat node table with statically assigned slots.
//
// Every function given here runs inside an authoritative step or replays after recovery: it must be a pure
// function of its arguments.

/// <summary>An activity by its stable authored name.</summary>
public abstract class ActivityDefinition
{
    private protected ActivityDefinition(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
    }

    public string Name { get; }

    public abstract Type StateType { get; }

    /// <summary>Compiles the body of a call of this definition with the parent's flattening.</summary>
    internal abstract int CompileCall<TParent>(Compiler compiler, CallStep<TParent> call, Scope<TParent> scope, int next)
        where TParent : unmanaged;
}

public static class Activity
{
    public static ActivityDefinition<TState> Define<TState>(string name, Action<ActivityBody<TState>> body)
        where TState : unmanaged => new ActivityDefinition<TState>(name).Define(body);

    /// <summary>Declares a name to be defined later, for definitions that refer to each other.</summary>
    public static ActivityDefinition<TState> Declare<TState>(string name)
        where TState : unmanaged => new(name);
}

public sealed class ActivityDefinition<TState> : ActivityDefinition
    where TState : unmanaged
{
    internal ActivityDefinition(string name)
        : base(name)
    {
    }

    public override Type StateType => typeof(TState);

    /// <summary>Null until defined.</summary>
    internal IReadOnlyList<Step<TState>>? Steps { get; private set; }

    /// <summary>Once; the steps cannot change afterwards.</summary>
    public ActivityDefinition<TState> Define(Action<ActivityBody<TState>> body)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (Steps is not null)
        {
            throw new ActivityException("activity.redefined", $"'{Name}' is already defined.");
        }

        Steps = ActivityBody<TState>.Build(body);
        return this;
    }

    internal override int CompileCall<TParent>(Compiler compiler, CallStep<TParent> call, Scope<TParent> scope, int next) =>
        compiler.Call(this, (CallStep<TParent, TState>)call, scope, next);
}

/// <summary>
/// A condition an activity waits for. <see cref="Check"/> is a read only query and is always evaluated on
/// wakeup; a notification is only a reason to look again.
/// </summary>
public abstract class ActivityCondition<TState>
    where TState : unmanaged
{
    private protected ActivityCondition(SimulationDuration? fallback) => Fallback = fallback;

    /// <summary>Scheduled reevaluation of this waiter; null when only notification wakes it.</summary>
    public SimulationDuration? Fallback { get; }

    internal abstract Node<TState> Compile(Compiler compiler);
}

public static class ActivityCondition
{
    /// <summary>A condition that is only reevaluated at an interval.</summary>
    public static ActivityCondition<TState> Polled<TState, TArgs>(
        Operation<TArgs, bool> check,
        Func<EntityId, TState, TArgs> args,
        SimulationDuration interval)
        where TState : unmanaged
    {
        ArgumentNullException.ThrowIfNull(check);
        ArgumentNullException.ThrowIfNull(args);
        return new PolledCondition<TState, TArgs>(check, args, interval);
    }

    /// <summary>
    /// A condition a domain announces. <paramref name="register"/> and <paramref name="unregister"/> are
    /// domain commands over its own association; unregister must accept an association that is already gone.
    /// Check and registration happen in one commit, so no transition can fall between them.
    /// </summary>
    public static ActivityCondition<TState> Notified<TState, TArgs, TWatch>(
        Operation<TArgs, bool> check,
        Func<EntityId, TState, TArgs> args,
        Operation<Watch<TWatch>, CommitResult> register,
        Operation<Watch<TWatch>, CommitResult> unregister,
        Func<EntityId, TState, TWatch> watch,
        SimulationDuration? fallback = null)
        where TState : unmanaged
        where TWatch : unmanaged
    {
        ArgumentNullException.ThrowIfNull(check);
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(register);
        ArgumentNullException.ThrowIfNull(unregister);
        ArgumentNullException.ThrowIfNull(watch);
        return new NotifiedCondition<TState, TArgs, TWatch>(check, args, register, unregister, watch, fallback);
    }
}

/// <summary>Collects a sequence of steps.</summary>
public sealed class ActivityBody<TState>
    where TState : unmanaged
{
    private readonly List<Step<TState>> _steps = [];
    private bool _closed;

    private ActivityBody()
    {
    }

    internal static IReadOnlyList<Step<TState>> Build(Action<ActivityBody<TState>> body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var builder = new ActivityBody<TState>();
        body(builder);
        builder._closed = true;
        return builder._steps.AsReadOnly();
    }

    /// <summary>A gameplay command; its effects and the advance past it are one commit. A refusal fails the activity.</summary>
    public ActivityBody<TState> Command<TArgs>(Operation<TArgs, CommitResult> command, Func<EntityId, TState, TArgs> args)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(args);
        return Add(new CommandStep<TState, TArgs>(command, args));
    }

    /// <summary>A read only operation whose result is bound into the state.</summary>
    public ActivityBody<TState> Query<TArgs, TResult>(
        Operation<TArgs, TResult> query,
        Func<EntityId, TState, TArgs> args,
        Func<TState, TResult, TState> bind)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(bind);
        return Add(new QueryStep<TState, TArgs, TResult>(query, args, bind));
    }

    /// <summary>Fails the activity with <paramref name="reason"/> unless the state satisfies it.</summary>
    public ActivityBody<TState> Require(Func<TState, bool> predicate, string reason)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return Add(new RequireStep<TState>(predicate, reason));
    }

    public ActivityBody<TState> If(Func<TState, bool> predicate, Action<ActivityBody<TState>> then, Action<ActivityBody<TState>>? otherwise = null)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        return Add(new IfStep<TState>(predicate, Build(then), otherwise is null ? null : Build(otherwise)));
    }

    /// <summary>Repeats while the state satisfies the predicate. The body is expected to change that.</summary>
    public ActivityBody<TState> While(Func<TState, bool> predicate, Action<ActivityBody<TState>> body)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        return Add(new WhileStep<TState>(predicate, Build(body)));
    }

    /// <summary>
    /// The character spends this long. Suspension keeps what remains. <paramref name="cue"/> names the
    /// semantic impact point at the end, for presentation; nothing plays it here.
    /// </summary>
    public ActivityBody<TState> Wait(Func<EntityId, TState, SimulationDuration> duration, string? cue = null)
    {
        ArgumentNullException.ThrowIfNull(duration);
        return Add(new DelayStep<TState>(duration, cue));
    }

    /// <summary>Waits for a world instant, which passes also while suspended.</summary>
    public ActivityBody<TState> WaitUntil(Func<EntityId, TState, SimulationInstant> instant, string? cue = null)
    {
        ArgumentNullException.ThrowIfNull(instant);
        return Add(new DeadlineStep<TState>(instant, cue));
    }

    public ActivityBody<TState> WaitFor(ActivityCondition<TState> condition, string? cue = null)
    {
        ArgumentNullException.ThrowIfNull(condition);
        return Add(new ConditionStep<TState>(condition, cue));
    }

    /// <summary>A reusable subactivity with its own state, flattened into this graph at this call site.</summary>
    public ActivityBody<TState> Call<TSub>(
        ActivityDefinition<TSub> activity,
        Func<EntityId, TState, TSub> parameters,
        Func<TState, TSub, TState>? result = null)
        where TSub : unmanaged
    {
        ArgumentNullException.ThrowIfNull(activity);
        ArgumentNullException.ThrowIfNull(parameters);
        return Add(new CallStep<TState, TSub>(activity, parameters, result));
    }

    /// <summary>
    /// Runs the branches independently and continues when all of them succeeded. A failure in one ends the
    /// whole activity. Branches share this state; each step reads and writes it in its own commit.
    /// </summary>
    public ActivityBody<TState> Fork(params Action<ActivityBody<TState>>[] branches)
    {
        ArgumentNullException.ThrowIfNull(branches);
        return Add(new ForkStep<TState>([.. branches.Select(Build)]));
    }

    /// <summary>
    /// Acquires something, runs the body and releases it. The obligation is recorded in the same commit as the
    /// acquisition, with <paramref name="releaseArgs"/> captured then. It is released when the body ends, and
    /// when the activity fails or is cancelled. A release must accept what is already released.
    /// </summary>
    public ActivityBody<TState> Holding<TAcquire, TRelease>(
        Operation<TAcquire, CommitResult> acquire,
        Func<EntityId, TState, TAcquire> acquireArgs,
        Operation<TRelease, CommitResult> release,
        Func<EntityId, TState, TRelease> releaseArgs,
        Action<ActivityBody<TState>> body)
        where TRelease : unmanaged
    {
        ArgumentNullException.ThrowIfNull(acquire);
        ArgumentNullException.ThrowIfNull(acquireArgs);
        ArgumentNullException.ThrowIfNull(release);
        ArgumentNullException.ThrowIfNull(releaseArgs);
        return Add(new HoldingStep<TState, TAcquire, TRelease>(acquire, acquireArgs, release, releaseArgs, Build(body)));
    }

    private ActivityBody<TState> Add(Step<TState> step)
    {
        if (_closed)
        {
            throw new ActivityException("activity.closed", "The body was already built.");
        }

        _steps.Add(step);
        return this;
    }
}
