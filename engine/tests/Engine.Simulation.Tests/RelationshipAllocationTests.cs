namespace Engine.Simulation.Tests;

/// <summary>Warmed lookup, adjacency, updates and balanced structural churn allocate nothing.</summary>
public sealed class RelationshipAllocationTests
{
    private const int Calls = 1_000;

    [Test]
    public async Task UnobservedLookupTraversalUpdateAndChurnAllocateNothing()
    {
        var state = new State();

        var allocated = Allocated(state);

        await Assert.That(allocated).IsEqualTo(0L);
        var storage = state.Storage();
        await Assert.That((storage.Count, storage.Sources)).IsEqualTo((State.Pairs, State.Hubs));
    }

    [Test]
    public async Task ObservedAndFilteredValueUpdatesAllocateNothing()
    {
        var state = new State();
        using var selected = state.World.Subscribe(new MutationFilter { Sources = EndpointSet.Of(1), Targets = EndpointSet.Of(1, 9) });
        using var rejecting = state.World.Subscribe(new MutationFilter { Pairs = PairSet.Of((-1, -1)) });

        var allocated = Allocated(state, churn: false, clear: selected);

        await Assert.That(allocated).IsEqualTo(0L);
    }

    private static long Allocated(State state, bool churn = true, MutationSubscription? clear = null)
    {
        var result = 0L;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var step = 0;
                void Round()
                {
                    for (var i = 0; i < Calls; i++)
                    {
                        state.World.Execute(state.Work, (step++, churn));
                        clear?.Clear();
                    }
                }

                Round();
                Round();
                var before = GC.GetAllocatedBytesForCurrentThread();
                Round();
                result = GC.GetAllocatedBytesForCurrentThread() - before;
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        thread.Start();
        thread.Join();
        return failure is null ? result : throw new InvalidOperationException("The measured work failed.", failure);
    }

    private sealed class State
    {
        public const int Pairs = 256;
        public const int Hubs = 8;

        private readonly RelationshipStore<int, int, int> _links;
        private readonly RelationshipStore<EntityId, EntityId, Marked> _bonds;
        private readonly EntityId _anchor;

        public State()
        {
            _links = World.RegisterRelationship<int, int, int>("links", EndpointPolicy.Domain, EndpointPolicy.Domain);
            _bonds = World.RegisterRelationship<EntityId, EntityId, Marked>("bonds", EndpointPolicy.Live, EndpointPolicy.Live);
            _anchor = World.Setup(setup =>
            {
                for (var i = 0; i < Pairs; i++)
                {
                    setup.Write(_links).Add(i % Hubs, i, i);
                }

                return setup.CreateEntity();
            });

            AtomicBody<int> replace = (context, step) =>
            {
                // The oldest pair goes, a never seen one arrives at the same hub.
                var links = context.Write(_links);
                links.Remove(step % Hubs, step);
                links.Add(step % Hubs, step + Pairs, step);
                return Decision.Commit;
            };
            AtomicBody<int> refuse = (context, step) =>
            {
                replace(context, step);
                return Decision.Reject("no");
            };
            AtomicBody<EntityId> guest = (context, anchor) =>
            {
                var other = context.CreateEntity();
                context.Write(_bonds).Add(anchor, other, default);
                context.Write(_bonds).Add(other, other, default);
                context.Write(_bonds).Add(other, anchor, default);
                return Decision.Commit;
            };
            AtomicBody<EntityId> leave = (context, anchor) =>
            {
                var bonds = context.Write(_bonds);
                var other = default(EntityId);
                foreach (var pair in bonds.From(anchor))
                {
                    other = pair.Target;
                }

                context.DestroyEntity(other);
                return Decision.Commit;
            };

            var churned = 0;
            Work = Operation.Define<(int Step, bool Churn), int>("work", AccessSet.Exclusive, (context, args) =>
            {
                var links = context.Write(_links);
                var hub = args.Step % Hubs;
                var sum = 0;
                foreach (var pair in links.From(hub))
                {
                    sum += pair.Value;
                }

                // Pair number n lives at hub n % Hubs; the oldest present one is number `churned`.
                var present = churned + (args.Step % Pairs);
                foreach (var pair in links.To(present))
                {
                    sum += pair.Value;
                }

                sum += links.Get(present % Hubs, present);

                // Without churn, pair 9 at hub 1 stays, so its value changes on every step.
                if (!args.Churn)
                {
                    links.Set(1, 9, args.Step);
                }
                else
                {
                    links.Set(present % Hubs, present, args.Step);
                }

                if (args.Churn)
                {
                    context.Atomic(churned, refuse);
                    context.Atomic(churned, replace);
                    churned++;
                    context.Atomic(_anchor, guest);
                    context.Atomic(_anchor, leave);
                }

                return sum;
            });
        }

        public SimulationWorld World { get; } = new();

        public Operation<(int Step, bool Churn), int> Work { get; }

        public RelationshipStorage Storage() => World.Execute(
            Operation.Define<Unit, RelationshipStorage>("storage", AccessSet.Of(Access.Read(_links)), (context, _) => context.Read(_links).Storage),
            default);
    }
}
