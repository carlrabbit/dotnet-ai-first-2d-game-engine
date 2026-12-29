using System.Text.Json;

namespace Engine.Gameplay.Tests;

public sealed class DiscoveryTests
{
    [Test]
    public async Task TheExportIsDeterministicAndDescribesTheRegisteredOperations()
    {
        var game = new ReferenceGame();
        var json = game.Capabilities.ToJson();
        var other = new ReferenceGame().Capabilities.ToJson();
        using var document = JsonDocument.Parse(game.Capabilities.ToJson("farm.synthesis"));
        var start = document.RootElement.GetProperty("operations").EnumerateArray()
            .Single(o => o.GetProperty("name").GetString() == game.Synthesis.Start.Name);
        var claims = start.GetProperty("access").EnumerateArray()
            .Select(c => (c.GetProperty("store").GetString()!, c.GetProperty("mode").GetString()!))
            .ToArray();
        var declared = game.Synthesis.Start.Access.Claims.Select(c => (c.Store.Name, c.Mode.ToString())).Distinct().Order().ToArray();

        await Assert.That(json).IsEqualTo(other);
        await Assert.That(game.Capabilities.All.Select(c => c.Id).SequenceEqual(
        [
            "farm.restock", "farm.synthesis", "quantity.consume", "quantity.transfer",
            "survival.equipment", "survival.illumination",
        ])).IsTrue();
        await Assert.That(claims.Order().SequenceEqual(declared)).IsTrue();
        await Assert.That(start.GetProperty("arguments").GetString()).IsEqualTo("EntityId");
        await Assert.That(start.GetProperty("result").GetString()).IsEqualTo("CommitResult");
        await Assert.That(game.Capabilities.TryFind("farm.unknown", out _)).IsFalse();
    }

    [Test]
    public async Task EveryNamedTestExists()
    {
        var named = new ReferenceGame().Capabilities.All.SelectMany(c => c.Tests).ToArray();

        var missing = named.Where(name => name.Split('.') is not [var type, var method] ||
            typeof(DiscoveryTests).Assembly.GetType($"Engine.Gameplay.Tests.{type}")?.GetMethod(method) is null);

        await Assert.That(named).IsNotEmpty();
        await Assert.That(missing).IsEmpty();
    }

    [Test]
    [Arguments("write")]
    [Arguments("structure")]
    [Arguments("exclusive")]
    public async Task OnlyReadOnlyOperationsRegisterAsQueries(string access)
    {
        var game = new ReferenceGame();
        var declared = access switch
        {
            "write" => AccessSet.Of(Access.Write(game.Light.Battery)),
            "structure" => AccessSet.Of(Access.Structure(game.Items.Attachments)),
            _ => AccessSet.Exclusive,
        };
        var mutating = Operation.Define<int, bool>("mutating", declared, static (_, _) => true);
        var reading = Operation.Define<int, bool>("reading", AccessSet.Of(Access.Read(game.Light.Battery)), static (_, _) => true);
        var none = Operation.Define<int, bool>("none", AccessSet.None, static (_, _) => true);
        CapabilityCatalog Register(Action<CapabilityBuilder> describe) =>
            CapabilityCatalog.Create(catalog => catalog.Capability("a", "first", describe));

        await Assert.That(() => Register(c => c.Applies(mutating, "always").Command(none, "x"))).Throws<CapabilityException>();
        await Assert.That(() => Register(c => c.Applies(none, "always").Query(mutating, "x"))).Throws<CapabilityException>();
        // The same access is what a command is for, and reads or nothing are fine for a query.
        await Assert.That(Register(c => c.Applies(none, "always").Query(reading, "x").Command(mutating, "y")).All.Count()).IsEqualTo(1);
    }

    [Test]
    [Arguments("twice")]
    [Arguments("missing")]
    [Arguments("self")]
    [Arguments("name")]
    [Arguments("applicability")]
    [Arguments("empty")]
    [Arguments("listed")]
    public async Task AMalformedRegistrationIsRefused(string fault)
    {
        var one = Operation.Define<int, bool>("op", AccessSet.None, static (_, _) => true);
        var two = Operation.Define<int, bool>("op", AccessSet.None, static (_, _) => false);
        var applies = Operation.Define<int, bool>("applies", AccessSet.None, static (_, _) => true);
        void Good(CapabilityBuilder c) => c.Applies(applies, "always").Command(one, "does it");

        void Register(CapabilityCatalog.Registration catalog)
        {
            catalog.Capability("a", "first", Good);
            switch (fault)
            {
                case "twice": catalog.Capability("a", "again", Good); break;
                case "missing": catalog.Capability("b", "second", c => Good(c.Requires("z"))); break;
                case "self": catalog.Capability("b", "second", c => Good(c.Requires("b"))); break;
                case "name": catalog.Capability("b", "second", c => c.Applies(applies, "always").Command(two, "another")); break;
                case "applicability": catalog.Capability("b", "second", c => c.Command(one, "does it")); break;
                case "empty": catalog.Capability("b", "second", c => c.Applies(applies, "always")); break;
                case "listed": catalog.Capability("b", "second", c => c.Applies(applies, "always").Command(one, "x").Query(one, "y")); break;
            }
        }

        await Assert.That(() => CapabilityCatalog.Create(Register)).Throws<CapabilityException>();
    }
}
