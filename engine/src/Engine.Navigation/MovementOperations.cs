using Engine.Gameplay;
using Engine.Gameplay.Activities;
using Engine.Simulation;

namespace Engine.Navigation;

public sealed partial class MovementService
{
    /// <summary>
    /// Takes control of an actor and returns through <see cref="Current"/> a new receipt. Another live owner
    /// is refused; the same owner again retires its previous receipt.
    /// </summary>
    public Operation<MovementAcquire, CommitResult> Acquire { get; private set; } = null!;

    /// <summary>Starts a new request along a direction; a zero vector stops. Needs the current control only.</summary>
    public Operation<MoveDirection, CommitResult> Direction { get; private set; } = null!;

    /// <summary>Starts a new request to a goal. Needs the current control only.</summary>
    public Operation<MoveDestination, CommitResult> Destination { get; private set; } = null!;

    /// <summary>
    /// Ends the named request's progression, keeping control. A replaced request is refused as stale; one that
    /// already ended keeps its outcome.
    /// </summary>
    public Operation<MovementReceipt, CommitResult> Cancel { get; private set; } = null!;

    /// <summary>
    /// Gives control up. A receipt that is no longer current releases nothing and succeeds. Control a live
    /// activity run holds is refused: its activity releases it.
    /// </summary>
    public Operation<MovementReceipt, CommitResult> Release { get; private set; } = null!;

    /// <summary>The receipt of the actor's current request; token zero when nothing controls it.</summary>
    public Operation<EntityId, MovementReceipt> Current { get; private set; } = null!;

    public Operation<MovementReceipt, MovementState> Inspect { get; private set; } = null!;

    /// <summary>Commits the exit pose, context and route progress of a pending transition, after revalidation.</summary>
    public Operation<TransitionCompletion, CommitResult> CompleteTransition { get; private set; } = null!;

    public Operation<TransitionRefusal, CommitResult> RefuseTransition { get; private set; } = null!;

    /// <summary>The checks <see cref="CompleteTransition"/> makes, without changing anything.</summary>
    public Operation<TransitionQuery, TransitionFeasibility> Feasibility { get; private set; } = null!;

    /// <summary>
    /// Changes how the current request is walked. Receipt, destination, owner, route and progress stay; the
    /// strategy's memory starts afresh.
    /// </summary>
    public Operation<MoveLocomotion, CommitResult> Switch { get; private set; } = null!;

    /// <summary>Status, reason and progress of a request.</summary>
    public Operation<MovementReceipt, MovementReport> Report { get; private set; } = null!;

    /// <summary>Everything an operation composing the control operations declares.</summary>
    public AccessSet ControlAccess { get; private set; } = null!;

