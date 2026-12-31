namespace M069.Scratchpad.Sp2;

/// <summary>The discriminating fixtures. Centimetres; radius 30 and 200 cm/s unless stated.</summary>
internal static class Cases
{
    public static Case Following(int spacing) => new($"follow-{spacing}", 3000, 1000, 12,
        [new(400, 500, 2200, 500), new(400 - spacing, 500, 2200 - spacing, 500), new(400 - (2 * spacing), 500, 2200 - (2 * spacing), 500)]);

    public static Case SlowLeader => new("slow-leader", 3000, 1000, 30,
        [new(500, 500, 2200, 500) { Speed = 80, Cohort = "slow" }, new(400, 500, 2100, 500), new(330, 500, 2000, 500)]);

    public static Case StoppedLeader => new("stopped-leader", 3000, 1000, 10,
        [new(700, 500, 700, 500) { Kind = ActorKind.Holder }, new(340, 500, 1840, 500), new(280, 500, 1780, 500)]);

    public static Case Opposing => new("opposing", 1000, 1000, 15, [new(200, 500, 800, 500), new(800, 500, 200, 500)]);

    public static Case CrossingUnsafe => new("crossing-same-time", 1000, 1000, 10, [new(300, 500, 700, 500), new(500, 300, 500, 700)]);

    public static Case CrossingSafe => new("crossing-shifted", 1000, 1000, 10, [new(300, 500, 700, 500), new(500, 100, 500, 700)]);

    /// <summary>A slow actor crossing the path just ahead of a walker.</summary>
    public static Case MovingObstruction => new("moving-obstruction", 1000, 1000, 15,
        [new(200, 500, 800, 500), new(500, 350, 500, 650) { Speed = 40, Cohort = "slow" }]);

    public static Case Blocker(string name, ActorKind kind, double? remove, bool hard = true) => new($"blocker-{name}", 1000, 1000, 20,
        [new(100, 500, 900, 500) { Hard = hard }, new(500, 500, 500, 500) { Kind = kind, RemoveAt = remove }]);

    public static Case Door(int aperture, bool twoWay)
    {
        var actors = new List<Spec>();
        foreach (var x in new[] { 150, 350 })
        {
            for (var k = 0; k < 4; k++)
            {
                var z = 200 + (k * 200);
                actors.Add(new Spec(x, z, 1200 - x, z) { Cohort = "east" });
                if (twoWay)
                {
                    actors.Add(new Spec(1200 - x, z, x, z) { Cohort = "west" });
                }
            }
        }

        return new Case($"door-{aperture}-{(twoWay ? "two" : "one")}-way", 1200, 1000, 45, [.. actors])
        {
            Walls = [(580, 0, 620, 500 - (aperture / 2)), (580, 500 + (aperture / 2), 620, 1000)],
        };
    }

    public static Case Overtaking => new("overtaking", 3000, 1000, 20,
    [
        new(500, 500, 2500, 500) { Speed = 70, Radius = 45, Cohort = "slow-large" },
        new(200, 500, 2800, 500) { Speed = 250, Radius = 25, Cohort = "fast-small" },
        new(130, 510, 2700, 510) { Speed = 160, Cohort = "medium" },
    ]);

    public static Case GroupCrossing
    {
        get
        {
            var actors = new List<Spec>();
            for (var row = 0; row < 4; row++)
            {
                for (var column = 0; column < 4; column++)
                {
                    int a = 200 + (column * 90), b = 665 + (row * 90);
                    actors.Add(new Spec(a, b, a + 1200, b) { Cohort = "east" });
                    actors.Add(new Spec(b, a, b, a + 1200) { Cohort = "south" });
                }
            }

            return new Case("group-crossing", 1800, 1800, 30, [.. actors]);
        }
    }

    /// <summary>Standing actors in a U open towards the start: the way out is back and round.</summary>
    public static Case Trap
    {
        get
        {
            var actors = new List<Spec> { new(300, 800, 1300, 800) };
            for (var z = 590; z <= 1010; z += 70)
            {
                actors.Add(new Spec(800, z, 800, z) { Kind = ActorKind.Standing });
            }

            for (var x = 730; x >= 520; x -= 70)
            {
                actors.Add(new Spec(x, 590, x, 590) { Kind = ActorKind.Standing });
                actors.Add(new Spec(x, 1010, x, 1010) { Kind = ActorKind.Standing });
            }

            return new Case("u-trap", 1600, 1600, 30, [.. actors]);
        }
    }

    /// <summary>A cluster across the line, with free ground on both sides.</summary>
    public static Case Cluster
    {
        get
        {
            var actors = new List<Spec> { new(200, 800, 1400, 800) };
            (int X, int Z)[] spots = [(700, 800), (760, 740), (760, 865), (830, 800), (700, 680), (710, 930), (850, 690), (860, 920)];
            actors.AddRange(spots.Select(p => new Spec(p.X, p.Z, p.X, p.Z) { Kind = ActorKind.Standing }));
            return new Case("cluster", 1600, 1600, 25, [.. actors]);
        }
    }

    /// <summary>Somebody stands on the goal.</summary>
    public static Case OccupiedGoal => new("occupied-goal", 1000, 1000, 10,
        [new(200, 500, 800, 500), new(800, 500, 800, 500) { Kind = ActorKind.Holder }]);

    /// <summary>A wall with one way round, and a standing actor in it.</summary>
    public static Case WallCorner => new("wall-corner", 1200, 1000, 25,
        [new(200, 300, 1000, 300), new(620, 760, 620, 760) { Kind = ActorKind.Standing }])
    {
        Walls = [(580, 0, 620, 700)],
    };

    /// <summary>Through a connection, past a standing actor before it.</summary>
    public static Case Stairs => new("connection", 1200, 1000, 15,
        [new(200, 500, 1000, 500) { GoalContext = "upper" }, new(200, 650, 1000, 650) { GoalContext = "upper" }])
    {
        Stairs = (600, 500),
    };

    public static IEnumerable<Case> Focused =>
    [
        Following(60), Following(75), SlowLeader, StoppedLeader, Opposing, CrossingUnsafe, CrossingSafe, MovingObstruction,
        Blocker("permanent", ActorKind.Holder, null), Blocker("removed", ActorKind.Holder, 6), Blocker("standing", ActorKind.Standing, null),
        Blocker("passive", ActorKind.Passive, null), Blocker("one-sided", ActorKind.Holder, null, hard: false),
        Door(90, false), Door(90, true), Door(180, false), Door(180, true), Overtaking, GroupCrossing, Trap, Cluster, OccupiedGoal,
        WallCorner, Stairs,
    ];
}
