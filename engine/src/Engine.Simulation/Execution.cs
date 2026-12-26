using System.Collections.ObjectModel;

namespace Engine.Simulation;

/// <summary>The result of an operation that returns nothing.</summary>
public readonly record struct Unit;

/// <summary>
/// A named gameplay operation with the access it may use. Declare an instance once and reuse it.
/// Composition is a plain call of <see cref="Invoke"/> with the parent's context; the parent declares the
/// union of the access of its parts, and every actual access is still checked.
/// </summary>
public sealed class Operation<TArgs, TResult>
{
    private readonly OperationBody<TArgs, TResult> _body;

    internal Operation(string name, AccessSet access, OperationBody<TArgs, TResult> body)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(body);
        Name = name;
        Access = access;
        _body = body;
    }

    public string Name { get; }

    public AccessSet Access { get; }

    /// <summary>Runs inside the caller's authority and atomic scope; nothing is scheduled.</summary>
    public TResult Invoke(SimContext context, TArgs args) => _body(context, args);
}

public static class Operation
{
    /// <summary>Without a declared access, use <see cref="AccessSet.Exclusive"/> through the other overload.</summary>
    public static Operation<TArgs, TResult> Define<TArgs, TResult>(string name, AccessSet access, OperationBody<TArgs, TResult> body) =>
        new(name, access, body);

    public static Operation<TArgs, TResult> Define<TArgs, TResult>(string name, OperationBody<TArgs, TResult> body) =>
        new(name, AccessSet.Exclusive, body);

    public static Operation<TArgs, Unit> Action<TArgs>(string name, AccessSet access, OperationAction<TArgs> body)
    {
        ArgumentNullException.ThrowIfNull(body);
        return new(name, access, (context, args) =>
        {
            body(context, args);
            return default;
        });
    }
}

/// <summary>Work that the world's admission gate queues on the thread pool once granted.</summary>
internal interface IAdmittedWork : IThreadPoolWorkItem
{
    AccessSet Access { get; }

    string Name { get; }

    Frame? Frame { set; }
}

internal interface IAdmissionTicket
{
    AccessSet Access { get; }

    void Granted();
}

/// <summary>
/// The single admission point of a world. A request runs when it conflicts with nothing running and with
/// nothing that asked earlier and is still waiting, so an exclusive request cannot be starved.
/// </summary>
internal sealed class AdmissionGate
{
    private readonly Lock _sync = new();
    private readonly List<IAdmissionTicket> _running = [];
    private readonly List<IAdmissionTicket> _waiting = [];

    public (int Running, int Waiting) Counts
    {
        get
        {
            lock (_sync)
            {
                return (_running.Count, _waiting.Count);
            }
        }
    }

    /// <summary>True when admitted now; otherwise <see cref="IAdmissionTicket.Granted"/> follows later.</summary>
    public bool Request(IAdmissionTicket ticket)
    {
        lock (_sync)
        {
            if (!Conflicts(ticket, _running, _running.Count) && !Conflicts(ticket, _waiting, _waiting.Count))
            {
                _running.Add(ticket);
                return true;
            }

            _waiting.Add(ticket);
            return false;
        }
    }

    public void Release(IAdmissionTicket ticket)
    {
        lock (_sync)
        {
            _running.Remove(ticket);
            for (var i = 0; i < _waiting.Count;)
            {
                var next = _waiting[i];
                if (Conflicts(next, _running, _running.Count) || Conflicts(next, _waiting, i))
                {
                    i++;
                    continue;
                }

                _waiting.RemoveAt(i);
                _running.Add(next);
                next.Granted();
            }
        }
    }

    private static bool Conflicts(IAdmissionTicket ticket, List<IAdmissionTicket> others, int count)
    {
        for (var i = 0; i < count; i++)
        {
            if (ticket.Access.ConflictsWith(others[i].Access))
            {
                return true;
            }
        }

        return false;
    }
}

public enum ExecutionMode
{
    /// <summary>Compatible nodes may overlap on the thread pool.</summary>
    Parallel,

    /// <summary>One node at a time on the calling thread, in dependency then insertion order.</summary>
    Serial,
}

public enum NodeStatus
{
    Pending,
    Succeeded,
    Failed,

    /// <summary>A dependency did not succeed.</summary>
    Skipped,
}