    private void DefineOperations()
    {
        var roots = _groups.Select(g => g.RootClaim).ToArray();
        ControlAccess = AccessSet.Of(
            [Access.Write(Movers), Access.Structure(Movers), Access.Read(_bodies), Access.Read(_navigation.Members),
                Access.Read(Interactions), .. roots]);
        var read = AccessSet.Of([Access.Read(Movers), .. roots]);
        var transition = AccessSet.Union(
            AccessSet.Of(
                [Access.Write(Movers), Access.Write(_bodies), Access.Write(_navigation.Members), Access.Read(Interactions), .. roots]),
            _navigation.ReadAccess);

        Acquire = Composed.Atomic<MovementAcquire>("movement.acquire", ControlAccess, (context, args) =>
            TryAcquire(context, args.Actor, args.Policy, MovementOwner.Direct(args.Tag)));
        Direction = Composed.Atomic<MoveDirection>("movement.direction", ControlAccess, (context, args) =>
        {
            var length = Math.Sqrt((args.X * args.X) + (args.Z * args.Z));
            if (!double.IsFinite(length))
            {
                return Decision.Reject(MovementRejection.Invalid);
            }

            var still = length == 0;
            return Change(context, args.Receipt, exact: false, (args, still, length), static (s, mover, now) => Requested(mover, now) with
            {
                Intent = s.still ? MovementIntent.None : MovementIntent.Direction,
                Status = s.still ? MovementStatus.Idle : MovementStatus.Active,
                DirectionX = s.still ? 0 : s.args.X / s.length,
                DirectionZ = s.still ? 0 : s.args.Z / s.length,

                // A new intent keeps no residue of the old one.
                FractionX = 0,
                FractionZ = 0,
            });
        });
        Destination = Composed.Atomic<MoveDestination>("movement.destination", ControlAccess, (context, args) =>
        {
            // A dead or foreign target is refused here; one lost later ends the request.
            if (!_navigation.IsValid(args.Goal) ||
                (args.Goal.Target != default && _navigation.Resolve(context, args.Goal, out _) != RouteStatus.Success))
            {
                return Decision.Reject(MovementRejection.Invalid);
            }

            return Change(context, args.Receipt, exact: false, args.Goal, static (goal, mover, now) => Requested(mover, now) with
            {
                Intent = MovementIntent.Destination,
                Status = MovementStatus.Active,
                Goal = goal,
                FractionX = 0,
                FractionZ = 0,
            });
        });
        Cancel = Composed.Atomic<MovementReceipt>("movement.cancel", ControlAccess, (context, receipt) =>
        {
            // Cancelling is the outcome of this request, not a new one.
            var result = Change(context, receipt, exact: true, 0, static (_, mover, now) => mover.Terminal
                ? mover
                : Started(mover, now) with
                {
                    Intent = MovementIntent.None,
                    Status = MovementStatus.Cancelled,
                    Terminal = true,
                    FractionX = 0,
                    FractionZ = 0,
                });
            if (result.RejectionReason is null)
            {
                Retire(receipt.Actor);
            }

            return result;
        });
        Release = Composed.Atomic<MovementReceipt>("movement.release", ControlAccess, (context, receipt) =>
        {
            if (context.IsAlive(receipt.Actor) && context.Read(Movers).TryGet(receipt.Actor, out var mover) &&
                mover.Token == receipt.Token && mover.Status != MovementStatus.Released)
            {
                if (mover.Owner.Group >= 0 && Alive(context, receipt.Actor, mover.Owner))
                {
                    return Decision.Reject(MovementRejection.Held);
                }

                Drop(context, receipt.Actor, in mover);
            }

            return Decision.Commit;
        });
        Current = Operation.Define<EntityId, MovementReceipt>("movement.current", read, (context, actor) =>
            context.Read(Movers).TryGet(actor, out var mover) && mover.Status != MovementStatus.Released
                ? new MovementReceipt(actor, mover.Token, mover.Request)
                : new MovementReceipt(actor, 0, 0));
        Inspect = Operation.Define<MovementReceipt, MovementState>("movement.inspect", read, (context, receipt) =>
            context.Read(Movers).TryGet(receipt.Actor, out var mover) && Names(receipt, in mover)
                ? new MovementState(mover.Status, mover.Reason, mover.Terminal, mover.Intent, mover.Connection, mover.Transition)
                : new MovementState(MovementStatus.Superseded, MovementReason.None, true, MovementIntent.None, -1, 0));
        Switch = Composed.Atomic<MoveLocomotion>("movement.switch", ControlAccess, (context, args) =>
            (uint)args.Locomotion >= (uint)_locomotions.Length
                ? Decision.Reject(MovementRejection.Invalid)
                : Change(context, args.Receipt, exact: true, args.Locomotion, static (locomotion, mover, _) => mover.Terminal
                    ? mover
                    : mover with { Locomotion = locomotion, Maneuver = new Maneuver { Deviated = mover.Maneuver.Deviated } }));
        Report = Operation.Define<MovementReceipt, MovementReport>("movement.report", read, (context, receipt) =>
            context.Read(Movers).TryGet(receipt.Actor, out var mover) && Names(receipt, in mover)
                ? new MovementReport(
                    mover.Status, mover.Reason, Timed(in mover, Suspension(context, receipt.Actor, mover.Owner)).Progress)
                : new MovementReport(MovementStatus.Superseded, MovementReason.None, default));
        CompleteTransition = Operation.Define<TransitionCompletion, CommitResult>("movement.complete-transition", transition, Complete);
        var feasibility = AccessSet.Union(
            AccessSet.Of([Access.Read(Movers), Access.Read(Interactions), .. roots]), _navigation.ReadAccess);
        Feasibility = Operation.Define<TransitionQuery, TransitionFeasibility>("movement.feasibility", feasibility, (context, args) =>
            Exit(context, args.Receipt, args.Transition, out _, out _, out _) switch
            {
                null => TransitionFeasibility.Feasible,
                MovementRejection.Moved => TransitionFeasibility.NotAtEntry,
                MovementRejection.ExitOccupied => TransitionFeasibility.Occupied,
                MovementRejection.ExitInvalid or MovementRejection.NoInteraction => TransitionFeasibility.Invalid,
                _ => TransitionFeasibility.NotPending,
            });
        RefuseTransition = Composed.Atomic<TransitionRefusal>("movement.refuse-transition", ControlAccess, (context, args) =>
        {
            if (Pending(context, args.Receipt, args.Transition, out var mover, out _) is { } reason)
            {
                return Decision.Reject(reason);
            }

            // A retry asks again from the entry under a new transition number.
            context.Write(Movers).Set(args.Receipt.Actor, args.Retry
                ? mover with { Transition = mover.Transition + 1, Since = context.Now }
                : mover with
                {
                    Intent = MovementIntent.None,
                    Status = MovementStatus.Failed,
                    Reason = MovementReason.TransitionRefused,
                    Terminal = true,
                    Connection = -1,
                    EntryAtTo = false,
                    Since = context.Now,
                });
            return Decision.Commit;
        });
    }

