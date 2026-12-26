using Engine.Multimedia.Appearance;
using Engine.Multimedia.Assets;

namespace Engine.Multimedia.Tests;

public sealed class TimelineTests
{
    private static SpriteTimeline Timeline(bool loop, double duration, double[] times, params TimelineEvent[] events) =>
        SpriteTimeline.Create(
            times,
            [.. times.Select((t, i) => (double?)((i + 1 < times.Length ? times[i + 1] : duration) - t))],
            events,
            duration,
            loop);

    private static string Occurrences(SpriteTimeline timeline, double previous, double current)
    {
        var result = new List<string>();
        foreach (var e in timeline.EventsBetween(previous, current))
        {
            result.Add(FormattableString.Invariant($"{e.Name}@{e.TimeSeconds:0.###}"));
        }

        return string.Join(' ', result);
    }

    [Test]
    public async Task TheProducersNonuniformScheduleIsSampledByItsTimestamps()
    {
        var reach = Packages.Get("humanoid_overhead").Timeline;

        await Assert.That(reach.Loop).IsFalse();
        await Assert.That(reach.DurationSeconds).IsEqualTo(1.2);
        await Assert.That(reach.FrameCount).IsEqualTo(11);
        await Assert.That(Math.Abs(reach.FrameDurations[9] - 0.075)).IsLessThan(1e-9);
        await Assert.That(reach.FrameDurations[10]).IsEqualTo(0d);
        await Assert.That(reach.FrameAt(-5)).IsEqualTo(0);
        await Assert.That(reach.FrameAt(0.1249)).IsEqualTo(0);
        await Assert.That(reach.FrameAt(0.125)).IsEqualTo(1);
        await Assert.That(reach.FrameAt(1.1999)).IsEqualTo(9);
        await Assert.That(reach.FrameAt(1.2)).IsEqualTo(10);
        await Assert.That(reach.FrameAt(100)).IsEqualTo(10);
        await Assert.That(reach.FrameAtProgress(1)).IsEqualTo(10);
        await Assert.That(reach.FrameAtProgress(0.5)).IsEqualTo(4);
    }

    [Test]
    public async Task ALoopEndpointIsFrameZeroAndAStaticPackageNeverMoves()
    {
        var swing = Packages.Get("layer_body").Timeline;

        await Assert.That(swing.Loop).IsTrue();
        await Assert.That(swing.FrameCount).IsEqualTo(4);
        await Assert.That(swing.FrameAt(0.999)).IsEqualTo(3);
        await Assert.That(swing.FrameAt(1.0)).IsEqualTo(0);
        await Assert.That(swing.FrameAt(7.5)).IsEqualTo(2);
        await Assert.That(swing.FrameAtProgress(1)).IsEqualTo(0);

        var still = Packages.Get("layer_body_still").Timeline;
        await Assert.That(still.IsStatic).IsTrue();
        await Assert.That(still.FrameAt(123)).IsEqualTo(0);
        await Assert.That(still.FrameAtProgress(1)).IsEqualTo(0);
    }

    [Test]
    public async Task PlaybackIsAPureFunctionOfTheSuppliedClock()
    {
        var playback = Playback.Start(now: 10);
        await Assert.That(playback.PositionAt(11.5)).IsEqualTo(1.5);

        playback.Pause(12);
        await Assert.That(playback.PositionAt(500)).IsEqualTo(2d);
        playback.Resume(20);
        await Assert.That(playback.PositionAt(21)).IsEqualTo(3d);
        playback.SetRate(21, 0.5);
        await Assert.That(playback.PositionAt(25)).IsEqualTo(5d);
        playback.Seek(25, 0.25);
        await Assert.That(playback.PositionAt(26)).IsEqualTo(0.75);

        // A long offscreen gap needs no ticks: the position is reconstructed.
        await Assert.That(playback.PositionAt(26 + 2_000_000)).IsEqualTo(1_000_000.75);
        await Assert.That(Assert.Throws<MultimediaException>(() => playback.SetRate(1, -1)).Code).IsEqualTo("playback.rate");
    }

