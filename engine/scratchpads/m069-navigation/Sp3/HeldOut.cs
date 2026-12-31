using M069.Scratchpad.Sp2;

namespace M069.Scratchpad.Sp3;

using Case = M069.Scratchpad.Sp2.Case;

/// <summary>
/// Layouts and seeds chosen before any SP3 strategy was run or tuned, and left as written. Reported apart from the
/// fixtures used while developing.
/// </summary>
internal static class HeldOut
{
    public static readonly int[] Seeds = [61, 62, 63];

    private static Spec Standing(int x, int z) => new(x, z, x, z) { Kind = ActorKind.Standing };

    /// <summary>Two groups crossing on diagonals.</summary>
    public static Case Diagonals
    {
        get
        {
            var actors = new List<Spec>();
            for (var row = 0; row < 3; row++)
            {
                for (var column = 0; column < 3; column++)
                {
                    int x = 250 + (column * 100), z = 250 + (row * 100);
                    actors.Add(new Spec(x, z, x + 900, z + 900) { Cohort = "down" });
                    actors.Add(new Spec(x, 1600 - z, x + 900, 700 - z + 0) { Cohort = "up" });
                }
            }

            return new Case("held-diagonals", 1600, 1600, 30, [.. actors.Select(a => a with { GoalZ = Math.Clamp(a.GoalZ, 100, 1500) })]);
        }
    }

    /// <summary>A lopsided hook of standing actors around the walker's straight way.</summary>
    public static Case Hook
    {
        get
        {
            var actors = new List<Spec> { new(250, 700, 1350, 760) };
            for (var z = 540; z <= 890; z += 70)
            {
                actors.Add(Standing(760 + ((z - 540) / 10), z));
            }

            for (var x = 690; x >= 410; x -= 70)
            {
                actors.Add(Standing(x, 540));
            }

            actors.Add(Standing(700, 900));
            return new Case("held-hook", 1600, 1600, 30, [.. actors]);
        }
    }

    /// <summary>Two offset blockers that a single tangent does not pass.</summary>
    public static Case Stagger => new("held-stagger", 1600, 1000, 25,
    [
        new(200, 500, 1400, 500), Standing(560, 470), Standing(640, 540), Standing(820, 420), Standing(880, 500),
        Standing(900, 585),
    ]);

    public static Case Door130
    {
        get
        {
            var actors = new List<Spec>();
            for (var k = 0; k < 4; k++)
            {
                actors.Add(new Spec(250, 260 + (k * 160), 950, 260 + (k * 160)) { Cohort = "east" });
                actors.Add(new Spec(120, 340 + (k * 160), 1080, 340 + (k * 160)) { Cohort = "east" });
            }

            return new Case("held-door-130", 1200, 1000, 45, [.. actors]) { Walls = [(540, 0, 590, 435), (540, 565, 590, 1000)] };
        }
    }

    /// <summary>A passage between two walls with somebody standing in it, walked from both ends one after the other.</summary>
    public static Case Passage => new("held-passage", 1600, 1000, 30,
        [new(150, 480, 1450, 480), new(1450, 520, 150, 520) { StartDelay = 6 }, Standing(800, 450)])
    {
        Walls = [(450, 0, 1150, 390), (450, 610, 1150, 1000)],
    };

    public static IEnumerable<Case> Focused => [Diagonals, Hook, Stagger, Door130, Passage];
}
