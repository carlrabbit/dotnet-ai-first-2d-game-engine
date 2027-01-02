using Engine.Gameplay.Needs;
using Engine.Gameplay.Perception;
using Engine.Navigation;
using Engine.Planning;
using Engine.Search;
using Engine.Simulation;

namespace Engine.Gameplay.Examples;

public sealed partial class DecisionWorld
{
    private static readonly Sense Sight = new("decision.sight", 800);
    private static readonly Sense Smell = new("decision.smell", 600);

    private WorkspacePool<Evaluator> _evaluators = null!;
    private HandoffPipeline<StagedHeader, DecisionAction>? _handoff;
    private AccessSet _gatherAccess = AccessSet.None;

    public HandoffStatistics Handoff => _handoff?.Measure() ?? default;

    /// <summary>
    /// What an actor would plan now, without changing anything. The same gather and search serve direct and
    /// staged commitment.
    /// </summary>
    public (DecisionGoal Goal, SearchResult<long> Result, DecisionAction[] Actions) Consider(EntityId actor)
    {
        _consider ??= Operation.Define<EntityId, (DecisionGoal, SearchResult<long>, DecisionAction[])>(
            "decision.consider",
            _gatherAccess,
            (context, id) =>
            {
                if (!_evaluators.TryLease(out var lease))
                {
                    throw new SimulationException("decision.evaluators", "No evaluator is free.");
                }

                using (lease)
                {
                    var evaluator = lease.Value;
                    Gather(context, id, evaluator);
                    var result = evaluator.Search();
                    return (evaluator.View.Goal, result, evaluator.Plan.AsSpan(0, evaluator.Length).ToArray());
                }
            });
        return Clock.Execute(_consider, actor);
    }

    private Operation<EntityId, (DecisionGoal, SearchResult<long>, DecisionAction[])>? _consider;

    private void ComposeDeciding()
    {
        _evaluators = new(Options.Leases, _ => new Evaluator(Options));
        _gatherAccess = AccessSet.Union(
            Goods.Goods.ReadAccess,
            Navigation.ReadAccess,
            Plans.ReadAccess,
            AccessSet.Of(
                Access.Read(Goods.Bodies),
                Access.Read(Goods.Mass.Weights),
                Access.Read(Deciders),
                Access.Read(Places),
                Access.Read(Energy),
                Access.Read(Personal),
                Access.Read(Shared),
                Access.Read(Hunger.Store),
                Access.Read(Hunger.Holds),
                Access.Read(Intents)),
            Stocked?.ReadAccess ?? AccessSet.None,
            Stoves?.ReadAccess ?? AccessSet.None);
        var commit = AccessSet.Union(Commitment.Commit.Access, AccessSet.Of(Access.Structure(Intents)));

        if (Options.Staged)
        {
            ComposeStaged(commit);
        }
        else
        {
            Clock.Handle(Reconsider.Queue, Operation.Define<CoalescedRequest, CommitResult>(
                "decision.decide",
                AccessSet.Union(_gatherAccess, commit, Reconsider.TakeAccess),
                Decide));
        }

        var none = SimulationInstant.Zero;
        Clock.AddFixedStep(DefineSurvivorSight(), SimulationDuration.FromMilliseconds(500), none);
        Clock.AddFixedStep(DefineHorde(), SimulationDuration.FromMilliseconds(200), none);
        if (Options.Triggers)
        {
            Clock.AddFixedStep(DefineTriggers(), SimulationDuration.FromSeconds(1), none);
        }
    }

    private CommitResult Decide(SimContext context, CoalescedRequest request)
    {
        var actor = request.Owner;
        if (!context.IsAlive(actor) || !context.Read(Reconsider.Entries).TryGet(actor, out var entry) ||
            !entry.Outstanding || entry.Generation != request.Generation)
        {
            return new(CommitStatus.NoChange, 0, null);
        }

        if (!_evaluators.TryLease(out var lease))
        {
            return new(CommitStatus.Rejected, 0, "decision.evaluators");
        }

        using (lease)
        {
            var evaluator = lease.Value;
            var found = Evaluate(context, actor, entry.Reasons, evaluator, out var header);
            return context.Atomic((Self: this, request, evaluator, found, header), static (scope, s) =>
            {
                if (!s.Self.Reconsider.TryTake(scope, s.request, out _) || !s.found)
                {
                    return Decision.Commit;
                }

                var proposal = new Proposal<DecisionAction>(
                    s.request.Owner, s.header.Stamp, s.request.Generation,
                    s.evaluator.Plan.AsMemory(0, s.evaluator.Length));
                s.Self.Commit(scope, in proposal, s.header.Goal);
                return Decision.Commit;
            });
        }
    }

