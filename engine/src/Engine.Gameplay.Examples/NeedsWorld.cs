using Engine.Gameplay.Activities;
using Engine.Gameplay.Needs;
using Engine.Simulation;

namespace Engine.Gameplay.Examples;

/// <summary>Eat from a pantry, which may be the diner.</summary>
public readonly record struct Meal(EntityId Diner, EntityId Pantry, long Grams);

public readonly record struct Meeting(EntityId First, EntityId Second, double Relief);

/// <summary>Exercise in separate rounds, each earning its own satisfaction.</summary>
public readonly record struct TrainJob(double Relief, SimulationDuration Round, int Rounds);

/// <summary>Stay with a friend, meeting once per segment.</summary>
public readonly record struct VisitJob(EntityId Friend, double Relief, SimulationDuration Segment, int Segments);

public static class SocialRejection
{
    public const string Alone = "social.alone";
}

/// <summary>
/// Hunger, exercise and social need in one coordinated world, with the composed commands and two activities.
/// Hunger is satisfied by consuming a quantity, exercise by timed rounds, social need by a meeting that
/// commits for both or neither.
/// </summary>
public sealed class NeedsWorld : IPersistentGame
{
    public const double NutritionPerGram = 0.2;

    /// <summary>The owner token of the visit activity's temporary condition.</summary>
    public const long VisitOwner = 1;

    /// <summary>Loneliness progresses at this scale during a visit.</summary>
    public const double VisitCompany = 0.25;

    public const double BaseLoneliness = 0.001;
    public const double LonelinessAcceleration = 0.000_000_1;

    public NeedsWorld()
    {
        Resources = new DefinitionCatalog<ResourceDefinition>([new("food", "g")]);
        Appetites = new DefinitionCatalog<AppetiteDefinition>(
            [new("steady", 0.003, 1), new("ravenous", 0.008, 2)],
            HungerNeed.Validate);

        var world = new SimulationWorld();
        Clock = world.Coordinate();
        Runtime = new ActivityRuntime(Clock);
        var leisure = Runtime.AddGroup("leisure");

        Hunger = new(world, new HungerNeed(Appetites));
        Exercise = new(world, new ExerciseNeed());
        Social = new(world, new SocialNeed(BaseLoneliness, LonelinessAcceleration));
        Food = Reservoir.Register(world, "pantry.food");

        ConsumeFood = Quantities.Consume("food.consume", Food);
        Eat = Composed.Atomic<Meal>("meal.eat", AccessSet.Union(ConsumeFood.Access, Hunger.Satisfy.Access), EatBody);
        Meet = Composed.Atomic<Meeting>("company.meet", Social.Satisfy.Access, MeetBody);
        var countDown = Operation.Define<int, int>("needs.count-down", AccessSet.None, static (_, left) => left - 1);

        // Exertion is not a temporary condition: each round is earned or not, so suspension leaves nothing behind.
        var train = Activity.Define<TrainJob>("needs.train", activity => activity
            .While(static job => job.Rounds > 0, round => round
                .Wait(static (_, job) => job.Round, cue: "workout.round")
                .Command(Exercise.Satisfy, static (actor, job) => new NeedSatisfaction<Workout>(actor, new Workout(job.Relief)))
                .Query(countDown, static (_, job) => job.Rounds, static (job, left) => job with { Rounds = left })));

        // Being with someone is an ongoing commitment, not exertion: the condition stays while suspended, as a
        // claimed work position would, and ends when the visit ends, fails or is cancelled.
        var visit = Activity.Define<VisitJob>("needs.visit", activity => activity
            .Holding(
                Social.Hold,
                static (actor, _) => new NeedHoldRequest<Company>(actor, VisitOwner, new Company(VisitCompany)),
                Social.Release,
                static (actor, _) => new NeedRelease(actor, VisitOwner),
                stay => stay.While(static job => job.Segments > 0, segment => segment
                    .Wait(static (_, job) => job.Segment, cue: "visit.moment")
                    .Command(Meet, static (actor, job) => new Meeting(actor, job.Friend, job.Relief))
                    .Query(countDown, static (_, job) => job.Segments, static (job, left) => job with { Segments = left }))));

        Train = leisure.Add(train);
        Visit = leisure.Add(visit);
        Runtime.Seal();

        Capabilities = CapabilityCatalog.Create(catalog =>
        {
            Hunger.Describe(catalog);
            Exercise.Describe(catalog);
            Social.Describe(catalog);
            catalog
                .Capability("meal.eat", "Satisfy hunger by consuming food.", capability => capability
                    .Applies(Hunger.Applicable, "The diner has the hunger need.")
                    .Requires("need.hunger")
                    .Configured("food resource in grams", $"nutrition per gram: {NutritionPerGram.ToString(System.Globalization.CultureInfo.InvariantCulture)}")
                    .Guarantees("Food is consumed and hunger satisfied together, or neither.")
                    .Command(Eat, "Consume food and apply its nutrition.", QuantityRejection.Missing, QuantityRejection.Insufficient, QuantityRejection.Incompatible, QuantityRejection.Negative, NeedRejection.Missing, NeedRejection.Input)
                    .Example("clock.Execute(needs.Eat, new Meal(diner, pantry, 100))")
                    .TestedBy("NeedSatisfactionTests.EatingConsumesFoodAndSatisfiesTogetherOrNotAtAll"))
                .Capability("company.meet", "Two characters satisfy their social need together.", capability => capability
                    .Applies(Social.Applicable, "The entity has the social need.")
                    .Requires("need.social")
                    .Guarantees("Both are satisfied in one commit, or neither.")
                    .Command(Meet, "Meet another character.", SocialRejection.Alone, NeedRejection.Subject, NeedRejection.Missing, NeedRejection.Input)
                    .Example("clock.Execute(needs.Meet, new Meeting(first, second, 30))")
                    .TestedBy("NeedSatisfactionTests.ASecondParticipantRefusalRollsBackTheFirst"));
        });
    }

