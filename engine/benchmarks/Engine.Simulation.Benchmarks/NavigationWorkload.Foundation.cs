using Engine.Navigation;

namespace Engine.Simulation.Benchmarks;

internal sealed partial class NavigationWorkload
{
    /// <summary>One actor under movement control, with nothing requested yet.</summary>
    public MovementReceipt Mover(int x, int z)
    {
        var actor = Clock.Setup(context =>
        {
            var id = context.CreateEntity();
            context.Write(_bodies).Add(id, new SpatialBody(new WorldPosition(x, 0, z), default, _catalog.Id("person")));
            context.Write(Navigation.Members).Add(id, Navigation.Actor(Ground));
            context.Write(Movement.Interactions).Add(id, Movement.Interaction(Radius, "ground"));
            return id;
        });
        Clock.Execute(Movement.Acquire, new MovementAcquire(actor, 0));
        return Clock.Execute(Movement.Current, actor);
    }

    /// <summary>A new destination for a controlled actor.</summary>
    public MovementReceipt Send(MovementReceipt receipt, int x, int z)
    {
        Clock.Execute(Movement.Destination, new MoveDestination(receipt, At(x, z)));
        return Clock.Execute(Movement.Current, receipt.Actor);
    }
}
