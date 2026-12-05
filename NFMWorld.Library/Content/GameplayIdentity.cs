using System.Buffers.Binary;
using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.Rad;
using TightPack;

namespace NFMWorldLibrary.Content;

/// <summary>
/// The key a time trial is ranked under: a hash of what the simulation reads from a stage or a
/// car, and nothing else.
/// </summary>
/// <remarks>
/// A content hash covers the whole radpack, so music, weather, paint, names and the serializer's own
/// layout all change it, and every such change split the stock leaderboards. This key is computed
/// member by member from the object itself, not from its serialized bytes:
/// <list type="bullet">
/// <item>Only members marked <see cref="AffectsGameplayAttribute"/> are written. A member marked
/// <see cref="NoGameplayEffectAttribute"/>, or added later without a decision, can never move a key.</item>
/// <item>Members are written by name, so TightPack ordering, layout and formatters cannot move it.</item>
/// <item>A member holding its default (zero, false, null, empty) is not written, so a newly marked
/// member changes no existing key until content actually sets it.</item>
/// </list>
/// The price of leaving unmarked members out is that a new member the simulation reads has to be marked
/// <see cref="AffectsGameplayAttribute"/>, or two courses that differ in it share a board and a ghost can
/// desync. <c>GameplayIdentityTests</c> fails when a serialized member of a type the key walks carries
/// neither attribute, and a type with serialized members but no attribute at all throws.
///
/// Bump <see cref="Version"/> only to deliberately invalidate every key.
/// </remarks>
public static class GameplayIdentity
{
    public const byte Version = 2;

    /// <summary>The key of a car, or of a stage piece's model.</summary>
    public static string Model(Rad3d rad)
    {
        var sink = new Sink("model");
        WriteObject(rad, sink);

        // The polys are looks, but their furthest point sizes the collision bounds.
        sink.Tag(Tags.Integer);
        sink.Long(rad.MaxRadius);

        return sink.Finish();
    }

    public static string Stage(StageLoader stage)
    {
        var sink = new Sink("stage");
        WriteObject(stage, sink);

        return sink.Finish();
    }

    /// <summary>Hashes an arbitrary object the same way; for tests of the writer itself.</summary>
    internal static string HashOf(object value)
    {
        var sink = new Sink("probe");
        WriteObject(value, sink);

        return sink.Finish();
    }

    private static class Tags
    {
        public const byte Null = 0,
            Bool = 1,
            Integer = 2,
            Single = 3,
            Double = 4,
            Fixed = 5,
            Text = 6,
            List = 7,
            Object = 8,
            End = 9;
    }

    private sealed class Sink
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private readonly byte[] _buffer = new byte[8];

        public Sink(string kind)
        {
            Text("nfmw-gameplay-" + kind);
            Tag(Version);
        }

        // A stage reuses one model across many pieces; hash each distinct model once.
        public Dictionary<Rad3d, string> Models { get; } = new(ReferenceEqualityComparer.Instance);

        public void Tag(byte tag)
        {
            _buffer[0] = tag;
            _hash.AppendData(_buffer, 0, 1);
        }

        public void Long(long value)
        {
            BinaryPrimitives.WriteInt64LittleEndian(_buffer, value);
            _hash.AppendData(_buffer, 0, 8);
        }

        // Length-prefixed so adjacent values cannot be re-split into a different sequence.
        public void Text(string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            Long(bytes.Length);
            _hash.AppendData(bytes);
        }

        public string Finish()
        {
            using (_hash)
                return Convert.ToHexStringLower(_hash.GetHashAndReset());
        }
    }

    private sealed record Member(string Name, Type Type, bool Affects, bool NoEffect, Func<object, object?> Get);

    private static readonly ConcurrentDictionary<Type, Member[]> MemberCache = new();
    private static readonly ConcurrentDictionary<Type, object?> DefaultCache = new();

    // Every serialized member, by name: ordering and numbering in TightPack are not part of the key.
#pragma warning disable IL2111
    private static Member[] MembersOf(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields
                                    | DynamicallyAccessedMemberTypes
            .AllConstructors)] Type type
    ) => MemberCache.GetOrAdd(
        type,
        static ([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields)] t) =>
        {
            var members = new List<Member>();

            foreach (var field in t.GetFields(BindingFlags.Public | BindingFlags.Instance))
                if (field.GetCustomAttribute<TightPackOrderAttribute>() is not null)
                    members.Add(
                        new Member(
                            field.Name,
                            field.FieldType,
                            IsMarked<AffectsGameplayAttribute>(field),
                            IsMarked<NoGameplayEffectAttribute>(field),
                            field.GetValue
                        )
                    );

            foreach (var property in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                if (property.GetIndexParameters().Length == 0
                    && property
                    .GetCustomAttribute<TightPackOrderAttribute>() is not null)
                    members.Add(
                        new Member(
                            property.Name,
                            property.PropertyType,
                            IsMarked<AffectsGameplayAttribute>(property),
                            IsMarked<NoGameplayEffectAttribute>(property),
                            property.GetValue
                        )
                    );

            members.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));

            return [.. members];
        }
    );
