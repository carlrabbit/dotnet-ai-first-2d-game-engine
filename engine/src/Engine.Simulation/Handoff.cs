namespace Engine.Simulation;

/// <summary>One dispatch of a pipeline. It is data of one instant.</summary>
public readonly record struct BatchTicket(int World, int Pipeline, long Batch);

/// <summary>One slot occurrence of one batch: what producer and consumer requests carry.</summary>
public readonly record struct SlotTicket(int World, int Pipeline, long Batch, int Slot);

public enum HandoffStatus
{
    /// <summary>The published result was handed over, once.</summary>
    Taken,

    /// <summary>Another world, pipeline or batch, or the batch's instant has passed.</summary>
    Stale,

    /// <summary>Nothing was published into the slot.</summary>
    Missing,

    /// <summary>The producer's execution did not succeed, so what it wrote is not offered.</summary>
    Failed,

    /// <summary>The result was already taken.</summary>
    Duplicate,
}

public readonly record struct HandoffStatistics(
    int Slots, int Leases, int Published, long Batches, long Taken, long Discarded, long Refused);

/// <summary>
/// Bounded handoff of detached evaluation results from producing executions to later consuming ones: a fixed
/// set of reusable slots, each with a proposal and a short action list, and one batch in flight at a time.
/// A result is offered only after the producer's whole execution succeeded and is handed out once. Slots are
/// scratch, not authority: a new instant retires whatever was not taken.
/// </summary>
public sealed class HandoffPipeline<TProposal, TAction> : IExecutionHandoff
    where TProposal : unmanaged
    where TAction : unmanaged
{
    private static int _pipelines;

    private readonly SimulationWorld _world;
    private readonly TProposal[] _proposals;
    private readonly TAction[] _actions;
    private readonly int[] _counts;
    private readonly SlotState[] _states;
    private readonly Lock _gate = new();
    private readonly int _identity = Interlocked.Increment(ref _pipelines);
    private long _batch;
    private SimulationInstant _at;
    private int _assigned;
    private int _leases;
    private long _taken;
    private long _discarded;
    private long _refused;

    public HandoffPipeline(SimulationWorld world, int slots, int actionsPerSlot)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentOutOfRangeException.ThrowIfLessThan(slots, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(slots, 1 << 16);
        ArgumentOutOfRangeException.ThrowIfLessThan(actionsPerSlot, 1);
        _world = world;
        ActionsPerSlot = actionsPerSlot;
        _proposals = new TProposal[slots];
        _actions = new TAction[checked(slots * actionsPerSlot)];
        _counts = new int[slots];
        _states = new SlotState[slots];
    }

    private enum SlotState : byte
    {
        Free,
        Assigned,
        Writing,
        Published,
        Failed,
        Taking,
        Retired,
    }

    public int Slots => _states.Length;

    public int ActionsPerSlot { get; }

    public HandoffStatistics Measure()
    {
        lock (_gate)
        {
            var published = 0;
            foreach (var state in _states)
            {
                published += state == SlotState.Published ? 1 : 0;
            }

            return new(Slots, _leases, published, _batch, _taken, _discarded, _refused);
        }
    }

    /// <summary>
    /// Opens a batch at the current instant. Refused while an earlier one of this instant has unsettled work,
    /// or any one is leased: nothing is overwritten. Older data is discarded.
    /// </summary>
    public bool TryBegin(SimContext context, out BatchTicket batch)
    {
        Check(context);
        lock (_gate)
        {
            var busy = _leases != 0;
            if (!busy && _batch != 0 && _at == context.Now)
            {
                foreach (var state in _states)
                {
                    busy |= state is SlotState.Assigned or SlotState.Published;
                }
            }

            if (busy)
            {
                _refused++;
                batch = default;
                return false;
            }

            Retire();
            _batch++;
            _at = context.Now;
            batch = new(_world.Id, _identity, _batch);
            return true;
        }
    }

    /// <summary>Reserves the next slot of a batch. False when the pipeline is full.</summary>
    public bool TryAssign(BatchTicket batch, out SlotTicket ticket)
    {
        lock (_gate)
        {
            if (batch.World != _world.Id || batch.Pipeline != _identity || batch.Batch != _batch || _assigned == Slots)
            {
                _refused++;
                ticket = default;
                return false;
            }

            _states[_assigned] = SlotState.Assigned;
            ticket = new(batch.World, batch.Pipeline, batch.Batch, _assigned++);
            return true;
        }
    }

    /// <summary>Gives up a batch whose dispatch did not commit, unless work on it is already under way.</summary>
    public bool TryAbandon(BatchTicket batch)
    {
        lock (_gate)
        {
            if (batch.World != _world.Id || batch.Pipeline != _identity || batch.Batch != _batch || _leases != 0)
            {
                return false;
            }

            Retire();
            return true;
        }
    }

    /// <summary>
    /// Stores the result of one slot. It becomes visible only if the calling execution succeeds. False for a
    /// stale or already written slot, and when the actions do not fit.
    /// </summary>
    public bool TryPublish(SimContext context, SlotTicket ticket, in TProposal proposal, ReadOnlySpan<TAction> actions)
    {
        Check(context);
        lock (_gate)
        {
            if (!Current(ticket, context.Now) || _states[ticket.Slot] != SlotState.Assigned || actions.Length > ActionsPerSlot)
            {
                _refused++;
                return false;
            }

            _states[ticket.Slot] = SlotState.Writing;
            _leases++;
        }

        // The slot is leased to this execution: nothing else reads or writes it until it settles.
        _proposals[ticket.Slot] = proposal;
        actions.CopyTo(_actions.AsSpan(ticket.Slot * ActionsPerSlot));
        _counts[ticket.Slot] = actions.Length;
        context.Frame.HandOff(this, Encode(ticket, taking: false));
        return true;
    }

    /// <summary>
    /// Copies a published result out, once. The slot stays leased, and is consumed however the calling
    /// execution ends.
    /// </summary>
    public HandoffStatus TryTake(
        SimContext context, SlotTicket ticket, out TProposal proposal, Span<TAction> actions, out int count)
    {
        Check(context);
        proposal = default;
        count = 0;
        lock (_gate)
        {
            if (!Current(ticket, context.Now))
            {
                return HandoffStatus.Stale;
            }

            switch (_states[ticket.Slot])
            {
                case SlotState.Published:
                    break;
                case SlotState.Failed:
                    return HandoffStatus.Failed;
                case SlotState.Taking or SlotState.Retired:
                    return HandoffStatus.Duplicate;
                default:
                    return HandoffStatus.Missing;
            }

            count = _counts[ticket.Slot];
            if (actions.Length < count)
            {
                throw new ArgumentException("The destination is shorter than the published actions.", nameof(actions));
            }

            _states[ticket.Slot] = SlotState.Taking;
            _leases++;
            _taken++;
        }

        proposal = _proposals[ticket.Slot];
        _actions.AsSpan(ticket.Slot * ActionsPerSlot, count).CopyTo(actions);
        context.Frame.HandOff(this, Encode(ticket, taking: true));
        return HandoffStatus.Taken;
    }

    void IExecutionHandoff.Settle(long ticket, bool succeeded)
    {
        var slot = (int)(ticket & 0xFFFF);
        var taking = (ticket & 0x1_0000) != 0;
        lock (_gate)
        {
            _leases--;
            _states[slot] = taking ? SlotState.Retired : succeeded ? SlotState.Published : SlotState.Failed;
        }
    }

    // A batch cannot be retired while a lease is out, so a settlement needs no batch number.
    private static long Encode(SlotTicket ticket, bool taking) => (uint)ticket.Slot | (taking ? 0x1_0000L : 0);

    private bool Current(SlotTicket ticket, SimulationInstant now) =>
        ticket.World == _world.Id && ticket.Pipeline == _identity && ticket.Batch == _batch && _at == now &&
        (uint)ticket.Slot < (uint)_assigned;

    private void Retire()
    {
        foreach (var state in _states)
        {
            _discarded += state is SlotState.Published or SlotState.Assigned or SlotState.Failed ? 1 : 0;
        }

        Array.Clear(_states);
        _assigned = 0;
    }

    private void Check(SimContext context)
    {
        if (context.Frame.World != _world)
        {
            throw context.Frame.Fail("world.mismatch", "The pipeline serves another world.");
        }
    }
}
