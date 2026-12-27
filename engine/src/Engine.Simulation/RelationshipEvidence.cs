namespace Engine.Simulation;

/// <summary>Endpoint values a filter selects, copied when built. Matches endpoints of exactly their type.</summary>
public abstract class EndpointSet
{
    private protected EndpointSet()
    {
    }

    public static EndpointSet Of<T>(params T[] values)
        where T : unmanaged, IEquatable<T>
    {
        ArgumentNullException.ThrowIfNull(values);
        return new Typed<T>([.. values]);
    }

    internal bool Contains<T>(in T value)
        where T : unmanaged, IEquatable<T> => this is Typed<T> typed && typed.Values.Contains(value);

    private sealed class Typed<T>(HashSet<T> values) : EndpointSet
        where T : unmanaged, IEquatable<T>
    {
        public HashSet<T> Values { get; } = values;
    }
}

/// <summary>Directed pairs a filter selects, copied when built.</summary>
public abstract class PairSet
{
    private protected PairSet()
    {
    }

    public static PairSet Of<TSource, TTarget>(params (TSource Source, TTarget Target)[] pairs)
        where TSource : unmanaged, IEquatable<TSource>
        where TTarget : unmanaged, IEquatable<TTarget>
    {
        ArgumentNullException.ThrowIfNull(pairs);
        return new Typed<TSource, TTarget>([.. pairs]);
    }

    internal bool Contains<TSource, TTarget>(in TSource source, in TTarget target)
        where TSource : unmanaged, IEquatable<TSource>
        where TTarget : unmanaged, IEquatable<TTarget> =>
        this is Typed<TSource, TTarget> typed && typed.Pairs.Contains((source, target));

    private sealed class Typed<TSource, TTarget>(HashSet<(TSource, TTarget)> pairs) : PairSet
        where TSource : unmanaged, IEquatable<TSource>
        where TTarget : unmanaged, IEquatable<TTarget>
    {
        public HashSet<(TSource, TTarget)> Pairs { get; } = pairs;
    }
}

/// <summary>
/// Which continuous existence of which pair a record is about. Immutable and shared by the records of one
/// incarnation, so evidence stays detached from the slot and records of other stores do not grow.
/// </summary>
internal abstract class RelationshipIdentity(long incarnation)
{
    public long Incarnation { get; } = incarnation;

    public abstract Type SourceType { get; }

    public abstract Type TargetType { get; }

    public abstract object BoxedSource { get; }

    public abstract object BoxedTarget { get; }

    public abstract T Source<T>()
        where T : unmanaged;

    public abstract T Target<T>()
        where T : unmanaged;

    public abstract bool SelectedBy(MutationFilter filter);

    /// <summary>Writes the <c>source</c> and <c>target</c> properties of an export.</summary>
    public abstract void WriteEndpoints(System.Text.Json.Utf8JsonWriter writer);
}

internal sealed class RelationshipIdentity<TSource, TTarget>(TSource source, TTarget target, long incarnation)
    : RelationshipIdentity(incarnation)
    where TSource : unmanaged, IEquatable<TSource>
    where TTarget : unmanaged, IEquatable<TTarget>
{
    private readonly TSource _source = source;
    private readonly TTarget _target = target;

    public override Type SourceType => typeof(TSource);

    public override Type TargetType => typeof(TTarget);

    public override object BoxedSource => _source;

    public override object BoxedTarget => _target;

    public override T Source<T>() => As<TSource, T>(_source);

    public override T Target<T>() => As<TTarget, T>(_target);

    public override bool SelectedBy(MutationFilter filter) => filter.SelectsEndpoints(in _source, in _target);

    public override void WriteEndpoints(System.Text.Json.Utf8JsonWriter writer)
    {
        MutationExport.WriteEndpoint(writer, "source", in _source);
        MutationExport.WriteEndpoint(writer, "target", in _target);
    }

    private static T As<TEndpoint, T>(TEndpoint value)
        where TEndpoint : unmanaged
        where T : unmanaged =>
        typeof(TEndpoint) == typeof(T)
            ? System.Runtime.CompilerServices.Unsafe.As<TEndpoint, T>(ref value)
            : throw new SimulationException("evidence.type", $"The endpoint is a {typeof(TEndpoint).Name}, not a {typeof(T).Name}.");
}
