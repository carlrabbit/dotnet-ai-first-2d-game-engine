using Engine.Simulation;

namespace Engine.Persistence;

/// <summary>One thing that is stored: a saved or scratch store, or the entity table.</summary>
internal sealed class Part
{
    /// <summary>The number in the file; 0 is the entity table.</summary>
    public required int Id { get; init; }

    public required string Name { get; init; }

    /// <summary>Null for the entity table.</summary>
    public required Store? Store { get; init; }

    public required StoreShape Shape { get; init; }

    public required bool Scratch { get; init; }

    public required int Shift { get; init; }

    public required string Layout { get; init; }
}

/// <summary>A composed game with its checked declaration.</summary>
internal sealed class Composition
{
    private Composition(SimulationCoordinator clock, SaveDeclaration save, Part[] parts, int[] queues)
    {
        Clock = clock;
        Save = save;
        Parts = parts;
        Queues = queues;
    }

    public SimulationCoordinator Clock { get; }

    public SimulationWorld World => Clock.World;

    public SaveDeclaration Save { get; }

    /// <summary>The entity table first, then every declared store in the order of registration.</summary>
    public Part[] Parts { get; }

    /// <summary>The file number of each request queue, by its number in the world; 0 for anything else.</summary>
    public int[] Queues { get; }

    /// <summary>Asks the game to declare and checks it; every mistake becomes an issue.</summary>
    public static Composition Build(IPersistentGame game, List<PersistenceIssue> issues)
    {
        if (!BitConverter.IsLittleEndian)
        {
            throw new PlatformNotSupportedException("Saves are little-endian.");
        }

        var clock = game.Clock;
        var world = clock.World;
        var save = new SaveDeclaration();
        game.Declare(save);
        issues.AddRange(save.Problems.Select(p => new PersistenceIssue("declaration.invalid", p)));

        var table = new StoreShape(StoreKind.Entities, []);
        var tableShift = Format.BlockShift(table);
        var parts = new List<Part>
        {
            new()
            {
                Id = 0,
                Name = Format.Entities,
                Store = null,
                Shape = table,
                Scratch = false,
                Shift = tableShift,
                Layout = Format.Layout(table, tableShift),
            },
        };
        var queues = new int[world.Stores.Count];
        var names = new HashSet<string>(StringComparer.Ordinal) { Format.Entities };
        foreach (var store in world.Stores)
        {
            if (!save.Stores.TryGetValue(store, out var entry))
            {
                issues.Add(new("store.undeclared", $"Store '{store.Name}' is neither saved nor scratch.", store.Name));
                continue;
            }

            var shape = store.Shape;
            if (!entry.Scratch)
            {
                if (!names.Add(entry.SaveName))
                {
                    issues.Add(new("declaration.invalid", $"Two stores are saved as '{entry.SaveName}'.", entry.SaveName));
                }

                foreach (var type in shape.Parts.SelectMany(p => p.Nested).Select(n => n.Type).Distinct())
                {
                    if (type.IsAssignableTo(typeof(ISaveTranslated)) && !save.Translators.ContainsKey(type))
                    {
                        issues.Add(new(
                            "store.undeclared",
                            $"Store '{store.Name}' holds '{SaveNames.Of(type)}', which has no translation. Declare its catalog or list.",
                            store.Name,
                            SaveNames.Of(type)));
                    }
                }
            }

            var shift = Format.BlockShift(shape);
            var id = parts.Count;
            parts.Add(new()
            {
                Id = id,
                Name = entry.SaveName,
                Store = store,
                Shape = shape,
                Scratch = entry.Scratch,
                Shift = shift,
                Layout = Format.Layout(shape, shift),
            });
            if (shape.Kind == StoreKind.Request && !entry.Scratch)
            {
                queues[store.Id] = id;
            }
        }

        foreach (var store in save.Stores.Keys.Concat(save.StoreReferences.Keys).Concat(save.Resets.Keys).Distinct())
        {
            if (store.World != world)
            {
                issues.Add(new("declaration.invalid", $"Store '{store.Name}' belongs to another world.", store.Name));
            }
        }

        var references = save.TypeReferences.Values.Concat(save.StoreReferences.Values).SelectMany(r => r).Select(r => r.List);
        foreach (var list in references.Concat(save.FactsByList.Keys).Distinct())
        {
            if (!save.Lists.ContainsKey(list))
            {
                issues.Add(new("declaration.invalid", $"List '{list}' is referred to and not declared.", Name: list));
            }
        }

        return new(clock, save, [.. parts], queues);
    }

    /// <summary>The facts of one number of a list, as text; empty when there are none.</summary>
    public string Fact(string list, int number)
    {
        var text = "";
        if (Save.FactsByList.TryGetValue(list, out var facts))
        {
            foreach (var fact in facts)
            {
                text += fact(number) + ";";
            }
        }

        foreach (var (type, fact) in Save.DefinitionFacts)
        {
            if (Save.Catalogs.TryGetValue(type, out var catalog) && catalog.List == list)
            {
                text += fact(catalog.Catalog, number) + ";";
            }
        }

        return text;
    }
}
