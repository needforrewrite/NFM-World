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
}
