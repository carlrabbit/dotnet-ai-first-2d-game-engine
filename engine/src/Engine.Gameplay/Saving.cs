using Engine.Simulation;

namespace Engine.Gameplay;

public static class SaveDeclarations
{
    /// <summary>
    /// Names a definition catalog, so that ids of its definitions are saved by catalog and definition name.
    /// A game has one catalog of each definition type it saves.
    /// </summary>
    public static void Definitions<TDefinition>(
        this SaveDeclaration save, string name, DefinitionCatalog<TDefinition> catalog)
        where TDefinition : class, IDefinition
    {
        ArgumentNullException.ThrowIfNull(save);
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(catalog);
        var list = $"definitions.{name}";
        var number = catalog.Number;
        if (!save.Catalogs.TryAdd(typeof(TDefinition), (list, number)))
        {
            save.Problems.Add($"Two catalogs of {typeof(TDefinition).Name} cannot be saved in one game.");
            return;
        }

        save.EngineNames(list, [.. catalog.Ids.Select(id => catalog[id].Name)], first: 1, none: 0);
        save.Translate<DefinitionId<TDefinition>>((id, names) => id.IsNone ? id : new(number, names.Map(list, id.Slot)));
    }
}
