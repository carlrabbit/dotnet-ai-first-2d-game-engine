using Engine.Navigation;
using Engine.Navigation.Tests;

namespace M069.Scratchpad;

internal sealed record Case(string Name, string Resolver, string Observed);

/// <summary>Small targeted S1 cases, several of them also run on the REAL engine.</summary>
internal static class Focused
{
    public static List<Case> Cases()
    {
        var cases = new List<Case>();
        var open = new RectStructure(3000, 1000, 30);
        foreach (var resolver in Enum.GetValues<ResolverKind>())
        {
            // The analytical following case: 60 cm apart, both 20 cm a tick.
            var follow = new Sim([Walker(0, 160, 500, 1000, 500), Walker(1, 100, 500, 940, 500)], open, resolver);
            follow.Step(0.1);
            cases.Add(new("follow-60cm-one-tick", resolver.ToString(), Poses(follow)));
            var reversed = new Sim([Walker(1, 160, 500, 1000, 500), Walker(0, 100, 500, 940, 500)], open, resolver);
            reversed.Step(0.1);
            cases.Add(new("follow-60cm-one-tick-follower-moves-first", resolver.ToString(), Poses(reversed)));

            // A queue of 32 behind a body that never moves: how far the refusal travels.
            var queue = new List<Agent> { new() { Id = 0, X = 2000, Z = 500, Mover = false } };
            for (var i = 1; i <= 32; i++)
            {
                queue.Add(Walker(i, 2000 - (i * 60), 500, 2900, 500));
            }

            var chain = new Sim(queue, open, resolver);
            chain.Step(0.1);
            cases.Add(new(
                "queue-32-behind-static", resolver.ToString(),
                $"moved={chain.Agents.Count(a => a.Distance > 0)} pairChecks={chain.Counters.PairChecks} " +
                $"restrictions={chain.Counters.Refused}"));

            // Overlap from the start: apart is allowed, closer is not.
            var apart = new Sim([Walker(0, 500, 500, 100, 500), Walker(1, 520, 500, 900, 500)], open, resolver);
            apart.Step(0.1);
            var closer = new Sim([Walker(0, 500, 500, 900, 500), Walker(1, 520, 500, 100, 500)], open, resolver);
            closer.Step(0.1);
            cases.Add(new("initial-overlap", resolver.ToString(), $"separating: {Poses(apart)}; approaching: {Poses(closer)}"));

            // A stationary mover whose policy names others, met by one that ignores them.
            var holder = Walker(0, 500, 500, 500, 500);
            holder.Arrived = true;
            var ignoring = Walker(1, 300, 500, 700, 500);
            ignoring.Filter = 0;
            var mixed = new Sim([holder, ignoring], open, resolver);
            for (var t = 0; t < 25; t++)
            {
                mixed.Step(0.1);
            }

            cases.Add(new("ignoring-mover-meets-wary-stationary", resolver.ToString(), Poses(mixed)));

            // Fractional steps: 1.4 cm a tick on a diagonal for 1000 ticks must not drift.
            var slow = Walker(0, 100, 100, 900, 900);
            slow.Speed = 14;
            var crawl = new Sim([slow], new RectStructure(1000, 1000, 30), resolver);
            for (var t = 0; t < 600; t++)
            {
                crawl.Step(0.1);
            }

            cases.Add(new("slow-diagonal-600-ticks", resolver.ToString(), $"{Poses(crawl)} expected≈(694,694) distance={slow.Distance:0.#}"));

            // A structural prefix at a wall, and no displacement banked while blocked.
            var wall = new RectStructure(1000, 1000, 30, (600, 0, 640, 1000));
            var into = Walker(0, 500, 500, 900, 500);
            var clip = new Sim([into], wall, resolver);
            for (var t = 0; t < 50; t++)
            {
                clip.Step(0.1);
            }

            var stopped = Poses(clip);
            clip.Structure = new RectStructure(1000, 1000, 30);
            clip.Step(0.1);
            cases.Add(new("wall-prefix-then-removed", resolver.ToString(), $"at wall {stopped}; first tick after removal {Poses(clip)}"));
        }

        cases.AddRange(Engine());
        return cases;
    }

    private static IEnumerable<Case> Engine()
    {
        const string resolver = "REAL MovementService";
        var follow = new NavWorld(NavWorld.Square(), policies: [NavWorld.Walk(speed: 200)]);
        var lead = follow.Actor(160, 500, definition: "red");
        var tail = follow.Actor(100, 500, definition: "red");
        follow.Go(tail, follow.At(940, 500));
        follow.Go(lead, follow.At(1000, 500));
        follow.Run(0.1);
        yield return new("follow-60cm-one-tick-follower-created-second", resolver, $"{follow.Position(lead)} {follow.Position(tail)}");

        var second = new NavWorld(NavWorld.Square(), policies: [NavWorld.Walk(speed: 200)]);
        var first = second.Actor(100, 500, definition: "red");
        var ahead = second.Actor(160, 500, definition: "red");
        second.Go(first, second.At(940, 500));
        second.Go(ahead, second.At(1000, 500));
        second.Run(0.1);
        yield return new("follow-60cm-one-tick-follower-moves-first", resolver, $"leader {second.Position(ahead)} follower {second.Position(first)}");

        foreach (var holds in new[] { true, false })
        {
            var world = new NavWorld(
                NavWorld.Square(),
                policies:
                [
                    NavWorld.Walk("wary", speed: 200),
                    NavWorld.Walk("ignoring", speed: 200) with { CollisionCategories = 0 },
                ]);
            var standing = world.Actor(500, 500, definition: "red");
            var passer = world.Actor(300, 500, definition: "red");
            if (holds)
            {
                world.Acquire(standing, "wary");
            }

            world.Go(passer, world.At(700, 500), "ignoring");
            world.Run(2.5);
            yield return new(
                $"ignoring-mover-meets-{(holds ? "wary-holder" : "resting-actor")}", resolver,
                $"passer {world.Position(passer)} standing {world.Position(standing)}");
        }
    }

    private static Agent Walker(int id, int x, int z, int gx, int gz)
    {
        var a = new Agent { Id = id, X = x, Z = z };
        a.Head((gx, gz));
        return a;
    }

    private static string Poses(Sim sim) => string.Join(" ", sim.Agents.Select(a => $"#{a.Id}({a.X},{a.Z})"));
}