public abstract class BatchNode : IThreadPoolWorkItem
{
    private readonly Admitted _admitted;

    private protected BatchNode(ExecutionBatch batch, int index, string name, AccessSet access)
    {
        Batch = batch;
        Index = index;
        Name = name;
        Access = access;
        _admitted = new Admitted(this);
    }

    public string Name { get; }

    public NodeStatus Status { get; internal set; }

    public Exception? Error { get; internal set; }

    internal ExecutionBatch Batch { get; }

    internal int Index { get; }

    internal AccessSet Access { get; }

    internal List<BatchNode> Dependencies { get; } = [];

    internal List<BatchNode> Dependents { get; } = [];

    internal int Remaining { get; set; }

    internal Frame? Frame { get; set; }

    internal IAdmittedWork Work => _admitted;

    void IThreadPoolWorkItem.Execute() => Batch.Execute(this);

    internal abstract void Invoke(SimulationWorld world, Frame frame);

    /// <summary>One per node, so that queuing a node allocates nothing.</summary>
    private sealed class Admitted(BatchNode node) : IAdmittedWork
    {
        public AccessSet Access => node.Access;

        public string Name => node.Name;

        public Frame? Frame
        {
            set => node.Frame = value;
        }

        public void Execute() => node.Batch.Execute(node);
    }
}

public sealed class BatchNode<TArgs, TResult> : BatchNode
{
    private readonly Operation<TArgs, TResult> _operation;

    internal BatchNode(ExecutionBatch batch, int index, Operation<TArgs, TResult> operation, TArgs args)
        : base(batch, index, operation.Name, operation.Access)
    {
        _operation = operation;
        Args = args;
    }

    /// <summary>May be changed between runs.</summary>
    public TArgs Args { get; set; }

    /// <summary>Set when the node succeeded in the latest run.</summary>
    public TResult? Result { get; private set; }

    internal override void Invoke(SimulationWorld world, Frame frame)
    {
        Result = default;
        Result = world.RunAdmitted(frame, _operation, Args);
    }
}

public readonly record struct BatchResult
{
    private readonly ExecutionBatch _batch;

    internal BatchResult(ExecutionBatch batch, int succeeded, int failed, int skipped)
    {
        _batch = batch;
        Succeeded = succeeded;
        Failed = failed;
        Skipped = skipped;
    }

    public int Succeeded { get; }

    public int Failed { get; }

    public int Skipped { get; }

    public void ThrowIfFailed()
    {
        if (Failed > 0)
        {
            throw new AggregateException(_batch.Nodes.Where(n => n.Error is not null).Select(n => n.Error!));
        }
    }
}

/// <summary>
/// A reusable set of operations with explicit order edges. Nodes without an edge between them are
/// independent in meaning: they overlap when their access allows and are serialized, in either order,
/// when it does not.
/// </summary>
public sealed class ExecutionBatch : IDisposable
{
    private readonly List<BatchNode> _nodes = [];
    private readonly ReadOnlyCollection<BatchNode> _view;
    private readonly Lock _sync = new();
    private readonly ManualResetEventSlim _done = new(false);
    private BatchNode[]? _order;
    private SimulationWorld? _world;
    private ExecutionStamp _stamp;
    private int _outstanding;
    private int _running;

    public ExecutionBatch() => _view = _nodes.AsReadOnly();

    public IReadOnlyList<BatchNode> Nodes => _view;

    public BatchNode<TArgs, TResult> Add<TArgs, TResult>(Operation<TArgs, TResult> operation, TArgs args, params BatchNode[] after)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(after);
        foreach (var dependency in after)
        {
            Owned(dependency);
        }

        ThrowIfRunning();
        var node = new BatchNode<TArgs, TResult>(this, _nodes.Count, operation, args);
        _nodes.Add(node);
        _order = null;
        foreach (var dependency in after)
        {
            Order(dependency, node);
        }

