using static Engine.Gameplay.Tests.Support;

namespace Engine.Gameplay.Tests;

public sealed class LightTests
{
    private static (long Charge, bool On) State(ReferenceGame game, EntityId torch) =>
        game.Probe(c => (c.Read(game.Light.Battery).Get(torch).Amount, c.Read(game.Light.Flashlights).Get(torch).On));

    [Test]
    public async Task ItemStateStaysOnTheItem()
    {
        var game = new ReferenceGame();
        var light = game.Light;
        var torch = game.SpawnTorch(100);
        var spare = game.SpawnTorch(100);
        var ann = game.SpawnCharacter();
        var bo = game.SpawnCharacter();
        bool Lit(EntityId who) => game.Clock.Execute(light.Illuminating, who);

        var bare = Lit(ann);
        var equip = game.Execute(light.EquipLight, new Equip(ann, torch));
        var refusals = new[]
        {
            game.Execute(light.EquipLight, new Equip(ann, spare)).Reason,
            game.Execute(light.EquipLight, new Equip(bo, torch)).Reason,
            game.Execute(light.EquipLight, new Equip(bo, ann)).Reason,
            game.Execute(light.Switch, new SwitchLight(bo, true)).Reason,
        };
        var equippable = (game.Clock.Execute(light.Equippable, new Equip(ann, spare)), game.Clock.Execute(light.Equippable, new Equip(bo, ann)));
        var held = Lit(ann);
        game.Execute(light.Switch, new SwitchLight(ann, true));
        var on = Lit(ann);
        game.Clock.AdvanceBy(Seconds(3));
        var removed = game.Execute(light.Unequip, ann);
        var put = State(game, torch);
        var again = game.Execute(light.Unequip, ann).Reason;
        game.Execute(light.EquipLight, new Equip(bo, torch));
        game.Execute(light.Switch, new SwitchLight(bo, true));
        var copied = game.Probe(c => (c.Read(light.Battery).Has(bo), c.Read(light.Flashlights).Has(bo)));

        await Assert.That((bare, equip.IsCommitted, held, on, removed.IsCommitted)).IsEqualTo((false, true, false, true, true));
        await Assert.That(refusals.SequenceEqual(
            [LightRejection.Occupied, LightRejection.HeldElsewhere, LightRejection.NotALight, LightRejection.Nothing])).IsTrue();
        await Assert.That(equippable).IsEqualTo((true, false));
        await Assert.That((put, again)).IsEqualTo(((94L, false), LightRejection.Nothing));
        await Assert.That((Lit(ann), Lit(bo), State(game, torch).Charge)).IsEqualTo((false, true, 94L));
        await Assert.That(copied).IsEqualTo((false, false));
    }

    [Test]
    public async Task ApplicabilityIsStructuralAndIlluminationIsCurrent()
    {
        var game = new ReferenceGame();
        var light = game.Light;
        var torch = game.SpawnTorch(2);
        var holder = game.SpawnCharacter();
        (bool Applicable, bool Lit) Ask() =>
            (game.Clock.Execute(light.IlluminationApplicable, holder), game.Clock.Execute(light.Illuminating, holder));

        var absent = Ask();
        game.Execute(light.EquipLight, new Equip(holder, torch));
        var off = Ask();
        game.Execute(light.Switch, new SwitchLight(holder, true));
        var lit = Ask();
        game.Clock.AdvanceBy(Seconds(1));
        var empty = (State(game, torch), Ask());
        // Trusted low level writes: a battery of another resource, then no item at all.
        game.Probe(c => c.Write(light.Battery).Set(torch, new Reservoir(game.Resources.IdOf("biomass"), 1, 1)));
        var incompatible = Ask();
        game.Probe(c => c.DestroyEntity(torch));
        var stale = Ask();

        await Assert.That((absent, off, lit)).IsEqualTo(((false, false), (true, false), (true, true)));
        await Assert.That(empty).IsEqualTo(((0L, false), (true, false)));
        await Assert.That((incompatible, stale)).IsEqualTo(((false, false), (false, false)));
    }

    [Test]
    public async Task OnlyHeldLightsThatAreOnDrain()
    {
        var game = new ReferenceGame();
        var light = game.Light;
        var torches = new[] { game.SpawnTorch(3), game.SpawnTorch(10), game.SpawnTorch(10), game.SpawnTorch(10) };
        var holders = new[] { game.SpawnCharacter(), game.SpawnCharacter(), game.SpawnCharacter() };
        for (var i = 0; i < 3; i++)
        {
            game.Execute(light.EquipLight, new Equip(holders[i], torches[i]));
        }

        // The second stays off; the fourth is on but in nobody's hand.
        game.Execute(light.Switch, new SwitchLight(holders[0], true));
        game.Execute(light.Switch, new SwitchLight(holders[2], true));
        game.Probe(c => c.Write(light.Flashlights).Set(torches[3], c.Read(light.Flashlights).Get(torches[3]) with { On = true }));

        game.Clock.AdvanceBy(Seconds(2));
        var drained = torches.Select(t => State(game, t)).ToArray();
        var emptied = game.Execute(light.Switch, new SwitchLight(holders[0], true)).Reason;
        // A destroyed item or holder leaves nothing to drain and does not stop the system.
        game.Probe(c => c.DestroyEntity(torches[2]));
        game.Probe(c => c.DestroyEntity(holders[1]));
        var run = game.Clock.AdvanceBy(Seconds(2));
        var lit = game.Clock.Execute(light.Illuminating, holders[2]);
        var freed = game.Execute(light.EquipLight, new Equip(game.SpawnCharacter(), torches[1]));

        await Assert.That(drained.SequenceEqual([(0L, false), (10L, false), (6L, true), (10L, true)])).IsTrue();
        await Assert.That(emptied).IsEqualTo(LightRejection.Empty);
        await Assert.That((run.Dispatched, run.Faulted, lit, freed.IsCommitted)).IsEqualTo((2, 0, false, true));
    }
}
