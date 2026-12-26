using Engine.Simulation;

namespace Engine.Gameplay;

/// <summary>Small helpers over the core's operations. They add no execution, admission or commit of their own.</summary>
public static class Composed
{
    /// <summary>
    /// An operation whose body is one atomic scope. It is safe alone, where it commits once, and composed by
    /// <c>Invoke</c>, where it joins the caller's scope: then its result is <c>Staged</c>, not committed, and
    /// its rejection dooms the whole outer scope. Pass a cached or static <paramref name="body"/>.
    /// </summary>
    public static Operation<TArgs, CommitResult> Atomic<TArgs>(string name, AccessSet access, AtomicBody<TArgs> body)
    {
        ArgumentNullException.ThrowIfNull(body);
        return Operation.Define<TArgs, CommitResult>(name, access, (context, args) => context.Atomic(args, body));
    }

    /// <summary>
    /// Not refused: committed, staged in an outer scope, or nothing to change. Only <c>IsCommitted</c> of the
    /// outermost result says that something was published.
    /// </summary>
    public static bool Succeeded(this CommitResult result) => result.Status != CommitStatus.Rejected;
}