    private static Mover Started(in Mover mover, SimulationInstant now) => mover with
    {
        Reason = MovementReason.None,
        Terminal = false,
        Blocked = 0,
        Route = 0,
        Leg = 0,
        Waypoint = 0,
        Connection = -1,
        EntryAtTo = false,
        Since = now,
    };

    /// <summary>A new intent: the previous request's receipts stop observing anything.</summary>
    private static Mover Requested(in Mover mover, SimulationInstant now) => Started(mover, now) with
    {
        Request = mover.Request + 1,
        Maneuver = default,
        Progress = new MovementProgress { Advanced = now },
    };

    private static bool Names(in MovementReceipt receipt, in Mover mover) =>
        mover.Token == receipt.Token && mover.Request == receipt.Request && mover.Status != MovementStatus.Released;

    // The arguments travel as a value, so that a request allocates no closure.
    private Decision Change<TState>(
        SimContext context, MovementReceipt receipt, bool exact, TState state, Func<TState, Mover, SimulationInstant, Mover> change)
    {
        if (!context.IsAlive(receipt.Actor) || !context.Read(Movers).TryGet(receipt.Actor, out var mover) ||
            mover.Token != receipt.Token || (exact && mover.Request != receipt.Request) || mover.Status == MovementStatus.Released ||
            !Alive(context, receipt.Actor, mover.Owner))
        {
            return Decision.Reject(MovementRejection.Stale);
        }

        var timed = Timed(in mover, Suspension(context, receipt.Actor, mover.Owner));
        context.Write(Movers).Set(receipt.Actor, change(state, timed, context.Now));
        return Decision.Commit;
    }

    private Decision TryAcquire(SimContext context, EntityId actor, int policy, MovementOwner owner)
    {
        if (!context.IsAlive(actor) || !context.Read(_bodies).Has(actor))
        {
            return Decision.Reject(MovementRejection.NoActor);
        }

        if ((uint)policy >= (uint)_policies.Length)
        {
            return Decision.Reject(MovementRejection.Invalid);
        }

        if (!context.Read(Interactions).Has(actor))
        {
            return Decision.Reject(MovementRejection.NoInteraction);
        }

        var movers = context.Write(Movers);
        var had = movers.TryGet(actor, out var old);
        if (had && old.Status != MovementStatus.Released && old.Owner != owner && Alive(context, actor, old.Owner))
        {
            return Decision.Reject(MovementRejection.Owned);
        }

        var mover = new Mover
        {
            Owner = owner,
            Token = old.Token + 1,
            Request = old.Request + 1,
            Transition = old.Transition,
            Policy = policy,
            Locomotion = _policies[policy].Locomotion,
            Status = MovementStatus.Idle,
            Connection = -1,
            Since = context.Now,
            Paused = Suspension(context, actor, in owner),
        };
        if (had)
        {
            movers.Set(actor, mover);
        }
        else
        {
            movers.Add(actor, mover);
        }

        Retire(actor);
        return Decision.Commit;
    }

