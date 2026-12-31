using System.Reflection;

namespace TightPack.Tests;

/// <summary>
/// <c>[assembly: TightPackNullChecks]</c> is assembly-wide, so each side of the toggle is compiled into
/// an assembly of its own.
/// </summary>
[TestClass]
public sealed class NullCheckTests
{
    private const string Types =
        """
        [TightPackable]
        public partial struct Blitted { public int A; }

        [TightPackable]
        public partial struct Plain { public string? S; public int V; }

        [TightPackable(GenerateType.VersionTolerant)]
        public partial struct TolerantStruct { public int A; }

        [TightPackable]
        public partial class StructList { public List<Blitted>? Items { get; set; } }

        [TightPackable]
        public partial class MaybeStruct { public Blitted? Value { get; set; } }

        [TightPackable]
        public partial class Strings { public string Name { get; set; } = ""; public string? Note { get; set; } }

        [TightPackable]
        public partial class Lists { public List<int> Items { get; set; } = []; }

        [TightPackable]
        public partial class Nested { public Strings Child { get; set; } = new(); }

        [TightPackable]
        public partial class Constructed
        {
            public Constructed(string name) { Name = name; }
            public string Name { get; }
        }

        [TightPackable]
        public partial class InlineTuple { public (int Id, string Name, string? Note) Pair { get; set; } }

        [TightPackable]
        public partial class FormatterTuple { public (string? Note, int[] Numbers) Pair { get; set; } }

        [TightPackable(GenerateType.VersionTolerant)]
        public partial class Evolved { public int A { get; set; } public string Added { get; set; } = ""; }

        [TightPackable(GenerateType.CircularReference)]
        public partial class Link { public Link Next { get; set; } = null!; }

        [TightPackable(GenerateType.Collection)]
        public partial class Names : List<string> { }

        #nullable disable
        [TightPackable]
        public partial class Oblivious { public string Name { get; set; } }
        """;

    private static readonly Lazy<Assembly> Checked =
        new(() => GeneratorDiagnosticsTests.CompileAndLoad("[assembly: TightPack.TightPackNullChecks]", Types));

    private static readonly Lazy<Assembly> Unchecked =
        new(() => GeneratorDiagnosticsTests.CompileAndLoad("", Types));

    [TestMethod]
    [DataRow("Blitted", new byte[] { 255 })]
    [DataRow("Plain", new byte[] { 255 })]
    [DataRow("TolerantStruct", new byte[] { 255 })]
    [DataRow("StructList", new byte[] { 1, 1, 0, 0, 0, 255 })]
    [DataRow("Strings", new byte[] { 2, 255, 255, 255, 255, 0, 0, 0, 0 })]
    [DataRow("Lists", new byte[] { 1, 255, 255, 255, 255 })]
    [DataRow("Nested", new byte[] { 1, 255 })]
    [DataRow("Constructed", new byte[] { 1, 255, 255, 255, 255 })]
    [DataRow("InlineTuple", new byte[] { 1, 7, 0, 0, 0, 255, 255, 255, 255, 0, 0, 0, 0 })]
    [DataRow("FormatterTuple", new byte[] { 1, 0, 0, 0, 0, 255, 255, 255, 255 })]
    [DataRow("Evolved", new byte[] { 2, 4, 7, 0, 0, 0, 4, 255, 255, 255, 255 })]
    [DataRow("Evolved", new byte[] { 1, 4, 7, 0, 0, 0 })]
    [DataRow("Link", new byte[] { 1, 0, 1, 255 })]
    [DataRow("Names", new byte[] { 1, 0, 0, 0, 255, 255, 255, 255 })]
    public void DisallowedNull_ThrowsOnlyWhenEnabled(string type, byte[] bytes)
    {
        Read(Unchecked.Value, type, bytes);

        TightPackSerializationException exception = Assert.ThrowsExactly<TightPackSerializationException>(
            () => Read(Checked.Value, type, bytes)
        );
        StringAssert.Contains(exception.Message, "null");
    }

    [TestMethod]
    [DataRow("Blitted", new byte[] { 1, 7, 0, 0, 0 })]
    [DataRow("Plain", new byte[] { 2, 255, 255, 255, 255, 7, 0, 0, 0 })]
    [DataRow("MaybeStruct", new byte[] { 1, 0 })]
    [DataRow("StructList", new byte[] { 1, 255, 255, 255, 255 })]
    [DataRow("Strings", new byte[] { 2, 0, 0, 0, 0, 255, 255, 255, 255 })]
    [DataRow("InlineTuple", new byte[] { 1, 7, 0, 0, 0, 0, 0, 0, 0, 255, 255, 255, 255 })]
    [DataRow("FormatterTuple", new byte[] { 1, 255, 255, 255, 255, 0, 0, 0, 0 })]
    [DataRow("Evolved", new byte[] { 2, 4, 7, 0, 0, 0, 4, 0, 0, 0, 0 })]
    [DataRow("Oblivious", new byte[] { 1, 255, 255, 255, 255 })]
    public void AllowedNull_IsReadAndRoundTripsWhenEnabled(string type, byte[] bytes)
    {
        object? value = Read(Checked.Value, type, bytes);

        CollectionAssert.AreEqual(
            bytes,
            TightPackSerializer.SerializeUntyped(Checked.Value.GetType("Probe." + type, true)!, value)
        );
    }

    private static object? Read(Assembly assembly, string type, byte[] bytes)
    {
        object? value = null;
        TightPackSerializer.DeserializeUntyped(assembly.GetType("Probe." + type, true)!, bytes, ref value);

        return value;
    }
}
