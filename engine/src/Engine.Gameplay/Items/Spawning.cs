using Engine.Simulation;

namespace Engine.Gameplay.Items;

/// <summary>One reusable step of creating an entity: null when done, otherwise why the whole creation is refused.</summary>
public delegate string? InitializationBody<in TArgs>(SimContext context, EntityId id, TArgs args);

/// <param name="Name">How later parts name it.</param>
/// <param name="Claims">What it writes; composing parts of different worlds is refused.</param>
/// <param name="Requires">Names of parts that must come before it.</param>
public sealed record InitializationPart<TArgs>(string Name, AccessSet Claims, InitializationBody<TArgs> Body, params string[] Requires);

/// <summary>
/// Composes typed initialization parts into one exclusive operation: a new entity with all of them, or nothing.
/// </summary>
public static class Spawning
{
    public static Operation<TArgs, Created> Define<TArgs>(string name, params InitializationPart<TArgs>[] parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in parts)
        {
            if (part.Requires.FirstOrDefault(r => !names.Contains(r)) is { } missing)
            {
                throw new ArgumentException($"Part '{part.Name}' of '{name}' requires '{missing}' before it.", nameof(parts));
            }

            if (!names.Add(part.Name))
            {
                throw new ArgumentException($"'{name}' has two parts named '{part.Name}'.", nameof(parts));
            }
        }

        // Validates that the claims belong to one world.
        _ = AccessSet.Union([.. parts.Select(p => p.Claims)]);
        InitializationPart<TArgs>[] composed = [.. parts];
        return Operation.Define<TArgs, Created>(name, AccessSet.Exclusive, (context, args) =>
        {
            var made = new Made();
            var result = context.Atomic((args, made, composed), static (scope, s) =>
            {
                s.made.Id = scope.CreateEntity();
                foreach (var part in s.composed)
                {
                    if (part.Body(scope, s.made.Id, s.args) is { } reason)
                    {
                        return Decision.Reject(reason);
                    }
                }

                return Decision.Commit;
            });
            return new Created(result.Succeeded() ? made.Id : default, result);
        });
    }

    private sealed class Made
    {
        public EntityId Id;
    }
}
