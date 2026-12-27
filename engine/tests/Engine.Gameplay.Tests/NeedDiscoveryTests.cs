using System.Text.Json;

namespace Engine.Gameplay.Tests;

public sealed class NeedDiscoveryTests
{
    [Test]
    public async Task TheNeedsExportIsDeterministicAndNamesTheRegisteredOperations()
    {
        var world = new NeedsWorld();
        var json = world.Capabilities.ToJson();
        using var document = JsonDocument.Parse(world.Capabilities.ToJson("need.social"));
        var operations = document.RootElement.GetProperty("operations").EnumerateArray().Select(o => o.GetProperty("name").GetString()).ToArray();
        var social = world.Social;
        string[] registered =
        [
            social.Applicable.Name, social.Attach.Name, social.Change.Name, social.Detach.Name, social.Estimate.Name, social.Hold.Name,
            social.Predict.Name, social.Read.Name, social.Rebase.Name, social.Release.Name, social.Satisfy.Name,
        ];

        await Assert.That(json).IsEqualTo(new NeedsWorld().Capabilities.ToJson());
        await Assert.That(world.Capabilities.All.Select(c => c.Id).SequenceEqual(
            ["company.meet", "meal.eat", "need.exercise", "need.hunger", "need.social"])).IsTrue();
        await Assert.That(operations.Order(StringComparer.Ordinal).SequenceEqual(registered.Order(StringComparer.Ordinal))).IsTrue();
        await Assert.That(json).Contains("unit: percent of loneliness");
        await Assert.That(json).Contains("deprivation bounds: 0..100");
        await Assert.That(world.Runtime.Describe().ToJson()).IsEqualTo(new NeedsWorld().Runtime.Describe().ToJson());
    }

    [Test]
    public async Task EveryNamedTestExists()
    {
        var named = new NeedsWorld().Capabilities.All.SelectMany(c => c.Tests).ToArray();

        var missing = named.Where(name => name.Split('.') is not [var type, var method] ||
            typeof(NeedDiscoveryTests).Assembly.GetType($"Engine.Gameplay.Tests.{type}")?.GetMethod(method) is null);

        await Assert.That(named).IsNotEmpty();
        await Assert.That(missing).IsEmpty();
    }
}
