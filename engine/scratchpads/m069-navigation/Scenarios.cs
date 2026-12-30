namespace M069.Scratchpad;

/// <summary>E01 to E05 and the focused S1 cases. Coordinates in centimetres, radius 30, 200 cm/s unless stated.</summary>
internal static class Scenarios
{
    public static readonly Scenario Following = new("E01-following", new Room(3000, 1000), 5,
        new Body(400, 500, 1900, 500), new Body(340, 500, 1840, 500), new Body(280, 500, 1780, 500));

    public static readonly Scenario FollowingStoppedLeader = new("E01-stopped-leader", new Room(3000, 1000), 5,
        new Body(400, 500, 400, 500) { Kind = BodyKind.Holder }, new Body(340, 500, 1840, 500), new Body(280, 500, 1780, 500));

    public static readonly Scenario FollowingDelayed = new("E01-delayed-follower", new Room(3000, 1000), 10,
        new Body(400, 500, 1900, 500), new Body(340, 500, 1840, 500) { StartDelay = 1 }, new Body(280, 500, 1780, 500));

    public static readonly Scenario Opposing = new("E02-opposing", new Room(1000, 1000), 20,
        new Body(200, 500, 800, 500), new Body(800, 500, 200, 500));

    public static readonly Scenario CrossingSame = new("E03-crossing-same-time", new Room(1000, 1000), 10,
        new Body(300, 500, 700, 500), new Body(500, 300, 500, 700));

    public static readonly Scenario CrossingShifted = new("E03-crossing-shifted", new Room(1000, 1000), 10,
        new Body(300, 500, 700, 500), new Body(500, 100, 500, 700));

    public static readonly Scenario CrossingFast = new("E03-crossing-fast", new Room(1000, 1000), 1,
        new Body(300, 500, 700, 500) { Speed = 4000 }, new Body(500, 300, 500, 700) { Speed = 4000 });

    public static readonly Scenario CrossingFastShifted = new("E03-crossing-fast-distinct-times", new Room(1000, 1000), 1,
        new Body(300, 500, 700, 500) { Speed = 4000 }, new Body(500, 100, 500, 700) { Speed = 4000 });

    public static readonly Scenario Door90 = Doorway(90);

    public static readonly Scenario Door180 = Doorway(180);

    public static readonly Scenario Door90OneWay = OneWay(Door90);

    public static readonly Scenario Door180OneWay = OneWay(Door180);

    public static readonly Scenario BlockerHolder = Blocker("circle", BodyKind.Holder, 10);

    public static readonly Scenario BlockerResting = Blocker("mask", BodyKind.Resting, 10);

    public static readonly Scenario BlockerPermanent = Blocker("permanent", BodyKind.Holder, null);

    public static IEnumerable<Scenario> All =>
    [
        Following, FollowingStoppedLeader, FollowingDelayed, Opposing, CrossingSame, CrossingShifted, CrossingFast,
        CrossingFastShifted, Door90, Door180, Door90OneWay, Door180OneWay, BlockerHolder, BlockerResting, BlockerPermanent,
    ];

    private static Scenario Doorway(int aperture)
    {
        // Eight a side, each to the mirrored place on the far side of a wall with one gap.
        var bodies = new List<Body>();
        foreach (var x in new[] { 150, 350 })
        {
            for (var k = 0; k < 4; k++)
            {
                var z = 200 + (k * 200);
                bodies.Add(new Body(x, z, 1200 - x, z));
                bodies.Add(new Body(1200 - x, z, x, z));
            }
        }

        var room = new Room(1200, 1000, (580, 0, 620, 500 - (aperture / 2)), (580, 500 + (aperture / 2), 620, 1000));
        return new Scenario($"E04-doorway-{aperture}", room, 60, [.. bodies]);
    }

    private static Scenario OneWay(Scenario both) => both with
    {
        Name = both.Name + "-one-way",
        Bodies = [.. both.Bodies.Where(b => b.X < 600)],
    };

    private static Scenario Blocker(string name, BodyKind kind, double? remove) => new($"E05-blocker-{name}", new Room(1000, 1000), 30,
        new Body(100, 500, 900, 500), new Body(500, 500, 500, 500) { Kind = kind, RemoveAt = remove });
}
