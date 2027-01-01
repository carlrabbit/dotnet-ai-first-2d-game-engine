namespace Engine.Simulation;

/// <summary>The one outstanding request of an owner on one channel.</summary>
/// <param name="Handle">The queued request, meaningful while outstanding.</param>
/// <param name="Generation">Distinguishes every request of the owner; a delivery of another one is stale.</param>
/// <param name="Outstanding">Whether something is still asked for.</param>
/// <param name="Due">The earliest instant asked for.</param>
/// <param name="Reasons">Every reason asked for since the last consumption, one bit each.</param>
/// <param name="Consumed">When a request was last consumed.</param>
public readonly record struct CoalescedEntry(
    RequestHandle Handle, long Generation, bool Outstanding, SimulationInstant Due, ulong Reasons, SimulationInstant Consumed);

/// <summary>What the queue carries: only who and which generation. The reasons are read from the entry.</summary>
public readonly record struct CoalescedRequest(EntityId Owner, long Generation);

/// <summary>
/// A channel on which each owner has at most one outstanding request. Further asks merge into it: reasons are
/// united and the due instant only moves earlier. The entry and the queued request change in one commit.
/// <para>
/// A handler consumes with <see cref="TryTake"/> inside its atomic scope. If it refuses or faults, the
/// reasons stay in the entry: the next ask queues a new request with them, or the host does so with
/// <see cref="Recover"/> after acknowledging the fault. An ask at or before the instant of the last
/// consumption is due <c>MinimumDelay</c> later, so a handler cannot loop within one instant.
/// </para>
/// </summary>
public sealed class CoalescedRequests
{
    private readonly SimulationCoordinator _clock;

    public CoalescedRequests(SimulationCoordinator clock, string name, SimulationDuration minimumDelay = default)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _clock = clock;
        MinimumDelay = minimumDelay > SimulationDuration.Zero ? minimumDelay : SimulationDuration.FromMicroseconds(1);
        Entries = clock.World.RegisterComponent<CoalescedEntry>($"{name}.pending");
        Queue = clock.RegisterRequests<CoalescedRequest>($"{name}.requests");
        RequestAccess = AccessSet.Of(Access.Structure(Entries), Access.Structure(Queue));
        TakeAccess = AccessSet.Of(Access.Write(Entries));
    }

    public ComponentStore<CoalescedEntry> Entries { get; }

    /// <summary>Handle it with the channel's consumer.</summary>
    public RequestQueue<CoalescedRequest> Queue { get; }

    public SimulationDuration MinimumDelay { get; }

    /// <summary>What <see cref="Request"/>, <see cref="Cancel"/> and <see cref="Recover"/> declare.</summary>
    public AccessSet RequestAccess { get; }

    /// <summary>What <see cref="TryTake"/> declares.</summary>
    public AccessSet TakeAccess { get; }

    public void Declare(SaveDeclaration save)
    {
        ArgumentNullException.ThrowIfNull(save);
        save.Saved(Entries);
        save.Saved(Queue);
    }

    /// <summary>Asks for a delivery, merging into an outstanding one.</summary>
    public CommitResult Request(SimContext context, EntityId owner, ulong reasons, SimulationInstant due) =>
        context.Atomic((Channel: this, owner, reasons, due), static (scope, s) => s.Channel.Merge(scope, s.owner, s.reasons, s.due));

    public CommitResult Cancel(SimContext context, EntityId owner) =>
        context.Atomic((Channel: this, owner), static (scope, s) =>
        {
            var entries = scope.Write(s.Channel.Entries);
            if (entries.TryGet(s.owner, out var entry) && entry.Outstanding)
            {
                scope.Write(s.Channel.Queue).Cancel(entry.Handle);
                entries.Set(s.owner, entry with { Outstanding = false, Reasons = 0, Handle = default });
            }

            return Decision.Commit;
        });

    /// <summary>
    /// Consumes the delivery of the outstanding generation and hands out the merged reasons. False for a
    /// superseded, cancelled or already consumed one, which changes nothing.
    /// </summary>
    public bool TryTake(SimContext context, CoalescedRequest request, out ulong reasons)
    {
        reasons = 0;
        if (!context.IsAlive(request.Owner))
        {
            return false;
        }

        var entries = context.Write(Entries);
        if (!entries.TryGet(request.Owner, out var entry) || !entry.Outstanding || entry.Generation != request.Generation)
        {
            return false;
        }

        reasons = entry.Reasons;
        entries.Set(request.Owner, entry with { Outstanding = false, Reasons = 0, Handle = default, Consumed = context.Now });
        return true;
    }

    /// <summary>
    /// Queues again what the request <paramref name="failed"/> was carrying. Refused while a fault is
    /// unacknowledged, when the handle is not the entry's and while that request is still queued.
    /// </summary>
    public CommitResult Recover(SimContext context, EntityId owner, RequestHandle failed)
    {
        if (_clock.Fault is not null)
        {
            return new CommitResult(CommitStatus.Rejected, 0, "coalescing.fault-unacknowledged");
        }

        return context.Atomic((Channel: this, owner, failed), static (scope, s) =>
        {
            var entries = scope.Write(s.Channel.Entries);
            if (!entries.TryGet(s.owner, out var entry) || !entry.Outstanding || entry.Handle != s.failed ||
                scope.Read(s.Channel.Queue).TryGet(entry.Handle, out _))
            {
                return Decision.Reject("coalescing.stale");
            }

            var generation = entry.Generation + 1;
            var handle = scope.Write(s.Channel.Queue).Schedule(scope.Now, new CoalescedRequest(s.owner, generation));
            entries.Set(s.owner, entry with { Handle = handle, Generation = generation, Due = scope.Now });
            return Decision.Commit;
        });
    }

    private Decision Merge(SimContext context, EntityId owner, ulong reasons, SimulationInstant due)
    {
        if (!context.IsAlive(owner))
        {
            return Decision.Reject("coalescing.owner");
        }

        var entries = context.Write(Entries);
        var had = entries.TryGet(owner, out var entry);
        var earliest = due < context.Now ? context.Now : due;
        if (had && earliest <= entry.Consumed && entry.Generation != 0)
        {
            earliest = entry.Consumed + MinimumDelay;
        }

        var merged = reasons;
        var queue = context.Write(Queue);
        if (had && entry.Outstanding)
        {
            merged |= entry.Reasons;
            if (entry.Due < earliest)
            {
                earliest = entry.Due;
            }

            if (context.Read(Queue).TryGet(entry.Handle, out _))
            {
                if (earliest < entry.Due)
                {
                    queue.Reschedule(entry.Handle, earliest);
                }

                entries.Set(owner, entry with { Due = earliest, Reasons = merged });
                return Decision.Commit;
            }

            // Its delivery was consumed without taking the entry: it gets a new one.
            earliest = earliest < context.Now ? context.Now : earliest;
        }

        var generation = entry.Generation + 1;
        var handle = queue.Schedule(earliest, new CoalescedRequest(owner, generation));
        var next = new CoalescedEntry(handle, generation, true, earliest, merged, entry.Consumed);
        if (had)
        {
            entries.Set(owner, next);
        }
        else
        {
            entries.Add(owner, next);
        }

        return Decision.Commit;
    }
}
