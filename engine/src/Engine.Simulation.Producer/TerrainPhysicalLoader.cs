namespace Engine.Simulation.Producer;

/// <summary>
/// Resolves the physical declarations of exchange v3 content against produced packages, headlessly: no
/// texture is decoded and nothing is inferred from visuals. All or nothing.
/// </summary>
public static class TerrainPhysicalLoader
{
    /// <summary>
    /// Validates every declared physical definition and placement and builds the static field holding the
    /// geometry of <paramref name="requiredRoles"/>. A definition that does not declare a required role
    /// fails; roles it declares beyond those are validated and not retained. Content before version 3 has no
    /// declarations and yields an empty field.
    /// </summary>
    public static StaticPhysicalField Load(TerrainContent content, IReadOnlyList<string> requiredRoles)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(requiredRoles);
        var packages = new Dictionary<string, ProducerPackage>(StringComparer.Ordinal);
        var definitions = new List<PhysicalDefinition>(content.PhysicalDefinitions.Count);
        foreach (var declared in content.PhysicalDefinitions)
        {
            if (!packages.TryGetValue(declared.PackageDirectory, out var package))
            {
                packages.Add(declared.PackageDirectory, package = ProducerPackage.Load(declared.PackageDirectory));
            }

            var state = package.State(new SampleSelection(
                "static", 0, [.. declared.Roles.Select(r => new RoleSelection(r.Role, r.Map, r.Map is null ? null : r.Elevation))])
            {
                TimeIndex = declared.TimeIndex,
                OrientationIndex = declared.OrientationIndex,
                BakedYawDegrees = declared.BakedYaw,
            });
            var geometry = requiredRoles.Select(role => state.Geometry.FirstOrDefault(g => g.Role == role) ??
                throw new SimulationException("spatial.import", $"physical definition '{declared.Id}' does not declare the role '{role}'"))
                .ToArray();
            definitions.Add(new PhysicalDefinition(declared.Id, [state with { Geometry = geometry }]));
        }

        var catalog = new PhysicalCatalog(requiredRoles, definitions);
        return new StaticPhysicalField(
            catalog,
            content.PhysicalPlacements.Select(p => new SpatialBody(p.Position, p.Yaw, new PhysicalDefinitionId(p.Definition + 1))));
    }
}