    [Test]
    public async Task EventRangesAreHalfOpenSoAdjacentQueriesNeverRepeatOrLoseOne()
    {
        var loop = Timeline(true, 1, [0, 0.5], new TimelineEvent(0, "start", null), new TimelineEvent(0.5, "middle", null), new TimelineEvent(1, "end", null));

        await Assert.That(Occurrences(loop, SpriteTimeline.BeforeStart, 0)).IsEqualTo("start@0");
        await Assert.That(Occurrences(loop, 0, 0.5)).IsEqualTo("middle@0.5");
        await Assert.That(Occurrences(loop, 0.5, 1)).IsEqualTo("end@1 start@1");
        await Assert.That(Occurrences(loop, 1, 1)).IsEqualTo("");
        await Assert.That(Occurrences(loop, 0.75, 3.5))
            .IsEqualTo("end@1 start@1 middle@1.5 end@2 start@2 middle@2.5 end@3 start@3 middle@3.5");

        // Any partition of a range yields the same occurrences.
        var whole = Occurrences(loop, SpriteTimeline.BeforeStart, 5);
        var parts = new List<string>();
        var previous = SpriteTimeline.BeforeStart;
        for (var step = 1; previous < 5; step++)
        {
            var current = Math.Min(5, step * 0.1);
            parts.Add(Occurrences(loop, previous, current));
            previous = current;
        }

        await Assert.That(string.Join(' ', parts.Where(p => p.Length > 0))).IsEqualTo(whole);

        var once = Timeline(false, 1, [0, 1], new TimelineEvent(1, "done", null));
        await Assert.That(Occurrences(once, 0, 9)).IsEqualTo("done@1");
        await Assert.That(Occurrences(once, 1, 9)).IsEqualTo("");
    }

    [Test]
    public async Task StartingReportsTimeZeroAndSeekingReplaysNothing()
    {
        var package = Packages.Edited("humanoid_overhead", m => m["events"]![0]!["timeSeconds"] = 0);
        var definition = AppearanceDefinition.Prepare("worker", [Wardrobe.One("figure", "worker", package, "reach")]);
        var worker = Wardrobe.Spawn(definition, "w", now: 2);
        int Count(double now)
        {
            var count = 0;
            foreach (var _ in worker.EventsSince(now))
            {
                count++;
            }

            return count;
        }

        await Assert.That(Count(2)).IsEqualTo(1);
        await Assert.That(Count(2)).IsEqualTo(0);
        worker.Seek(3, 0);
        await Assert.That(Count(3.5)).IsEqualTo(0);
        worker.Play(0, 10);
        await Assert.That(Count(10.5)).IsEqualTo(1);
        worker.Play(0, 20, position: 0.5);
        await Assert.That(Count(21)).IsEqualTo(0);
        worker.Play(0, 30);
        worker.SetProgress(1);
        await Assert.That(Count(31)).IsEqualTo(0);
        await Assert.That(worker.FrameAt(31)).IsEqualTo(10);

        var contact = Wardrobe.Spawn(Wardrobe.Single("humanoid_overhead"), "c");
        var seen = new List<double>();
        foreach (var now in new[] { 0.59, 0.6, 0.61, 4 })
        {
            foreach (var e in contact.EventsSince(now))
            {
                seen.Add(e.TimeSeconds);
            }
        }

        await Assert.That(seen.Count).IsEqualTo(1);
        await Assert.That(seen[0]).IsEqualTo(0.6);
    }

    [Test]
    [Arguments("gap")]
    [Arguments("order")]
    [Arguments("terminal")]
    [Arguments("event")]
    [Arguments("static")]
    public async Task InvalidSchedulesAreRejected(string fault)
    {
        var error = Assert.Throws<MultimediaException>(() => Packages.Edited("humanoid_overhead", m =>
        {
            var frames = m["frames"]!.AsArray();
            switch (fault)
            {
                case "gap": frames[2]!["durationSeconds"] = 0.1; break;
                case "order": frames[2]!["timeSeconds"] = 0.125; break;
                case "terminal": m["durationSeconds"] = 1.3; break;
                case "event": m["events"]![0]!["timeSeconds"] = 2; break;
                default: m["durationSeconds"] = null; break;
            }
        }));

        await Assert.That(error.Code).IsEqualTo("asset.timeline");
    }
}
