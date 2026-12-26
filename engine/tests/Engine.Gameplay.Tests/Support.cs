global using Engine.Gameplay;
global using Engine.Gameplay.Examples;
global using Engine.Simulation;

namespace Engine.Gameplay.Tests;

internal static class Support
{
    public static SimulationDuration Seconds(long seconds) => SimulationDuration.FromSeconds(seconds);

    /// <summary>Reads or edits state under exclusive access, as a test probe or a trusted low level write.</summary>
    public static T Probe<T>(this ReferenceGame game, SetupBody<T> body) => game.Clock.Setup(body);

    public static Synthesizer Machine(this ReferenceGame game, EntityId id) =>
        game.Probe(c => c.Read(game.Synthesis.Synthesizers).Get(id));

    public static (long Energy, long Material, long Product) Stock(this ReferenceGame game, EntityId id) =>
        game.Probe(c => (
            c.Read(game.Synthesis.Energy).Get(id).Amount,
            c.Read(game.Synthesis.Material).Get(id).Amount,
            c.Read(game.Synthesis.Product).Get(id).Amount));

    public static CommitResult Execute<TArgs>(this ReferenceGame game, Operation<TArgs, CommitResult> operation, TArgs args) =>
        game.Clock.Execute(operation, args);
}
