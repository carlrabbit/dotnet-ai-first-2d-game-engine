using System.Text.Json;
using Engine.Navigation;

namespace M069.Scratchpad.Sp3;

/// <summary>Hand solvable checks of the contact time, the half plane solver and the oracle itself.</summary>
internal static class Verify
{
    public static int Run(string output)
    {
        Directory.CreateDirectory(output);
        var lines = new List<string>();
        var failed = 0;
        var inf = double.PositiveInfinity;

        // Contact time: two radius 30 circles, 200 apart, closing at 100.
        Check("head on contact at 1.4 s", Near(Motion.TimeToContact(200, 0, 100, 0, 60), 1.4));
        Check("receding never meets", Motion.TimeToContact(200, 0, -100, 0, 60) == inf);
        Check("still relative velocity never meets", Motion.TimeToContact(200, 0, 0, 0, 60) == inf);
        Check("a wide pass never meets", Motion.TimeToContact(200, 100, 100, 0, 60) == inf);
        Check("a grazing pass is no contact", Motion.TimeToContact(200, 60, 100, 0, 60) == inf);
        Check("overlapping and closing is now", Motion.TimeToContact(40, 0, 10, 0, 60) == 0);
        Check("overlapping and parting is never", Motion.TimeToContact(40, 0, -10, 0, 60) == inf);

        var spare = new List<Plane>();
        Check("no constraint keeps the preferred velocity", Solved([], 200, 120, 50, true, 120, 50));
        Check("preferred is clamped to the speed disc", Solved([], 100, 300, 0, true, 100, 0));

        // Admissible side is the left of the direction: direction +z at x=50 admits x<=50.
        Check("one plane projects onto it", Solved([new(50, 0, 0, 1)], 200, 100, 20, true, 50, 20));
        Check("two planes meet in their corner", Solved([new(50, 0, 0, 1), new(0, 10, -1, 0)], 200, 100, 80, true, 50, 10));
        var opposed = new List<Plane> { new(-50, 0, 0, 1), new(50, 0, 0, -1) };
        var feasible = Motion.Solve(opposed, 200, 0, 0, out var x, out var z, spare);
        Check("contradiction is reported", !feasible);
        Check("contradiction splits the excess", Near(opposed[0].Excess(x, z), 50) && Near(opposed[1].Excess(x, z), 50));

        // Two approaching head on get a plane their velocity violates; two departing do not.
        var closing = Motion.Reciprocal(150, 0, 200, 0, -200, 0, 60, 1, 0.1, 0.5, 1);
        Check("closing pair is constrained", closing.Excess(200, 0) > 0);
        var departing = Motion.Reciprocal(150, 0, -200, 0, 200, 0, 60, 1, 0.1, 0.5, 1);
        Check("departing pair is free", departing.Excess(-200, 0) <= 0);

        // Oracle: separation 60.
        Check("oracle: head on crossing through is a hit", Compare(Line(0, 0, 200, 0), Line(200, 0, 0, 0)).Certain > 59);
        Check("oracle: parallel at 70 is clear", Compare(Line(0, 0, 200, 0), Line(0, 70, 200, 70)).Certain <= 0);
        var late = Oracle3.Laid([new(100, -100, 0), new(100, 100, 0.05)], 0.05, 0.1);
        Check("oracle: a staggered crossing that meets is a hit", Compare(Line(0, 0, 200, 0), late).Certain > 1);
        var early = Oracle3.Laid([new(150, -200, 0), new(150, -80, 0.02)], 0.02, 0.1);
        Check("oracle: a staggered path that stays away is clear", Compare(Line(0, 0, 200, 0), early).Certain <= 0);
        List<TimedPoint> jump = [new(0, 0, 0), new(0, 0, 0.05), new(200, 0, 0.05), new(200, 0, 0.1)];
        List<TimedPoint> stander = [new(100, 0, 0), new(100, 0, 0.1)];
        Check("oracle: a jump through a standing actor is a hit", Oracle3.Compare(jump, stander, 60).Certain > 59);
        List<TimedPoint> clear = [new(100, 90, 0), new(100, 90, 0.1)];
        Check("oracle: a jump past a clear actor is clear", Oracle3.Compare(jump, clear, 60).Certain <= 0);
        List<TimedPoint> other = [new(100, -200, 0), new(100, -200, 0.05), new(100, 200, 0.05), new(100, 200, 0.1)];
        var both = Oracle3.Compare(jump, other, 60);
        Check("oracle: two jumps at one instant are ambiguous, not certain", both.Ambiguous > 59 && both.Certain <= 0);
        var over = Oracle3.Compare([new(0, 0, 0), new(-20, 0, 0.1)], [new(40, 0, 0), new(40, 0, 0.1)], 60);
        Check("oracle: parting from an overlap is allowed", over.StartedOverlapping && over.Certain <= 0);
        var deeper = Oracle3.Compare([new(0, 0, 0), new(10, 0, 0.1)], [new(40, 0, 0), new(40, 0, 0.1)], 60);
        Check("oracle: deepening an overlap is a hit", deeper.Certain > 9);
        Check("passive: through the square is a hit", Near(Oracle3.Passive(Line(-100, 0, 100, 0), 0, 0, 30), 30));
        Check("passive: 30 beside the face is clear", Oracle3.Passive(Line(-100, 50, 100, 50), 0, 0, 30) <= 1e-9);
        Check("passive: corner is exact", Oracle3.Passive(Line(-100, 41, 100, 41), 0, 0, 30) is > 8.9 and < 9.1);

        File.WriteAllLines(Path.Combine(output, "verify.jsonl"), lines);
        Console.WriteLine($"verify: {lines.Count} checks, {failed} failed");
        return failed == 0 ? 0 : 1;

        static bool Near(double a, double b) => Math.Abs(a - b) < 1e-6;

        static List<TimedPoint> Line(double x0, double z0, double x1, double z1) => [new(x0, z0, 0), new(x1, z1, 0.1)];

        static (double Certain, double Ambiguous, bool StartedOverlapping, long Jumps) Compare(List<TimedPoint> a, List<TimedPoint> b) =>
            Oracle3.Compare(a, b, 60);

        bool Solved(List<Plane> planes, double speed, double px, double pz, bool expected, double ex, double ez) =>
            Motion.Solve(planes, speed, px, pz, out var vx, out var vz, spare) == expected && Near(vx, ex) && Near(vz, ez);

        void Check(string name, bool passed)
        {
            lines.Add(JsonSerializer.Serialize(new { check = name, passed }));
            if (!passed)
            {
                failed++;
                Console.WriteLine($"FAIL {name}");
            }
        }
    }
}
