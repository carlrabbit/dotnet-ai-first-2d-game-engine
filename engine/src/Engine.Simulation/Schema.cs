using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Engine.Simulation;

/// <summary>Raw bits of one field value (at most 16 bytes), so that evidence needs no boxing.</summary>
internal struct FieldValue
{
    public ulong Low;
    public ulong High;

    public static FieldValue Read<T>(in T value, int offset, int size)
        where T : unmanaged
    {
        FieldValue result = default;
        ref var source = ref Unsafe.Add(ref Unsafe.As<T, byte>(ref Unsafe.AsRef(in value)), offset);
        MemoryMarshal.CreateSpan(ref source, size).CopyTo(MemoryMarshal.AsBytes(new Span<FieldValue>(ref result)));
        return result;
    }

    public T As<T>()
        where T : unmanaged => Unsafe.ReadUnaligned<T>(ref Unsafe.As<FieldValue, byte>(ref this));
}

/// <summary>One authoritative leaf field of a store's value type.</summary>
public sealed class FieldDescriptor
{
    private readonly Func<FieldValue, object> _box;

    internal FieldDescriptor(Store store, FieldLayout layout, int ordinal)
    {
        Store = store;
        Name = layout.Name;
        ValueType = layout.ValueType;
        Offset = layout.Offset;
        Size = layout.Size;
        Ordinal = ordinal;
        _box = layout.Box;
    }

    public Store Store { get; }

    /// <summary>Dotted path for nested values, for example <c>Position.X</c>. Properties report their property name.</summary>
    public string Name { get; }

    public Type ValueType { get; }

    public int Ordinal { get; }

    internal int Offset { get; }

    internal int Size { get; }

    internal object Box(FieldValue value) => _box(value);

    public override string ToString() => $"{Store.Name}.{Name}";
}

internal readonly record struct NestedType(Type Type, int Offset);

internal sealed record FieldLayout(string Name, Type ValueType, int Offset, int Size, Func<FieldValue, object> Box);

/// <summary>
/// Field layout of an unmanaged value type. Every instance field, public or private, is covered by a leaf,
/// so a change cannot go unreported. Shapes that cannot be described that way are refused at registration.
/// Equality is bitwise per field: <c>-0.0</c> differs from <c>0.0</c>, an identical NaN does not change, and
/// padding is ignored.
/// </summary>
internal static class ValueSchema<T>
    where T : unmanaged
{
    private static FieldLayout[]? _fields;
    private static NestedType[]? _nested;

    public static FieldLayout[] Fields => _fields ??= Build();

    /// <summary>
    /// <typeparamref name="T"/> itself and every composite value inside it, with its offset, innermost first.
    /// </summary>
    public static NestedType[] Nested
    {
        get
        {
            if (_nested is null)
            {
                _fields = Build();
            }

            return _nested!;
        }
    }

    /// <summary>Whether the type is one leaf itself rather than a composite of fields.</summary>
    public static bool IsScalar => IsLeaf(typeof(T));

    private static FieldLayout[] Build()
    {
        var result = new List<FieldLayout>();
        var nested = new List<NestedType>();
        var type = typeof(T);
        if (IsLeaf(type))
        {
            result.Add(Leaf("Value", type, 0));
        }
        else
        {
            Describe(type, [], string.Empty, result, nested);
        }

        nested.Add(new(type, 0));
        _nested = [.. nested];

        return [.. result];
    }

    private static bool IsLeaf(Type type) =>
        (type.IsPrimitive && type != typeof(IntPtr) && type != typeof(UIntPtr)) || type.IsEnum ||
        type == typeof(decimal) || type == typeof(Guid) || type == typeof(Int128) || type == typeof(UInt128) ||
        type == typeof(Half) || type == typeof(EntityId) || type == typeof(SimulationInstant) ||
        type == typeof(SimulationDuration) || type == typeof(RequestHandle);

    private static void Describe(Type type, List<FieldInfo> path, string prefix, List<FieldLayout> result, List<NestedType> nested)
    {
        if (type.IsPointer || type.IsFunctionPointer || type == typeof(IntPtr) || type == typeof(UIntPtr))
        {
            throw Unsupported(prefix, "pointers would expose memory outside the authority");
        }

        if (type.IsExplicitLayout)
        {
            throw Unsupported(prefix, "explicit layout can overlap fields");
        }

        if (type.GetCustomAttribute<InlineArrayAttribute>() is not null)
        {
            throw Unsupported(prefix, "inline arrays have no individually named elements; use a dense store");
        }

        foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            if (field.GetCustomAttribute<FixedBufferAttribute>() is not null)
            {
                throw Unsupported(prefix + field.Name, "fixed buffers have no individually named elements");
            }

            var name = prefix + FieldName(field);
            path.Add(field);
            if (IsLeaf(field.FieldType))
            {
                result.Add(Leaf(name, field.FieldType, OffsetOf(path)));
            }
            else
            {
                Describe(field.FieldType, path, name + ".", result, nested);
                nested.Add(new(field.FieldType, OffsetOf(path)));
            }

            path.RemoveAt(path.Count - 1);
        }
    }

    private static string FieldName(FieldInfo field)
    {
        var name = field.Name;
        var end = name.IndexOf(">k__BackingField", StringComparison.Ordinal);
        return name.StartsWith('<') && end > 0 ? name[1..end] : name;
    }

    private static SimulationException Unsupported(string field, string why) =>
        new("schema.unsupported", $"{typeof(T).Name} {field}: {why}.");

    private static FieldLayout Leaf(string name, Type type, int offset)
    {
        var create = typeof(ValueSchema<T>).GetMethod(nameof(CreateLeaf), BindingFlags.Static | BindingFlags.NonPublic)!;
        return (FieldLayout)create.MakeGenericMethod(type).Invoke(null, [name, offset])!;
    }

    private static FieldLayout CreateLeaf<TField>(string name, int offset)
        where TField : unmanaged
    {
        var size = Unsafe.SizeOf<TField>();
        if (size > Unsafe.SizeOf<FieldValue>())
        {
            throw Unsupported(name, "a field value is limited to 16 bytes");
        }

        return new FieldLayout(name, typeof(TField), offset, size, static value => value.As<TField>());
    }

    private delegate nint OffsetProbe(ref T value);

    private static int OffsetOf(List<FieldInfo> path)
    {
        var method = new DynamicMethod("offset", typeof(nint), [typeof(T).MakeByRefType()], typeof(ValueSchema<T>).Module, true);
        var il = method.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        foreach (var field in path)
        {
            il.Emit(OpCodes.Ldflda, field);
        }

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Sub);
        il.Emit(OpCodes.Ret);
        T probe = default;
        return (int)method.CreateDelegate<OffsetProbe>()(ref probe);
    }
}
