using System.Globalization;
using System.Numerics;
using Engine.Multimedia.Assets;

namespace Engine.Multimedia.Appearance;

/// <summary>The produced package of one variant for one named motion.</summary>
public sealed record AppearanceClip(string Motion, SpritePackage Package);

public sealed record AppearanceVariant(string Name, IReadOnlyList<AppearanceClip> Clips)
{
    /// <summary>Relative weight in seeded selection; zero is never chosen by seed.</summary>
    public float Weight { get; init; } = 1;
}

/// <summary>One registered slot of an appearance: body, clothing, equipment or a whole object.</summary>
public sealed record AppearanceComponent(string Name, IReadOnlyList<AppearanceVariant> Variants)
{
    /// <summary>Weight of leaving the component empty in seeded selection; zero makes it mandatory there.</summary>
    public float NoneWeight { get; init; }
}

/// <summary>
/// An immutable, reusable appearance: components, their variants and each variant's package per
/// motion, with every name and compatibility convention resolved once. Selected components share
/// origin, facing, scale and sampled motion.
/// </summary>
/// <remarks>
/// A group of two or more selected components needs one compatibility set that every instance of
/// every selected package declares, and equal clip identity and produced conventions. That is the
/// author's assertion checked against published metadata; it does not prove the pixels fit.
/// </remarks>
public sealed class AppearanceDefinition
{
    private readonly AppearanceComponent[] _components;
    private readonly string[] _motions;
    private readonly Cell[][] _cells;
    private readonly List<MotionClass> _classes;

    private AppearanceDefinition(
        string name, AppearanceComponent[] components, string[] motions, Cell[][] cells, List<MotionClass> classes, SpritePackage[] packages)
    {
        Name = name;
        _components = components;
        _motions = motions;
        _cells = cells;
        _classes = classes;
        Packages = Array.AsReadOnly(packages);
    }

    public string Name { get; }

    /// <summary>Every package the definition can show, for atlas residency.</summary>
    public IReadOnlyList<SpritePackage> Packages { get; }

    public IReadOnlyList<string> Motions => Array.AsReadOnly(_motions);

    public int ComponentCount => _components.Length;

    public int ComponentIndex(string name) => Find(_components, c => c.Name, name, "component");

    public int VariantIndex(int component, string name) => Find(_components[component].Variants, v => v.Name, name, "variant");

    public int VariantCount(int component) => _components[component].Variants.Count;

    public int MotionIndex(string name) => Find(_motions, m => m, name, "motion");

    public static AppearanceDefinition Prepare(string name, IReadOnlyList<AppearanceComponent> components)
    {
        ArgumentNullException.ThrowIfNull(components);

        // The definition owns its data: nothing the caller changes afterwards reaches it.
        components = components
            .Select(c => c with { Variants = c.Variants.Select(v => v with { Clips = v.Clips.ToArray() }).ToArray() })
            .ToArray();
        static MultimediaException Bad(string why) => new("appearance.definition", why);
        if (components.Count == 0 || components.Select(c => c.Name).Distinct(StringComparer.Ordinal).Count() != components.Count)
        {
            throw Bad($"'{name}' needs uniquely named components");
        }

        foreach (var component in components)
        {
            if (component.Variants.Count == 0 || !float.IsFinite(component.NoneWeight) || component.NoneWeight < 0
                || component.Variants.Select(v => v.Name).Distinct(StringComparer.Ordinal).Count() != component.Variants.Count
                || component.Variants.Any(v => !float.IsFinite(v.Weight) || v.Weight < 0 || v.Clips.Count == 0
                    || v.Clips.Select(c => c.Motion).Distinct(StringComparer.Ordinal).Count() != v.Clips.Count))
            {
                throw Bad($"'{name}/{component.Name}' needs uniquely named variants with one package per motion and finite weights");
            }
        }

        var motions = components.SelectMany(c => c.Variants).SelectMany(v => v.Clips).Select(c => c.Motion)
            .Distinct(StringComparer.Ordinal).ToArray();
        var sets = new List<string>();
        var classes = new List<MotionClass>();
        var packages = new List<SpritePackage>();
        var cells = components.Select(component =>
        {
            var row = new Cell[component.Variants.Count * motions.Length];
            for (var v = 0; v < component.Variants.Count; v++)
            {
                foreach (var clip in component.Variants[v].Clips)
                {
                    var package = clip.Package;
                    if (!packages.Contains(package))
                    {
                        packages.Add(package);
                    }

                    var conventions = Conventions(package);
                    var index = classes.FindIndex(known => Same(known.Conventions, conventions));
                    if (index < 0)
                    {
                        index = classes.Count;
                        classes.Add(new MotionClass(package.Timeline, conventions, Memberships(package)));
                    }

                    // Every instance of a composed package must carry the common set.
                    var mask = ulong.MaxValue;
                    foreach (var instance in package.Instances)
                    {
                        var own = 0UL;
                        foreach (var set in instance.CompatibilitySets)
                        {
                            var bit = sets.IndexOf(set);
                            if (bit < 0)
                            {
                                bit = sets.Count;
                                sets.Add(set);
                            }

                            own |= bit < 64 ? 1UL << bit : throw Bad($"'{name}' uses more than 64 compatibility sets");
                        }

                        mask &= own;
                    }

                    row[(v * motions.Length) + Array.IndexOf(motions, clip.Motion)] = new Cell(package, index, mask);
                }
            }

            return row;
        }).ToArray();
        return new AppearanceDefinition(name, [.. components], motions, cells, classes, packages.ToArray());
    }