    // Read only: whether there is something to commit, and what it was decided from.
    private bool Evaluate(SimContext context, EntityId actor, ulong reasons, Evaluator evaluator, out StagedHeader header)
    {
        Plans.TryRead(context, actor, out var plan);
        var active = plan.Status == PlanStatus.Active;
        header = new(actor, plan.Stamp, DecisionGoal.None, 0);
        if (active && (reasons & ReconsiderReason.Urgent) == 0)
        {
            return false;
        }

        Gather(context, actor, evaluator);
        var goal = evaluator.View.Goal;
        header = header with { Goal = goal };

        // Self care interrupts work; an intention already being pursued is left to finish.
        if (goal == DecisionGoal.None || (active && context.Read(Intents).TryGet(actor, out var intent) && intent.Goal == goal))
        {
            return false;
        }

        var result = evaluator.Search();
        Count(result, evaluator.View);
        if (!result.Found)
        {
            Interlocked.Increment(ref result.Conclusive ? ref Counters.NoPlan : ref Counters.Inconclusive);
        }

        return result.Found;
    }

    private void Count(in SearchResult<long> result, DecisionView view)
    {
        Interlocked.Add(ref Counters.Facts, view.Facts);
        Interlocked.Add(ref Counters.Duplicates, view.Duplicates);
        Interlocked.Add(ref Counters.Overflows, view.Overflows);
        Interlocked.Increment(ref Counters.Evaluations);
        Interlocked.Add(ref Counters.Found, result.Found ? 1 : 0);
        Interlocked.Add(ref Counters.Expansions, result.Counters.Expansions);
        Interlocked.Add(ref Counters.Attempts, result.Counters.Attempts);
        Interlocked.Add(ref Counters.RouteQueries, view.RouteQueries);
    }

    private void Commit(SimContext context, in Proposal<DecisionAction> proposal, DecisionGoal goal)
    {
        var result = Commitment.Commit.Invoke(context, proposal);
        switch (result.Outcome)
        {
            case CommitmentOutcome.Accepted:
                Interlocked.Increment(ref Counters.Accepted);
                break;
            case CommitmentOutcome.Deferred:
                Interlocked.Increment(ref Counters.Deferred);
                break;
            case CommitmentOutcome.Obsolete:
                Interlocked.Increment(ref Counters.Obsolete);
                return;
            default:
                Interlocked.Increment(ref Counters.Refused);
                return;
        }

        var intents = context.Write(Intents);
        if (intents.Has(proposal.Actor))
        {
            intents.Set(proposal.Actor, new PlanIntent(goal));
        }
        else
        {
            intents.Add(proposal.Actor, new PlanIntent(goal));
        }
    }