        return node;
    }

    /// <summary><paramref name="after"/> starts only once <paramref name="before"/> succeeded. Cycles fail at run.</summary>
    public void Order(BatchNode before, BatchNode after)
    {
        Owned(before);
        Owned(after);
        ThrowIfRunning();
        before.Dependents.Add(after);
        after.Dependencies.Add(before);
        _order = null;
    }

    public void Dispose() => _done.Dispose();

    internal BatchResult Run(SimulationWorld world, ExecutionStamp stamp, ExecutionMode mode)
    {
        if (Interlocked.Exchange(ref _running, 1) != 0)
        {
            throw new SimulationException("batch.running", "A batch runs once at a time.");
        }

        try
        {
            var order = _order ??= Sort();
            foreach (var node in order)
            {
                world.CheckWorld(node.Access);
            }

            foreach (var node in order)
            {
                node.Status = NodeStatus.Pending;
                node.Error = null;
                node.Remaining = node.Dependencies.Count;
            }

            (_world, _stamp) = (world, stamp);
            if (mode == ExecutionMode.Serial)
            {
                RunSerial(order);
            }
            else if (order.Length > 0)
            {
                _outstanding = order.Length;
                _done.Reset();
                lock (_sync)
                {
                    foreach (var node in _nodes)
                    {
                        if (node.Dependencies.Count == 0)
                        {
                            Submit(node);
                        }
                    }
                }

                _done.Wait();
            }

            int succeeded = 0, failed = 0, skipped = 0;
            foreach (var node in order)
            {
                succeeded += node.Status == NodeStatus.Succeeded ? 1 : 0;
                failed += node.Status == NodeStatus.Failed ? 1 : 0;
                skipped += node.Status == NodeStatus.Skipped ? 1 : 0;
            }

            return new BatchResult(this, succeeded, failed, skipped);
        }
        finally
        {
            Volatile.Write(ref _running, 0);
        }
    }

    internal void Execute(BatchNode node)
    {
        var frame = node.Frame!;
        node.Frame = null;
        Invoke(node, frame);
        lock (_sync)
        {
            Complete(node);
        }
    }

    private void Invoke(BatchNode node, Frame frame)
    {
        try
        {
            node.Invoke(_world!, frame);
            node.Status = NodeStatus.Succeeded;
        }
        catch (Exception exception)
        {
            node.Error = exception;
            node.Status = NodeStatus.Failed;
        }
    }

    private void RunSerial(BatchNode[] order)
    {
        foreach (var node in order)
        {
            if (Blocked(node))
            {
                node.Status = NodeStatus.Skipped;
                continue;
            }

            Invoke(node, _world!.Admit(node.Access, node.Name, _stamp));
        }
    }

    private static bool Blocked(BatchNode node)
    {
        foreach (var dependency in node.Dependencies)
        {
            if (dependency.Status != NodeStatus.Succeeded)
            {
                return true;
            }
        }

        return false;
    }

    private void Submit(BatchNode node) => _world!.Enqueue(node.Work, _stamp);

    private void Complete(BatchNode node)
    {
        foreach (var dependent in node.Dependents)
        {
            if (--dependent.Remaining != 0)
            {
                continue;
            }

            if (Blocked(dependent))
            {
                dependent.Status = NodeStatus.Skipped;
                Complete(dependent);
            }
            else
            {
                Submit(dependent);
            }
        }

        if (--_outstanding == 0)
        {
            _done.Set();
        }
    }

    private BatchNode[] Sort()
    {
        var remaining = _nodes.Select(n => n.Dependencies.Count).ToArray();
        var ready = new SortedSet<int>(Enumerable.Range(0, _nodes.Count).Where(i => remaining[i] == 0));
        var order = new List<BatchNode>(_nodes.Count);
        while (ready.Count > 0)
        {
            var index = ready.Min;
            ready.Remove(index);
            order.Add(_nodes[index]);
            foreach (var dependent in _nodes[index].Dependents)
            {
                if (--remaining[dependent.Index] == 0)
                {
                    ready.Add(dependent.Index);
                }
            }
        }

        return order.Count == _nodes.Count
            ? [.. order]
            : throw new SimulationException("batch.cycle", "The order edges of the batch contain a cycle.");
    }

    private void Owned(BatchNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (!ReferenceEquals(node.Batch, this))
        {
            throw new SimulationException("batch.dependency", $"Node '{node.Name}' belongs to another batch.");
        }
    }

    private void ThrowIfRunning()
    {
        if (Volatile.Read(ref _running) != 0)
        {
            throw new SimulationException("batch.running", "A running batch cannot change.");
        }
    }
}
