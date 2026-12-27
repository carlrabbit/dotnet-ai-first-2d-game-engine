namespace Engine.Simulation.Tests;

internal readonly record struct ItemId(long Value);

internal readonly record struct Bond(int Strength, int Since);

internal readonly record struct Marked;

/// <summary>
/// Entities related to each other (live to live), to owners they may outlive (live to historical) and to
/// sparse domain items.
/// </summary>
internal sealed class SocialWorld
{
    public SocialWorld(int people = 4)
    {
        Knows = World.RegisterRelationship<EntityId, EntityId, Bond>("knows", EndpointPolicy.Live, EndpointPolicy.Live);
        Remembers = World.RegisterRelationship<EntityId, EntityId, Bond>("remembers", EndpointPolicy.Live, EndpointPolicy.Historical);
        Likes = World.RegisterRelationship<EntityId, ItemId, int>("likes", EndpointPolicy.Live, EndpointPolicy.Domain);
        Health = World.RegisterComponent<int>("health");
        People = World.Setup(setup =>
        {
            var created = new EntityId[people];
            for (var i = 0; i < people; i++)
            {
                created[i] = setup.CreateEntity();
                setup.Write(Health).Add(created[i], 100);
            }

            return created;
        });
    }

    public SimulationWorld World { get; } = new();

    public RelationshipStore<EntityId, EntityId, Bond> Knows { get; }

    public RelationshipStore<EntityId, EntityId, Bond> Remembers { get; }

    public RelationshipStore<EntityId, ItemId, int> Likes { get; }

    public ComponentStore<int> Health { get; }

    public EntityId[] People { get; }

    /// <summary>Runs one exclusive execution; changes outside an atomic scope commit one by one.</summary>
    public TResult Do<TResult>(Func<SimContext, TResult> body) =>
        World.Execute(Operation.Define<Unit, TResult>("do", AccessSet.Exclusive, (context, _) => body(context)), default);

    public void Do(Action<SimContext> body) => Do(context =>
    {
        body(context);
        return 0;
    });

    public CommitResult Atomically(Action<SimContext> body) => Do(context => context.Atomic(body, static (c, b) =>
    {
        b(c);
        return Decision.Commit;
    }));

    /// <summary>Everything observable about a store: pairs, values and both adjacency directions.</summary>
    public string Dump(RelationshipStore<EntityId, EntityId, Bond> store) => Do(context =>
    {
        var reader = context.Read(store);
        var all = new List<string>();
        foreach (var pair in reader)
        {
            all.Add($"{pair.Source}>{pair.Target}={pair.Value.Strength}/{pair.Value.Since}");
        }

        foreach (var person in People)
        {
            foreach (var pair in reader.From(person))
            {
                all.Add($"out {person}: {pair.Target}");
            }

            foreach (var pair in reader.To(person))
            {
                all.Add($"in {person}: {pair.Source}");
            }
        }

        all.Sort(StringComparer.Ordinal);
        var storage = reader.Storage;
        return $"{storage.Count} {storage.Sources} {storage.Targets}; " + string.Join(", ", all);
    });
}
