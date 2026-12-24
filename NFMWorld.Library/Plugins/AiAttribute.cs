using System.Diagnostics.CodeAnalysis;
using NFMWorld.PluginSystem;

namespace NFMWorldLibrary.Plugins;

// Only ever reached through reflection, from an assembly loaded at run time, so a trimmed
// build has no static evidence that anything uses it. Without the annotation the trimmer
// removes its constructor and properties and the plugin fails with "Method not found".

[AttributeUsage(AttributeTargets.Assembly)]
[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)]
[PluginVisible(Visible.IncludingAllMembersOfType)]
public class AiAttribute : Attribute
{
    public required string Name { get; set; }
    public string Description { get; set; } = "";
}

/// <summary>A setting an AI reads from <c>PluginAi.Parameters</c>.</summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)]
[PluginVisible(Visible.IncludingAllMembersOfType)]
public class AiParameterAttribute(string name) : Attribute
{
    public string Name { get; } = name;
    public string Description { get; set; } = "";

    /// <summary>The accepted values, or empty for free input.</summary>
    public string[] Values { get; set; } = [];

    /// <summary>The value is a comma-separated list of ids of the stage's camp spots.</summary>
    public bool CampSpots { get; set; }

    /// <summary>Smallest useful number. With <see cref="Max"/>, the campaign editor shows a slider.</summary>
    public double Min { get; set; } = double.NaN;

    /// <summary>Largest useful number.</summary>
    public double Max { get; set; } = double.NaN;

    /// <summary>Slider step. A whole number keeps the setting an integer.</summary>
    public double Increment { get; set; } = 1;

    /// <summary>What the AI uses when the setting is absent; the slider rests there. Optional.</summary>
    public double Default { get; set; } = double.NaN;
}
