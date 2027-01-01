using BenchmarkDotNet.Attributes;
using Engine.Simulation;

namespace M073.DirtyCapture;

#pragma warning disable CA1822 // BenchmarkDotNet needs instance members.

/// <summary>
/// One mutation of the store, with and without tracking. <c>FirstTouch</c> empties the dirty set in each
/// invocation, so every write pays for its first mark; the emptying is inside the measurement. Without it,
/// all writes are to records that are already dirty.
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class MutationBenchmarks
{
    private EntityFixture _fixture = null!;
    private Selection _selection = null!;

    [Params(100_000, 1_000_000)]
    public int Population { get; set; }

    [Params(0.01, 1.0)]
    public double Proportion { get; set; }

    [Params(Write.Immediate, Write.Atomic, Write.Bulk)]
    public Write Path { get; set; }

    [Params(Tracking.None, Tracking.List, Tracking.Flags)]
    public Tracking Tracking { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _fixture = EntityFixture.Component(32, Population);
        _selection = Selection.Of(Population, Proportion, Pattern.Scattered);
        _fixture.Use(Tracking);
        var before = _fixture.Total();
        _fixture.Mutate(Path, _selection);
        if (_fixture.Total() != before + _selection.Distinct)
        {
            throw new InvalidOperationException("The mutation does not change state.");
        }
    }

    [Benchmark]
    public void AlreadyDirty() => _fixture.Mutate(Path, _selection);

    [Benchmark]
    public void FirstTouch()
    {
        _fixture.Keys?.Clear();
        _fixture.Mutate(Path, _selection);
    }
}

/// <summary>
/// Capture of a given dirty set. The set must be re-established for each invocation, so <c>Remark</c> alone is
/// the baseline and the capture costs the difference.
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class CaptureBenchmarks
{
    private EntityFixture _fixture = null!;
    private Selection _selection = null!;

    [ParamsSource(nameof(Cases))]
    public (int Population, int Payload) Shape { get; set; }

    [Params(0.001, 0.01, 0.1, 1.0)]
    public double Proportion { get; set; }

    [Params(Tracking.List, Tracking.Flags)]
    public Tracking Tracking { get; set; }

    public static IEnumerable<(int, int)> Cases => [(10_000, 32), (100_000, 32), (1_000_000, 32), (100_000, 8), (100_000, 128), (1_000_000, 128)];

    [GlobalSetup]
    public void Setup()
    {
        _fixture = EntityFixture.Component(Shape.Payload, Shape.Population);
        _selection = Selection.Of(Shape.Population, Proportion, Pattern.Scattered);
        _fixture.Use(Tracking);
        RemarkAndCapture();
        if (_fixture.Buffer.Records != _selection.Distinct)
        {
            throw new InvalidOperationException("The capture misses records.");
        }
    }

    [Benchmark(Baseline = true)]
    public void Remark()
    {
        _fixture.Remark(_selection.Keys);
        _fixture.Keys!.Forget(_selection.Keys);
    }

    [Benchmark]
    public void RemarkAndCapture()
    {
        _fixture.Remark(_selection.Keys);
        _fixture.Capture();
    }
}

/// <summary>A sequence step alone, and the step followed by the capture of the sequences it changed.</summary>
[MemoryDiagnoser]
[ShortRunJob]
public class SequenceBenchmarks
{
    private SequenceFixture _fixture = null!;
    private Selection _selection = null!;

    [Params(8, 64, 512)]
    public int Length { get; set; }

    [Params(0.01, 1.0)]
    public double Proportion { get; set; }

    [Params(SequenceWrite.ReplaceOne, SequenceWrite.TruncateAppend)]
    public SequenceWrite Path { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _fixture = new SequenceFixture(10_000, Length);
        _selection = Selection.Of(10_000, Proportion, Pattern.Scattered);
        _fixture.Use(Tracking.List);
        MutateAndCapture();
    }

    [Benchmark(Baseline = true)]
    public void Mutate()
    {
        _fixture.Keys!.Clear();
        _fixture.Mutate(Path, _selection);
    }

    [Benchmark]
    public void MutateAndCapture()
    {
        _fixture.Mutate(Path, _selection);
        _fixture.Capture();
    }
}