    /// <summary>
    /// A deterministic choice per component from a seed, compatible for every listed motion. The
    /// same seed and definition give the same result on every run and host.
    /// </summary>
    public int[] SelectVariants(ulong seed, params string[] motions)
    {
        ArgumentNullException.ThrowIfNull(motions);
        var indices = motions.Length == 0 ? [0] : motions.Select(MotionIndex).ToArray();
        var orders = new int[_components.Length][];
        for (var c = 0; c < _components.Length; c++)
        {
            var component = _components[c];
            var state = seed ^ StableHash(component.Name);
            var remaining = Enumerable.Range(0, component.Variants.Count)
                .Select(v => (Variant: v, component.Variants[v].Weight))
                .Append((Variant: -1, Weight: component.NoneWeight))
                .Where(e => e.Weight > 0)
                .ToList();
            var order = new List<int>(remaining.Count);
            while (remaining.Count > 0)
            {
                // Weighted draw without replacement: later entries are fallbacks for compatibility.
                var at = (SplitMix(ref state) >> 11) * (1.0 / (1UL << 53)) * remaining.Sum(e => (double)e.Weight);
                var pick = 0;
                while (pick < remaining.Count - 1 && at >= remaining[pick].Weight)
                {
                    at -= remaining[pick++].Weight;
                }

                order.Add(remaining[pick].Variant);
                remaining.RemoveAt(pick);
            }

            orders[c] = [.. order];
        }

        var chosen = new int[_components.Length];
        Array.Fill(chosen, -1);
        return Choose(0)
            ? chosen
            : throw new MultimediaException("appearance.selection.none", $"'{Name}' has no compatible weighted selection for the requested motions");

        bool Choose(int component)
        {
            if (component == _components.Length)
            {
                return chosen.Any(v => v >= 0);
            }

            foreach (var variant in orders[component])
            {
                chosen[component] = variant;
                if (indices.All(m => Inspect(chosen, m).Problem is Problem.None or Problem.Empty) && Choose(component + 1))
                {
                    return true;
                }
            }

            chosen[component] = -1;
            return false;
        }
    }

    internal SpritePackage Package(int component, int variant, int motion) => _cells[component][(variant * _motions.Length) + motion].Package!;

    internal MotionClass Class(int index) => _classes[index];

    /// <summary>
    /// Validates a selection (optionally with one component replaced) and returns its motion class,
    /// throwing an actionable diagnostic otherwise. Allocates only when it throws.
    /// </summary>
    internal int Validate(ReadOnlySpan<int> variants, int motion, int replaced = -1, int replacement = -1)
    {
        if ((uint)motion >= (uint)_motions.Length)
        {
            throw new MultimediaException("appearance.unknown", $"'{Name}' has no motion index {motion}");
        }

        var (problem, result, component, other) = Inspect(variants, motion, replaced, replacement);
        if (problem == Problem.None)
        {
            return result;
        }

        // The diagnostic path copies the selection so that the success path captures nothing.
        var selection = variants.ToArray();
        if (replaced >= 0 && replaced < selection.Length)
        {
            selection[replaced] = replacement;
        }

        throw Diagnose(problem, selection, motion, component, other);
    }