    // Staged: asks are collected, a dispatch hands out slots, producers evaluate read only and consumers commit.
    // No execution ever waits for an evaluator: there is one producer queue per evaluator, each of which the
    // coordinator runs one request at a time, so no more producers are admitted together than can be served.
    private void ComposeStaged(AccessSet commit)
    {
        var handoff = _handoff = new(Clock.World, Batch, 8);
        var lanes = Options.Leases;
        var produce = new RequestQueue<ProduceRequest>[lanes];
        for (var lane = 0; lane < lanes; lane++)
        {
            produce[lane] = Clock.RegisterRequests<ProduceRequest>($"decision.produce.{lane}");
        }

        var consume = Clock.RegisterRequests<ProduceRequest>("decision.commit");
        var cursor = _cursor = Clock.World.RegisterComponent<int>("decision.cursor");
        _scratch.AddRange(produce);
        _scratch.Add(consume);

        Clock.Handle(Reconsider.Queue, Composed.Atomic<CoalescedRequest>(
            "decision.collect",
            AccessSet.Union(Reconsider.TakeAccess, AccessSet.Of(Access.Structure(Wanting))),
            (context, request) =>
            {
                if (Reconsider.TryTake(context, request, out var reasons))
                {
                    var wanting = context.Write(Wanting);
                    if (wanting.TryGet(request.Owner, out var already))
                    {
                        wanting.Set(request.Owner, new(already.Reasons | reasons, already.Asked + 1));
                    }
                    else
                    {
                        wanting.Add(request.Owner, new(reasons, 1));
                    }
                }

                return Decision.Commit;
            }));

        var due = new EntityId[Batch];
        var dispatch = Composed.Atomic<PeriodicTick>(
            "decision.dispatch",
            AccessSet.Of(
            [
                Access.Read(Wanting), Access.Write(cursor), Access.Structure(consume), .. produce.Select(Access.Structure),
            ]),
            (context, _) =>
            {
                if (!context.Read(cursor).TryGet(_dispatcher, out var next))
                {
                    return Decision.Commit;
                }

                var wanting = context.Read(Wanting);
                var count = 0;

                // Round the actors from where the last batch ended, so that none is passed over for ever.
                var start = next;
                for (var i = 0; i < _deciders.Count && count < Batch; i++)
                {
                    var index = (start + i) % _deciders.Count;
                    if (wanting.Has(_deciders[index]))
                    {
                        due[count++] = _deciders[index];
                        next = index + 1;
                    }
                }

                if (count == 0 || !handoff.TryBegin(context, out var batch))
                {
                    return Decision.Commit;
                }

                for (var i = 0; i < count && handoff.TryAssign(batch, out var ticket); i++)
                {
                    context.Write(produce[i % lanes]).Schedule(context.Now, new ProduceRequest(ticket, due[i]));
                    context.Write(consume).Schedule(context.Now, new ProduceRequest(ticket, due[i]));
                    Interlocked.Increment(ref Counters.Dispatched);
                }

                context.Write(cursor).Set(_dispatcher, next);
                return Decision.Commit;
            });
        Clock.AddFixedStep(dispatch, SimulationDuration.FromMilliseconds(100), SimulationInstant.Zero);

        var producers = new WorkSource[lanes];
        for (var lane = 0; lane < lanes; lane++)
        {
            // Writing the lane is what makes the queue take one request at a time.
            var claim = Clock.World.RegisterComponent<byte>($"decision.lane.{lane}");
            _scratch.Add(claim);
            producers[lane] = Clock.Handle(produce[lane], Operation.Define<ProduceRequest, CommitResult>(
                $"decision.evaluate.{lane}",
                AccessSet.Union(_gatherAccess, AccessSet.Of(Access.Read(Wanting), Access.Write(claim))),
                (context, request) => Produce(context, handoff, request)));
        }

        var buffer = new DecisionAction[8];
        Clock.Handle(
            consume,
            Composed.Atomic<ProduceRequest>(
                "decision.apply",
                AccessSet.Union(commit, AccessSet.Of(Access.Structure(Wanting))),
                (context, request) =>
                {
                    // A slot that offers nothing leaves the actor wanting, for a later dispatch.
                    if (handoff.TryTake(context, request.Ticket, out var header, buffer, out var count) != HandoffStatus.Taken)
                    {
                        Interlocked.Increment(ref Counters.Retried);
                        return Decision.Commit;
                    }

                    Interlocked.Increment(ref Counters.Taken);
                    Options.Probe?.Invoke(DecisionStage.Apply, request.Actor);
                    if (context.IsAlive(request.Actor))
                    {
                        // An ask that arrived after this evaluation read them stays.
                        var wanting = context.Write(Wanting);
                        if (wanting.TryGet(request.Actor, out var want))
                        {
                            if (want.Asked == header.Asked)
                            {
                                wanting.Remove(request.Actor);
                            }
                        }

                        if (count != 0)
                        {
                            var proposal = new Proposal<DecisionAction>(
                                header.Actor, header.Stamp, request.Ticket.Batch, buffer.AsMemory(0, count));
                            Commit(context, in proposal, header.Goal);
                        }
                    }

                    return Decision.Commit;
                }),
            producers);
    }

    private CommitResult Produce(SimContext context, HandoffPipeline<StagedHeader, DecisionAction> handoff, ProduceRequest request)
    {
        if (!context.IsAlive(request.Actor) || !context.Read(Wanting).TryGet(request.Actor, out var want))
        {
            return new(CommitStatus.NoChange, 0, null);
        }

        if (!_evaluators.TryLease(out var lease))
        {
            Interlocked.Increment(ref Counters.LeaseRefusals);
            return new(CommitStatus.Rejected, 0, "decision.evaluators");
        }

        using (lease)
        {
            var busy = Interlocked.Increment(ref Counters.EvaluatorsBusy);
            for (var seen = Counters.EvaluatorHighWater; busy > seen;)
            {
                var found = Interlocked.CompareExchange(ref Counters.EvaluatorHighWater, busy, seen);
                seen = found == seen ? busy : found;
            }

            try
            {
                var evaluator = lease.Value;
                var found = Evaluate(context, request.Actor, want.Reasons, evaluator, out var header);
                header = header with { Asked = want.Asked };
                handoff.TryPublish(context, request.Ticket, in header, evaluator.Plan.AsSpan(0, found ? evaluator.Length : 0));
                Options.Probe?.Invoke(DecisionStage.Evaluate, request.Actor);
            }
            finally
            {
                Interlocked.Decrement(ref Counters.EvaluatorsBusy);
            }
        }

        return new(CommitStatus.NoChange, 0, null);
    }