#pragma warning restore IL2111

    private static bool IsMarked<TAttribute>(MemberInfo member)
        where TAttribute : Attribute
        => member.GetCustomAttribute<TAttribute>() is not null;

    private static void WriteObject(object value, Sink sink)
    {
        var type = value.GetType();
        var members = MembersOf(type);

        if (members.Length == 0 || members.All(member => !member.Affects && !member.NoEffect))
            throw new InvalidOperationException(
                $"{type.Name} has no member marked [AffectsGameplay] or [NoGameplayEffect]: mark the members the simulation reads."
            );

        sink.Tag(Tags.Object);

        foreach (var member in members)
        {
            if (!member.Affects)
                continue;

            var memberValue = member.Get(value);

            if (IsDefault(memberValue))
                continue;

            sink.Text(member.Name);
            WriteValue(memberValue, sink);
        }

        sink.Tag(Tags.End);
    }

    private static void WriteValue(object? value, Sink sink)
    {
        switch (value)
        {
            case null:
                sink.Tag(Tags.Null);

                break;
            case bool flag:
                sink.Tag(Tags.Bool);
                sink.Long(flag ? 1 : 0);

                break;
            case Enum e:
                sink.Tag(Tags.Integer);
                sink.Long(Convert.ToInt64(e));

                break;
            case sbyte or byte or short or ushort or int or uint or long:
                sink.Tag(Tags.Integer);
                sink.Long(Convert.ToInt64(value));

                break;
            case ulong unsigned:
                sink.Tag(Tags.Integer);
                sink.Long(unchecked((long)unsigned));

                break;
            case float single:
                sink.Tag(Tags.Single);
                sink.Long(BitConverter.SingleToInt32Bits(single));

                break;
            case double number:
                sink.Tag(Tags.Double);
                sink.Long(BitConverter.DoubleToInt64Bits(number));

                break;
            case FixedMathSharp.Fixed64 fixedPoint:
                sink.Tag(Tags.Fixed);
                sink.Long(fixedPoint.rawValue);

                break;
            case FixedMathSharp.Vector3d vector:
                WriteTuple(sink, vector.X, vector.Y, vector.Z);

                break;
            case f64AngleSingle angle:
                WriteValue(angle.Degrees, sink);

                break;
            case f64Euler euler:
                WriteTuple(sink, euler.Yaw, euler.Pitch, euler.Roll);

                break;
            case Int3 triple:
                WriteTuple(sink, triple.X, triple.Y, triple.Z);

                break;
            case System.Numerics.Vector3 vector:
                WriteTuple(sink, vector.X, vector.Y, vector.Z);

                break;
            case System.Numerics.Vector2 vector:
                WriteTuple(sink, vector.X, vector.Y);

                break;
            case string text:
                sink.Tag(Tags.Text);
                sink.Text(text);

                break;
            case Rad3d model:
                // A model nested in a stage is its own key, hashed once however many pieces share it.
                if (!sink.Models.TryGetValue(model, out var key))
                    sink.Models[model] = key = Model(model);

                sink.Tag(Tags.Text);
                sink.Text(key);

                break;
            case IEnumerable items:
                WriteList(items, sink);

                break;
            default:
                WriteObject(value, sink);

                break;
        }
    }

    private static void WriteTuple(Sink sink, params object[] parts)
    {
        sink.Tag(Tags.List);
        sink.Long(parts.Length);

        foreach (var part in parts)
            WriteValue(part, sink);
    }

    private static void WriteList(IEnumerable items, Sink sink)
    {
        var list = new List<object?>();

        foreach (var item in items)
            list.Add(item);

        sink.Tag(Tags.List);
        sink.Long(list.Count);

        foreach (var item in list)
            WriteValue(item, sink);
    }

    // A member at its default is left out entirely, so a type can gain members without moving old keys.
    private static bool IsDefault(object? value)
    {
        switch (value)
        {
            case null:

                return true;
            case string text:

                return text.Length == 0;
            case IEnumerable items:

                foreach (var _ in items)
                    return false;

                return true;
        }

        var type = value.GetType();

        if (!type.IsValueType)
            return false;

        if (type.IsPrimitive || type.IsEnum || IsAtom(value))
            return value.Equals(DefaultCache.GetOrAdd(type, static t => Activator.CreateInstance(t)));

        // A struct with members is default when every member it writes is; its own Equals may not tolerate null arrays.
        foreach (var member in MembersOf(type))
            if (member.Affects && !IsDefault(member.Get(value)))
                return false;

        return true;
    }

    private static bool IsAtom(object value)
        => value is FixedMathSharp.Fixed64 or FixedMathSharp.Vector3d or f64AngleSingle or f64Euler or Int3
            or System.Numerics.Vector3 or System.Numerics.Vector2;
}
