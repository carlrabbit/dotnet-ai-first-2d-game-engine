global using Engine.Gameplay;

using Engine.Simulation;

namespace Engine.Gameplay.Tests;

/// <summary>The one helper the activity lab of the gameplay tests needs here.</summary>
internal static class Support
{
    public static SimulationDuration Seconds(long seconds) => SimulationDuration.FromSeconds(seconds);
}
