global using Engine.Gameplay.Needs;

namespace Engine.Gameplay.Tests;

/// <summary>Probes of a needs world and closed forms written independently of the definitions under test.</summary>
internal static class NeedSupport
{
    public const double Tolerance = 1e-9;

    public static SimulationInstant At(long seconds) => new(seconds * 1_000_000);

    public static void Advance(this NeedsWorld world, long seconds) =>
        world.Clock.AdvanceBy(SimulationDuration.FromSeconds(seconds));

    public static HungerState Hungry(this NeedsWorld world, EntityId id) =>
        world.Clock.Setup(c => c.Read(world.Hunger.Store).Get(id));

    public static ExerciseState Restless(this NeedsWorld world, EntityId id) =>
        world.Clock.Setup(c => c.Read(world.Exercise.Store).Get(id));

    public static SocialState Lonely(this NeedsWorld world, EntityId id) =>
        world.Clock.Setup(c => c.Read(world.Social.Store).Get(id));

    public static long FoodOf(this NeedsWorld world, EntityId id) =>
        world.Clock.Setup(c => c.Read(world.Food).Get(id).Amount);

    public static double Hunger(this NeedsWorld world, EntityId id, SimulationInstant? at = null) =>
        world.Clock.Execute(world.Hunger.Read, new NeedQuery(id, at)).Deprivation;

    public static double Restlessness(this NeedsWorld world, EntityId id, SimulationInstant? at = null) =>
        world.Clock.Execute(world.Exercise.Read, new NeedQuery(id, at)).Deprivation;

    public static double Loneliness(this NeedsWorld world, EntityId id, SimulationInstant? at = null) =>
        world.Clock.Execute(world.Social.Read, new NeedQuery(id, at)).Deprivation;

    /// <summary>Loneliness gained between two instants at one company scale, isolated since <paramref name="contact"/>.</summary>
    public static double LonelinessGained(double from, double to, double contact = 0, double company = 1) =>
        company * ((0.001 * (to - from)) + (0.000_000_05 * (((to - contact) * (to - contact)) - ((from - contact) * (from - contact)))));
}