    private MultimediaException Diagnose(Problem problem, int[] selection, int motion, int component, int other) => problem switch
    {
        Problem.Range => new MultimediaException("appearance.unknown", $"'{Name}/{_components[component].Name}' has no such variant index"),
        Problem.Empty => new MultimediaException("appearance.selection.empty", $"'{Name}' needs at least one selected component"),
        Problem.Missing => new MultimediaException(
            "appearance.motion.missing",
            $"'{Name}': {Selected(selection, component)} has no package for motion '{_motions[motion]}'; another animation is never substituted"),
        Problem.Sets => new MultimediaException(
            "appearance.compatibility.set",
            $"'{Name}': {Selected(selection, component)} shares no authored compatibility set with every other selected component"),
        _ => Difference(selection, motion, other, component),
    };

    private string Selected(int[] selection, int component) =>
        $"{_components[component].Name}/{_components[component].Variants[selection[component]].Name}";

    private MultimediaException Difference(int[] selection, int motion, int first, int second)
    {
        var left = _classes[_cells[first][(selection[first] * _motions.Length) + motion].Class].Conventions;
        var right = _classes[_cells[second][(selection[second] * _motions.Length) + motion].Class].Conventions;
        var fields = left.Zip(right).Where(p => !p.First.Value.SequenceEqual(p.Second.Value)).Select(p => p.First.Field).ToList();
        var code = fields.Contains(ClipField) ? "appearance.compatibility.motion" : "appearance.compatibility.conventions";
        return new MultimediaException(
            code,
            $"'{Name}': {Selected(selection, first)} and {Selected(selection, second)} differ in {string.Join(", ", fields)} for motion '{_motions[motion]}'");
    }

    private (Problem Problem, int Class, int Component, int Other) Inspect(
        ReadOnlySpan<int> variants, int motion, int replaced = -1, int replacement = -1)
    {
        if (variants.Length != _components.Length)
        {
            return (Problem.Range, -1, 0, 0);
        }

        var first = -1;
        var result = -1;
        var mask = ulong.MaxValue;
        var count = 0;
        for (var c = 0; c < variants.Length; c++)
        {
            var variant = c == replaced ? replacement : variants[c];
            if (variant == -1)
            {
                continue;
            }

            if ((uint)variant >= (uint)_components[c].Variants.Count)
            {
                return (Problem.Range, -1, c, 0);
            }

            var cell = _cells[c][(variant * _motions.Length) + motion];
            if (cell.Package is null)
            {
                return (Problem.Missing, -1, c, 0);
            }

            if (first < 0)
            {
                first = c;
                result = cell.Class;
            }
            else if (cell.Class != result)
            {
                return (Problem.Conventions, -1, c, first);
            }

            mask &= cell.Sets;
            if (++count > 1 && mask == 0)
            {
                return (Problem.Sets, -1, c, first);
            }
        }

        return first < 0 ? (Problem.Empty, -1, 0, 0) : (Problem.None, result, first, first);
    }

    private const string ClipField = "clip identity";