    public SimulationCoordinator Clock { get; }

    public ActivityRuntime Runtime { get; }

    public DefinitionCatalog<ResourceDefinition> Resources { get; }

    public DefinitionCatalog<AppetiteDefinition> Appetites { get; }

    public Need<HungerState, HungerPace, Nutrition> Hunger { get; }

    public Need<ExerciseState, Restlessness, Workout> Exercise { get; }

    public Need<SocialState, Company, Contact> Social { get; }

    public ComponentStore<Reservoir> Food { get; }

    public Operation<QuantityChange, CommitResult> ConsumeFood { get; }

    public Operation<Meal, CommitResult> Eat { get; }

    public Operation<Meeting, CommitResult> Meet { get; }

    public Activity<TrainJob> Train { get; }

    public Activity<VisitJob> Visit { get; }

    public CapabilityCatalog Capabilities { get; }

    public void Declare(SaveDeclaration save)
    {
        ArgumentNullException.ThrowIfNull(save);
        save.Definitions("resources", Resources);
        save.Definitions("appetites", Appetites);
        Runtime.Declare(save);
        Hunger.Declare(save);
        Exercise.Declare(save);
        Social.Declare(save);
        save.Saved(Food);
    }

    public void AfterLoad(SimContext context)
    {
    }

    /// <summary>A character with whichever needs are given, all starting now.</summary>
    /// <param name="hunger">Initial hunger, or none.</param>
    /// <param name="exercise">Initial restlessness, or none.</param>
    /// <param name="social">Initial loneliness, or none.</param>
    /// <param name="food">Food carried.</param>
    public EntityId SpawnCharacter(double? hunger = 0, double? exercise = 0, double? social = 0, long food = 0) => Clock.Setup(context =>
    {
        var now = context.Now;
        var id = context.CreateEntity();
        if (hunger is { } h)
        {
            context.Write(Hunger.Store).Add(id, new HungerState(Appetites.IdOf("steady"), h, 1, now));
        }

        if (exercise is { } e)
        {
            context.Write(Exercise.Store).Add(id, new ExerciseState(e, 0.000_05, now, 1));
        }

        if (social is { } s)
        {
            context.Write(Social.Store).Add(id, new SocialState(s, now, now, 1));
        }

        context.Write(Food).Add(id, new Reservoir(Resources.IdOf("food"), food, long.MaxValue));
        return id;
    });

    private Decision EatBody(SimContext context, Meal meal)
    {
        var eaten = ConsumeFood.Invoke(context, new QuantityChange(meal.Pantry, Resources.IdOf("food"), meal.Grams));
        if (!eaten.Succeeded())
        {
            return Decision.Reject(eaten.Reason!);
        }

        var satisfied = Hunger.Satisfy.Invoke(
            context,
            new NeedSatisfaction<Nutrition>(meal.Diner, new Nutrition(meal.Grams * NutritionPerGram)));
        return satisfied.Succeeded() ? Decision.Commit : Decision.Reject(satisfied.Reason!);
    }

    private Decision MeetBody(SimContext context, Meeting meeting)
    {
        if (meeting.First == meeting.Second)
        {
            return Decision.Reject(SocialRejection.Alone);
        }

        var first = Social.Satisfy.Invoke(context, new NeedSatisfaction<Contact>(meeting.First, new Contact(meeting.Relief)));
        if (!first.Succeeded())
        {
            return Decision.Reject(first.Reason!);
        }

        var second = Social.Satisfy.Invoke(context, new NeedSatisfaction<Contact>(meeting.Second, new Contact(meeting.Relief)));
        return second.Succeeded() ? Decision.Commit : Decision.Reject(second.Reason!);
    }
}
