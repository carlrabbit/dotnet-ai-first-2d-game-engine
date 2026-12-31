using M069.Scratchpad.Sp2;

namespace M069.Scratchpad.Sp3;

using Case = M069.Scratchpad.Sp2.Case;

/// <summary>SP3 development fixtures. The held-out layouts are in HeldOut.</summary>
internal static class Cases3
{
    private static Spec Standing(int x, int z) => new(x, z, x, z) { Kind = ActorKind.Standing };

    /// <summary>Somebody crossing the way stops in it for six seconds and then carries on, by the clock.</summary>
    public static Case StopAndGo => new("stop-and-go", 1000, 1000, 20,
        [new(150, 500, 900, 500), new(500, 320, 500, 850) { Speed = 80, Fixed = true, Cohort = "scripted" }])
    {
        Script = s =>
        {
            if (s.Tick == 20)
            {
                s.World.Clock.Execute(s.World.Movement.Cancel, s.Receipts[1]);
            }
            else if (s.Tick == 80)
            {
                s.Receipts[1] = s.World.Go(s.Ids[1], s.World.At(500, 850), "s0");
            }
        },
    };

    public static Case TwoCrossings => new("two-crossings", 1400, 1000, 15,
    [
        new(150, 500, 1250, 500),
        new(500, 260, 500, 800) { StartDelay = 0.5, Speed = 150, Fixed = true, Cohort = "scripted" },
        new(800, 800, 800, 200) { StartDelay = 2, Speed = 150, Fixed = true, Cohort = "scripted" },
    ]);

    private static Case Irregular(string name, bool mirrored)
    {
        (int X, int Z)[] spots =
        [
            (800, 640), (790, 715), (815, 790), (790, 862), (805, 940), (735, 620), (665, 600), (590, 612), (740, 985),
            (668, 995), (600, 1005), (530, 990), (880, 700),
        ];
        var actors = new List<Spec> { new(300, 800, 1300, mirrored ? 790 : 810) };
        actors.AddRange(spots.Select(p => Standing(p.X, mirrored ? 1600 - p.Z : p.Z)));
        return new Case(name, 1600, 1600, 30, [.. actors]);
    }

    public static Case IrregularTrap => Irregular("u-irregular", false);

    public static Case IrregularTrapMirrored => Irregular("u-irregular-mirrored", true);

    public static Case OffsetGroups => new("offset-groups", 1600, 1000, 25,
    [
        new(150, 500, 1450, 500), Standing(500, 450), Standing(520, 520), Standing(490, 590), Standing(880, 410),
        Standing(900, 480), Standing(870, 550),
    ]);

    /// <summary>A slow actor leaves a stream for another exit; those behind it carry straight on.</summary>
    public static Case Fork => new("fork", 3000, 1000, 18,
    [
        new(600, 500, 1600, 150) { Speed = 120, Fixed = true, Cohort = "scripted" }, new(500, 500, 2400, 500),
        new(420, 500, 2300, 500), new(340, 500, 2200, 500),
    ]);

    /// <summary>A file of walkers behind a slower one, past two standing actors.</summary>
    public static Case Stream => new("stream", 2600, 1000, 25,
    [
        new(600, 500, 2400, 500) { Speed = 120, Fixed = true, Cohort = "scripted" }, new(480, 520, 2250, 520),
        new(380, 470, 2150, 470), new(280, 510, 2050, 510), new(180, 480, 1950, 480), Standing(1300, 600),
        Standing(1600, 400),
    ]);

    public static Case Transverse
    {
        get
        {
            var actors = new List<Spec>();
            for (var k = 0; k < 3; k++)
            {
                actors.Add(new Spec(250, 420 + (k * 80), 1150, 420 + (k * 80)) { Cohort = "east" });
                actors.Add(new Spec(1150, 420 + (k * 80), 250, 420 + (k * 80)) { Cohort = "west" });
            }

            actors.Add(new Spec(700, 100, 700, 900) { Cohort = "across" });
            return new Case("transverse", 1400, 1000, 20, [.. actors]);
        }
    }

    public static IEnumerable<Case> Added =>
        [StopAndGo, TwoCrossings, IrregularTrap, IrregularTrapMirrored, OffsetGroups, Fork, Stream, Transverse];

    public static IEnumerable<Case> Focused => [.. Cases.Focused, .. Added];
}