    /// <summary>
    /// Published metadata as token sequences. Every variable-length list is preceded by its count and
    /// values keep their type, so different metadata can never produce equal sequences.
    /// </summary>
    private static (string Field, object?[] Value)[] Conventions(SpritePackage package)
    {
        static object?[] List<T>(IEnumerable<T> items, Func<T, object?[]> tokens)
        {
            var all = items.ToList();
            return [all.Count, .. all.SelectMany(tokens)];
        }

        static object?[] V(Vector3 v) => [v.X, v.Y, v.Z];
        var profile = package.Profile;
        var timeline = package.Timeline;

        // Each instance keeps its clip together with its memberships; identical instances count once.
        var instances = package.Instances
            .Select(i => (object?[])
            [
                i.Clip?.AnimationId,
                i.Clip?.StartSeconds,
                .. List(
                    i.Sync.OrderBy(s => s.SetId, StringComparer.Ordinal).ThenBy(s => s.Role, StringComparer.Ordinal).ThenBy(s => s.StartSeconds),
                    s => [s.SetId, s.Role, s.StartSeconds, s.DurationSeconds, s.Loop, .. V(s.Position), .. V(s.RotationDegrees)]),
            ])
            .ToList();
        instances.Sort(CompareTokens);
        var distinct = instances.Where((tokens, i) => i == 0 || !tokens.SequenceEqual(instances[i - 1]));
        return
        [
            ("pixel scale", [profile.PixelsPerUnit]),
            ("elevation", [profile.ElevationDegrees]),
            ("depth encoding", [profile.DepthMin, profile.DepthMax]),
            ("lighting", [profile.Ambient, profile.LightingSpace, .. List(profile.Lights, l => [.. V(l.Direction), l.Intensity])]),
            ("views", List(package.Directions, d => [d.Name, d.AzimuthDegrees])),
            ("orientations", List(package.Orientations, o => [o.Name, .. V(o.RotationDegrees)])),
            ("registration (asset or composition)", [package.IsComposition]),
            (ClipField, List(distinct, tokens => [tokens.Length, .. tokens])),
            ("timing", [timeline.IsStatic, timeline.DurationSeconds, timeline.Loop, .. List(timeline.FrameTimes, t => [t])]),
            ("events", List(timeline.Events, e => [e.TimeSeconds, e.Name, e.Payload])),
        ];
    }

    private static int CompareTokens(object?[] left, object?[] right)
    {
        for (var i = 0; i < Math.Min(left.Length, right.Length); i++)
        {
            var order = (left[i], right[i]) switch
            {
                (string a, string b) => string.CompareOrdinal(a, b),
                var (a, b) => Comparer<object>.Default.Compare(a, b),
            };
            if (order != 0)
            {
                return order;
            }
        }

        return left.Length.CompareTo(right.Length);
    }

    private static bool Same((string Field, object?[] Value)[] left, (string Field, object?[] Value)[] right) =>
        left.Zip(right).All(p => p.First.Value.SequenceEqual(p.Second.Value));

    private static Membership[] Memberships(SpritePackage package) =>
    [
        .. package.Instances.SelectMany(instance => instance.Sync.Select(sync => package.IsComposition
                // Already placed: only the package-wide time is mapped, never the participant again.
                ? new Membership(sync.SetId, sync.Role, (instance.Clip?.StartSeconds ?? 0) - sync.StartSeconds, default, -1, true, sync.RotationDegrees)
                : new Membership(sync.SetId, sync.Role, -sync.StartSeconds, sync.Position, Orientation(package, sync.RotationDegrees), false, sync.RotationDegrees))),
    ];

    private static int Orientation(SpritePackage package, Vector3 rotation)
    {
        static bool Same(float a, float b) => MathF.Abs(MathF.IEEERemainder(a - b, 360)) <= 1e-3f;
        for (var i = 0; i < package.Orientations.Count; i++)
        {
            var produced = package.Orientations[i].RotationDegrees;
            if (Same(produced.X, rotation.X) && Same(produced.Y, rotation.Y) && Same(produced.Z, rotation.Z))
            {
                return i;
            }
        }

        return -1;
    }

    private int Find<T>(IReadOnlyList<T> items, Func<T, string> name, string wanted, string what)
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (name(items[i]) == wanted)
            {
                return i;
            }
        }

        throw new MultimediaException("appearance.unknown", $"'{Name}' has no {what} '{wanted}'");
    }

    // FNV-1a and SplitMix64: string.GetHashCode is randomized per process.
    private static ulong StableHash(string text)
    {
        var hash = 14695981039346656037UL;
        foreach (var c in text)
        {
            hash = (hash ^ c) * 1099511628211UL;
        }

        return hash;
    }

    private static ulong SplitMix(ref ulong state)
    {
        var z = state += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    private enum Problem
    {
        None,
        Range,
        Empty,
        Missing,
        Sets,
        Conventions,
    }

    private readonly record struct Cell(SpritePackage? Package, int Class, ulong Sets);

    internal sealed record MotionClass(SpriteTimeline Timeline, (string Field, object?[] Value)[] Conventions, Membership[] Memberships);

    /// <summary>One interaction membership, mapped to this package's own time and placement.</summary>
    internal readonly record struct Membership(
        string SetId, string Role, double Offset, Vector3 Position, int Orientation, bool Composed, Vector3 Rotation);
}
