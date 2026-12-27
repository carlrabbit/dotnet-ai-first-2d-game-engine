using System.Text.Json;

namespace Engine.Simulation.Tests;

public sealed class RelationshipExportTests
{
    private enum Realm : byte
    {
        Field,
        Store,
    }

    /// <summary>No ToString of its own: every value prints as the type name.</summary>
    private readonly struct Opaque(int shard, long serial) : IEquatable<Opaque>
    {
        private readonly int _shard = shard;
        private readonly long _serial = serial;

        public bool Equals(Opaque other) => _shard == other._shard && _serial == other._serial;

        public override bool Equals(object? obj) => obj is Opaque other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(_shard, _serial);
    }

    private readonly record struct Ticket(Realm Realm, ushort Number)
    {
        public override string ToString() => "ticket";
    }

    private readonly record struct Nested(Ticket Ticket, long Serial)
    {
        public override string ToString() => "nested";
    }

    private readonly record struct Owned(EntityId Owner, byte Slot)
    {
        public override string ToString() => "owned";
    }

    [Test]
    public async Task CustomIdentifiersThatPrintAlikeExportTheirTypedFields()
    {
        await Assert.That(new Opaque(1, 2).ToString()).IsEqualTo(new Opaque(3, 4).ToString());

        var exported = Export<Opaque, Nested>((new(1, 2), new(new(Realm.Field, 7), 5)), (new(3, 4), new(new(Realm.Store, 7), 5)));

        await Assert.That(exported).IsEquivalentTo(
        [
            ("""{"_shard":1,"_serial":2}""", """{"Ticket.Realm":"Field","Ticket.Number":7,"Serial":5}"""),
            ("""{"_shard":3,"_serial":4}""", """{"Ticket.Realm":"Store","Ticket.Number":7,"Serial":5}"""),
        ]);
    }

    [Test]
    public async Task PrimitiveAndEntityIdentifiersKeepTheirScalarForm()
    {
        var world = new SimulationWorld();
        var owned = world.RegisterRelationship<int, Owned, int>("owned", EndpointPolicy.Domain, EndpointPolicy.Domain);
        var direct = world.RegisterRelationship<EntityId, long, int>("direct", EndpointPolicy.Live, EndpointPolicy.Domain);
        using var evidence = world.Subscribe(new MutationFilter { Stores = [owned, direct] });
        var entity = world.Setup(context =>
        {
            var created = context.CreateEntity();
            context.Write(owned).Add(-3, new Owned(created, 2), 0);
            context.Write(direct).Add(created, long.MaxValue, 0);
            return created;
        });

        var exported = Endpoints(evidence.Drain());

        await Assert.That(exported).IsEquivalentTo(
        [
            ("-3", $$"""{"Owner":"{{entity}}","Slot":2}"""),
            ($"\"{entity}\"", long.MaxValue.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        ]);
    }

    [Test]
    public async Task UnpairedSurrogateCharactersStayDistinct()
    {
        // As JSON text both would become the replacement character.
        var exported = Export<char, char>(('\uD800', 'a'), ('\uD801', 'a'));

        await Assert.That(exported).IsEquivalentTo([("55296", "\"a\""), ("55297", "\"a\"")]);
    }

    private static (string Source, string Target)[] Export<TSource, TTarget>(params (TSource Source, TTarget Target)[] pairs)
        where TSource : unmanaged, IEquatable<TSource>
        where TTarget : unmanaged, IEquatable<TTarget>
    {
        var world = new SimulationWorld();
        var store = world.RegisterRelationship<TSource, TTarget, int>("links", EndpointPolicy.Domain, EndpointPolicy.Domain);
        using var evidence = world.Subscribe(new MutationFilter());
        world.Setup(context =>
        {
            foreach (var (source, target) in pairs)
            {
                context.Write(store).Add(source, target, 0);
            }

            return 0;
        });
        return Endpoints(evidence.Drain());
    }

    /// <summary>The exported JSON of both endpoints of every relationship record, without layout.</summary>
    private static (string Source, string Target)[] Endpoints(MutationRecord[] records)
    {
        using var buffer = new MemoryStream();
        MutationExport.WriteJson(buffer, records);
        using var json = JsonDocument.Parse(buffer.ToArray());
        return [.. json.RootElement.EnumerateArray()
            .Where(e => e.TryGetProperty("source", out _))
            .Select(e => (JsonSerializer.Serialize(e.GetProperty("source")), JsonSerializer.Serialize(e.GetProperty("target"))))];
    }
}
