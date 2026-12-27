using Engine.Navigation;

namespace Engine.Simulation.Benchmarks;

/// <summary>Searches under caller owned demand.</summary>
internal sealed partial class NavigationWorkload
{
    public NavigationDemand? Demand { get; private set; }

    public NavigationDemand Hold() => Demand = Navigation.CreateDemand();

    private RouteStatus FindCore(SimContext context, int profile, NavPoint from, NavPoint to, NavigationQuery query) =>
        Navigation.Find(context, profile, from, to, query, Demand);
}
