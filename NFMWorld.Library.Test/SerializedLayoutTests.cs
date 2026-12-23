using System.Reflection;
using NFMWorldLibrary;
using TightPack;

namespace NFMWorld.Library.Test;

/// <summary>Layout mistakes that make files from an earlier release unreadable.</summary>
[TestClass]
public class SerializedLayoutTests
{
    [TestMethod]
    public void TightPackOrders_AreUniquePerType()
    {
        const BindingFlags members = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        var duplicates = typeof(StageLoader).Assembly.GetTypes()
            .SelectMany(type => type.GetMembers(members)
                .Where(member => member is FieldInfo or PropertyInfo)
                .Select(member => member.GetCustomAttribute<TightPackOrderAttribute>()?.Order)
                .Where(order => order is not null)
                .GroupBy(order => order)
                .Where(group => group.Count() > 1)
                .Select(group => $"{type.Name}: order {group.Key}")
            )
            .ToArray();

        Assert.IsEmpty(duplicates, string.Join(", ", duplicates));
    }

    // v0.7.90 appended Drowned to the frame flags without a version bump.
    [TestMethod]
    [DataRow(18)]
    [DataRow(19)]
    public void FrameFlags_FromEitherSideOfV0790_AreRead(int members)
    {
        var flags = default(CarFrame.BitFlags);
        flags.Up = true;
        flags[3] = true;
        var bytes = TightPackSerializer.Serialize(in flags);
        Assert.AreEqual(19, bytes[0]);

        bytes[0] = (byte)members;
        var result = default(CarFrame.BitFlags);
        var read = TightPackSerializer.Deserialize(bytes.AsSpan(0, bytes.Length - (19 - members)), ref result);

        Assert.AreEqual(bytes.Length - (19 - members), read);
        Assert.AreEqual(flags.Values.Value, result.Values.Value);
    }
}