    /// <summary>The record stays, so that token and transition numbers are never used again.</summary>
    private void Drop(SimContext context, EntityId actor, in Mover mover)
    {
        context.Write(Movers).Set(actor, new Mover
        {
            // No group: the default group number would name the first one, which a saved game has to find.
            Owner = MovementOwner.Direct(),
            Token = mover.Token,
            Request = mover.Request,
            Transition = mover.Transition,
            Policy = mover.Policy,
            Status = MovementStatus.Released,
            Connection = -1,
        });
        Retire(actor);
    }

    private string? Pending(SimContext context, MovementReceipt receipt, long transition, out Mover mover, out SimulationInstant changed)
    {
        (mover, changed) = (default, default);
        if (!context.IsAlive(receipt.Actor) || !context.Read(Movers).TryGet(receipt.Actor, out mover) || !Names(receipt, in mover))
        {
            return MovementRejection.Stale;
        }

        if (!Running(context, receipt.Actor, mover.Owner, out changed))
        {
            return MovementRejection.NotRunning;
        }

        return mover.Status != MovementStatus.AwaitingTransition || mover.Transition != transition ? MovementRejection.NotAwaiting : null;
    }

    /// <summary>Why the pending transition cannot be completed now, and what completing it would use.</summary>
    private string? Exit(
        SimContext context, MovementReceipt receipt, long transition, out Mover mover, out SpatialBody body, out TerrainEndpoint exit)
    {
        (body, exit) = (default, default);
        if (Pending(context, receipt, transition, out mover, out _) is { } pending)
        {
            return pending;
        }

        var actor = receipt.Actor;
        var policy = _policies[mover.Policy];
        var connection = _navigation.Content.Connections[mover.Connection];
        body = context.Read(_bodies).Get(actor);
        var found = context.Read(_navigation.Members).TryGet(actor, out var member);

        // The actor must still stand at the end it entered by, in that end's context; standing at the other
        // does not turn the transition round.
        var entry = mover.EntryAtTo ? connection.To : connection.From;
        exit = mover.EntryAtTo ? connection.From : connection.To;
        if (!found || !At(body, member, entry))
        {
            return MovementRejection.Moved;
        }

        if (!_navigation.Permits(policy.Profile, mover.Connection) ||
            !_navigation.IsClear(context, policy.Profile, exit.Context, exit.Position.X, exit.Position.Z, exit.Position.X, exit.Position.Z))
        {
            return MovementRejection.ExitInvalid;
        }

        if (!context.Read(Interactions).TryGet(actor, out var interaction))
        {
            return MovementRejection.NoInteraction;
        }

        return Occupied(context, actor, in body, interaction, exit.Context, exit.Position.X, exit.Position.Z)
            ? MovementRejection.ExitOccupied
            : null;

        static bool At(in SpatialBody body, in NavigationBody member, in TerrainEndpoint end) =>
            member.Contexts == 1UL << (end.Context.Value - 1) && body.Position.X == end.Position.X && body.Position.Z == end.Position.Z;
    }

    private CommitResult Complete(SimContext context, TransitionCompletion args)
    {
        var actor = args.Receipt.Actor;
        var reason = Exit(context, args.Receipt, args.Transition, out var mover, out var body, out var exit);

        // Rejecting inside a scope dooms an enclosing one as any refused command does.
        return context.Atomic((Service: this, args, mover, body, exit, reason), static (scope, s) =>
        {
            if (s.reason is not null)
            {
                return Decision.Reject(s.reason);
            }

            var (service, actor) = (s.Service, s.args.Receipt.Actor);
            var position = s.body.Position;
            scope.Write(service._bodies).Set(actor, s.body with
            {
                Position = new WorldPosition(s.exit.Position.X, s.args.Y ?? position.Y, s.exit.Position.Z),
            });
            scope.Write(service._navigation.Members).Set(actor, service._navigation.Actor(s.exit.Context));
            scope.Write(service.Movers).Set(actor, s.mover with
            {
                Status = MovementStatus.Active,
                Reason = MovementReason.None,
                Connection = -1,
                EntryAtTo = false,
                Leg = s.mover.Leg + 1,
                Waypoint = 0,
                Maneuver = default,
                FractionX = 0,
                FractionZ = 0,
                Since = scope.Now,
            });

            // The route goes on from the exit: this is no deviation from it.
            service.Arrive(actor, s.exit.Position.X, s.exit.Position.Z, s.exit.Context);
            return Decision.Commit;
        });
    }
}