    private Operation<PeriodicTick, CommitResult> DefineTriggers() => Composed.Atomic<PeriodicTick>(
        "decision.triggers",
        AccessSet.Union(
            Reconsider.RequestAccess,
            Plans.ReadAccess,
            AccessSet.Of(Access.Read(Hunger.Store), Access.Read(Intents))),
        (context, _) =>
        {
            foreach (var actor in _deciders)
            {
                if (!context.IsAlive(actor))
                {
                    continue;
                }

                if (!Plans.TryRead(context, actor, out var plan) || plan.Status != PlanStatus.Active)
                {
                    Reconsider.Request(context, actor, ReconsiderReason.Idle, context.Now);
                }
                else if (context.Read(Intents).TryGet(actor, out var intent) && intent.Goal == DecisionGoal.Supply &&
                    Hunger.Projector.Definition.Evaluate(context.Read(Hunger.Store).Get(actor), context.Now) >= Starving)
                {
                    Reconsider.Request(context, actor, ReconsiderReason.Urgent, context.Now);
                }
            }

            return Decision.Commit;
        });

    private Operation<PeriodicTick, CommitResult> DefineSurvivorSight()
    {
        var scratch = new PerceptionScratch();
        return Composed.Atomic<PeriodicTick>("decision.sight", ObserveAccess, (context, _) =>
        {
            var spatial = context.Spatial(Goods.Bodies);
            var bodies = context.Read(Goods.Bodies);
            var places = context.Read(Places);
            var deciders = context.Read(Deciders);
            foreach (var actor in _deciders)
            {
                // Clones are told by their settlement; survivors have only their own eyes.
                if (!deciders.TryGet(actor, out var decider) || !decider.Settlement.IsNone)
                {
                    continue;
                }

                var body = bodies.Get(actor);
                spatial.Perceive(new Observer(actor, body.Position, body.Yaw), Sight, null, scratch);
                foreach (var found in scratch.Detections)
                {
                    if (places.Has(found.Target))
                    {
                        Observe(context, actor, found.Target);
                    }
                }
            }

            return Decision.Commit;
        });
    }

    private Operation<PeriodicTick, CommitResult> DefineHorde()
    {
        var scratch = new PerceptionScratch();
        return Composed.Atomic<PeriodicTick>(
            "decision.horde",
            AccessSet.Union(
                Movement.Acquire.Access,
                Movement.Destination.Access,
                Movement.Current.Access,
                AccessSet.Of(
                    Access.Read(Zombies), Access.Read(Deciders), Access.Read(Goods.Bodies), Access.Write(Chasing))),
            (context, _) =>
            {
                var spatial = context.Spatial(Goods.Bodies);
                var deciders = context.Read(Deciders);
                foreach (var id in _zombies)
                {
                    var body = context.Read(Goods.Bodies).Get(id);
                    spatial.Perceive(new Observer(id, body.Position, body.Yaw), Smell, null, scratch);
                    foreach (var found in scratch.Detections)
                    {
                        if (!deciders.Has(found.Target))
                        {
                            continue;
                        }

                        var goal = new NavPoint(Navigation.Content.Context("ground"), found.Position.X, found.Position.Z);
                        if (context.Read(Chasing).TryGet(id, out var chased) &&
                            Math.Abs(chased.X - goal.X) <= 50 && Math.Abs(chased.Z - goal.Z) <= 50)
                        {
                            break;
                        }

                        var receipt = Movement.Current.Invoke(context, id);
                        if (receipt.Token == 0)
                        {
                            Movement.Acquire.Invoke(context, new MovementAcquire(id, 0));
                            receipt = Movement.Current.Invoke(context, id);
                        }

                        Movement.Destination.Invoke(context, new MoveDestination(receipt, goal));
                        context.Write(Chasing).Set(id, goal);
                        Counters.Redirects++;
                        break;
                    }
                }

                return Decision.Commit;
            });
    }
}
