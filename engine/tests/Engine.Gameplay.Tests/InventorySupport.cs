using Engine.Gameplay.Items;

namespace Engine.Gameplay.Tests;

/// <summary>Probes and an independent recount over the composed goods world.</summary>
internal static class InventorySupport
{
    public static T Probe<T>(this GoodsWorld world, SetupBody<T> body) => world.Clock.Setup(body);

    public static CommitResult Run<TArgs>(this GoodsWorld world, Operation<TArgs, CommitResult> operation, TArgs args) =>
        world.Clock.Execute(operation, args);

    public static long Stock(this GoodsWorld world, EntityId holder, string name) =>
        world.Probe(c => world.Goods.Amount(c, holder, world.Id(name)));

    public static long Carried(this GoodsWorld world, EntityId id) => world.Probe(c => c.Read(world.Mass.Weights).Get(id).Carried);

    public static EntityId Holder(this GoodsWorld world, EntityId item) => world.Probe(c => world.Items.ParentOf(c, item));

    public static Stack<GoodsDefinition, Condition> Collection(this GoodsWorld world, EntityId id) =>
        world.Probe(c => c.Read(world.Goods.Stacks).Get(id));

    public static bool Alive(this GoodsWorld world, EntityId id) => world.Probe(c => c.IsAlive(id));

    public static EntityId Item(this GoodsWorld world, string name, EntityId into = default) =>
        world.Make(new SpawnGoods(world.Id(name), Into: into));

    public static EntityId Pile(this GoodsWorld world, string name, long quantity, EntityId into = default) =>
        world.Make(new SpawnGoods(world.Id(name), quantity, into));

    public static EntityId OnGround(this GoodsWorld world, string name, int x, int z, long quantity = 0, long charge = 0) =>
        world.Make(new SpawnGoods(world.Id(name), quantity, Place: world.Body(world.Catalog[world.Id(name)].Physical!, x, z), Charge: charge));

    public static void Fill(this GoodsWorld world, EntityId holder, string name, long amount) =>
        world.Probe(c => world.Goods.Produce.Invoke(c, new(holder, world.Id(name), amount, holder)).Succeeded()
            ? true
            : throw new InvalidOperationException("The stock was refused."));

    /// <summary>
    /// Everything observable of the given entities, for comparing before and after a refused change. Entities
    /// that are not alive are recorded as such.
    /// </summary>
    public static string Snapshot(this GoodsWorld world, params EntityId[] ids) => world.Probe(c =>
    {
        var lines = new List<string> { $"entities {c.EntityKeyBound}" };
        foreach (var id in ids)
        {
            if (!c.IsAlive(id))
            {
                lines.Add($"{id} gone");
                continue;
            }

            var holder = world.Items.ParentOf(c, id, out var role);
            var weight = c.Read(world.Mass.Weights).TryGet(id, out var w) ? w.ToString() : "-";
            var stack = c.Read(world.Goods.Stacks).TryGet(id, out var s) ? s.ToString() : "-";
            var body = c.Read(world.Bodies).TryGet(id, out var b) ? b.ToString() : "-";
            var stock = new List<string>();
            foreach (var entry in world.Goods.StockOf(c, id))
            {
                stock.Add($"{world.Catalog[entry.Target].Name}={entry.Value}");
            }

            var contents = new List<string>();
            foreach (var entry in world.Items.Contents(c, id))
            {
                contents.Add($"{entry.Source}:{entry.Value.Role}");
            }

            var attached = new List<string>();
            foreach (var entry in c.Read(world.Items.Attachments).To(id))
            {
                attached.Add($"{entry.Source}:{entry.Value.Role}");
            }

            stock.Sort(StringComparer.Ordinal);
            contents.Sort(StringComparer.Ordinal);
            attached.Sort(StringComparer.Ordinal);
            lines.Add($"{id} in {holder}:{role} {weight} {stack} {body} [{string.Join(",", stock)}] [{string.Join(",", contents)}] [{string.Join(",", attached)}]");
        }

        return string.Join('\n', lines);
    });

    /// <summary>
    /// The carried mass of every given live entity, recomputed by plain traversal from stock, reservoirs and
    /// contents, without the incremental totals. Returns the entities that disagree.
    /// </summary>
    public static string[] Recount(this GoodsWorld world, IEnumerable<EntityId> ids, params ComponentStore<Reservoir>[] grams)
    {
        EntityId[] all = [.. ids];
        return world.Probe(c =>
        {
            var wrong = new List<string>();
            foreach (var id in all)
            {
                if (!c.IsAlive(id))
                {
                    continue;
                }

                var recorded = c.Read(world.Mass.Weights).Get(id).Carried;
                var counted = Below(c, world, id, grams);
                if (recorded != counted)
                {
                    wrong.Add($"{id}: recorded {recorded}, counted {counted}");
                }
            }

            return wrong.ToArray();
        });
    }

    private static long Below(SimContext c, GoodsWorld world, EntityId id, ComponentStore<Reservoir>[] grams)
    {
        long total = 0;
        foreach (var entry in world.Goods.StockOf(c, id))
        {
            total += entry.Value * world.Catalog[entry.Target].UnitMass;
        }

        foreach (var store in grams)
        {
            total += c.Read(store).TryGet(id, out var reservoir) ? reservoir.Amount : 0;
        }

        foreach (var entry in world.Items.Contents(c, id))
        {
            var child = entry.Source;
            var own = c.Read(world.Goods.Stacks).TryGet(child, out var stack)
                ? stack.Quantity * world.Catalog[stack.Definition].UnitMass
                : c.Read(world.Goods.Individuals).TryGet(child, out var item) ? world.Catalog[item.Definition].UnitMass : 0;
            total += own + Below(c, world, child, grams);
        }

        return total;
    }
}
