using System.Buffers;
using NFMWorldLibrary.Gamemodes.DotNet;
using NFMWorldLibrary.Plugins;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Library.Test;

/// <summary>
/// Loads the compiled gamemode plugins the way the game does.
///
/// The failure this is most worth guarding is assembly identity: the plugins ship as
/// <c>gamemode.dll</c> in folders named for the gamemode, so an over-eager
/// <c>AssemblyName</c> would make every plugin the same assembly and the second one
/// loaded in a session would be rejected. Distinct identities are asserted below.
///
/// The tests run against the copies in this project's own output, which the gamemode
/// build target places there - so a wiring regression fails the suite rather than
/// surfacing as an unloaded gamemode in game.
/// </summary>
[TestClass]
public class GamemodePluginTests
{
    private static string OutputRoot => AppContext.BaseDirectory;

    private static GamemodePlugin? Load(string id)
    {
        NFMWorldLibrary.TheVFS.VFS.MountDirectory(OutputRoot);

        return GamemodePlugin.Load(id, $"data/gamemodes/{id}/gamemode.dll");
    }

    [TestMethod]
    public void Load_PvpPlugin_ReadsAssemblyAttributes()
    {
        var plugin = Load("nfmm/pvp");

        Assert.IsNotNull(plugin);
        Assert.AreEqual("nfmm/pvp", plugin.Id);
        Assert.AreEqual("PvP", plugin.Name);
        Assert.IsTrue(!string.IsNullOrWhiteSpace(plugin.Description));
        Assert.IsTrue(plugin.HasServerGamemode);
    }

    [TestMethod]
    public void Load_TimeTrialPlugin_ReadsAssemblyAttributes()
    {
        var plugin = Load("nfmm/timetrial");

        Assert.IsNotNull(plugin);
        Assert.AreEqual("nfmm/timetrial", plugin.Id);
        Assert.AreEqual("Time Trial", plugin.Name);
        Assert.IsTrue(plugin.HasServerGamemode);
    }

    [TestMethod]
    public void Load_DeathmatchPlugin_ReadsAssemblyAttributes()
    {
        var plugin = Load("nfmm/deathmatch");

        Assert.IsNotNull(plugin);
        Assert.AreEqual("nfmm/deathmatch", plugin.Id);
        Assert.AreEqual("Deathmatch", plugin.Name);
        Assert.IsTrue(!string.IsNullOrWhiteSpace(plugin.Description));
        Assert.IsTrue(plugin.HasServerGamemode);
    }

    [TestMethod]
    public void DeathmatchPlugin_DeclaresTimeAndRespawnDefaults()
    {
        NFMWorldLibrary.TheVFS.VFS.MountDirectory(OutputRoot);

        var fields = GamemodeCatalog.ConfigFields("nfmm/deathmatch");

        Assert.IsTrue(fields.Any(field => field.Name == "minutes" && field.Choices[0].Value == "5"));
        Assert.IsTrue(fields.Any(field => field.Name == "respawn" && field.Choices[0].Value == "5"));
    }

    [TestMethod]
    public void Load_RocketPlugin_ReadsAssemblyAttributes()
    {
        var plugin = Load("nfmm/rocket");

        Assert.IsNotNull(plugin);
        Assert.AreEqual("nfmm/rocket", plugin.Id);
        Assert.AreEqual("Rocket Madness", plugin.Name);
        Assert.IsTrue(!string.IsNullOrWhiteSpace(plugin.Description));
        // A scored gamemode: it ships a server side, because completion is tracked server-side.
        Assert.IsTrue(plugin.HasServerGamemode);
    }

    /// <summary>
    /// Both plugins ship with the same file name, so they must not share an
    /// assembly identity - the runtime refuses to load a second assembly under one
    /// identity, which would make the second gamemode of a session unusable.
    /// </summary>
    [TestMethod]
    public void Load_EveryGamemodePlugin_GetsADistinctAssembly()
    {
        var pvp = Load("nfmm/pvp");
        var deathmatch = Load("nfmm/deathmatch");
        var timeTrial = Load("nfmm/timetrial");
        var rocket = Load("nfmm/rocket");

        Assert.IsNotNull(pvp);
        Assert.IsNotNull(deathmatch);
        Assert.IsNotNull(timeTrial);
        Assert.IsNotNull(rocket);

        var plugins = new[] { pvp, deathmatch, timeTrial, rocket };
        var names = plugins.Select(p => p.Assembly.GetName().Name).ToArray();
        Assert.AreEqual(names.Length, names.Distinct(StringComparer.Ordinal).Count());
        Assert.AreEqual(names.Length, plugins.Select(p => p.Assembly).Distinct().Count());
    }

    /// <summary>
    /// A gamemode package is a radpack carrying one assembly. It is loaded through the same
    /// sandbox and reflection path as a loose DLL, and a loose DLL wins when both exist.
    /// </summary>
    [TestMethod]
    public void Load_GamemodePackage_ConstructsThePlugin()
    {
        NFMWorldLibrary.TheVFS.VFS.MountDirectory(OutputRoot);

        var packageDirectory = Path.Combine(OutputRoot, "data", "gamemodes", "package-test");
        Directory.CreateDirectory(packageDirectory);
        var packagePath = Path.Combine(packageDirectory, "gamemode.radpack");

        try
        {
            var assembly = File.ReadAllBytes(Path.Combine(OutputRoot, "data", "gamemodes", "nfmm", "pvp", "gamemode.dll"));
            var writer = new ArrayBufferWriter<byte>();
            RadpackSerializer.Serialize(
                new RadpackGamemode
                {
                    Metadata = new RadpackMetadata
                    {
                        Name = "packaged pvp",
                        CreationDate = DateTimeOffset.UnixEpoch,
                        Type = RadpackType.GamemodePackage
                    },
                    Assembly = assembly
                },
                writer
            );
            File.WriteAllBytes(packagePath, writer.WrittenSpan.ToArray());

            var plugin = GamemodePlugin.Load(
                "package/pvp",
                "data/gamemodes/package-test/gamemode.dll",
                "data/gamemodes/package-test/gamemode.radpack"
            );

            Assert.IsNotNull(plugin);
            Assert.AreEqual("PvP", plugin.Name);
            Assert.IsTrue(plugin.HasServerGamemode);
            plugin.Unload();
        }
        finally
        {
            if (Directory.Exists(packageDirectory))
                Directory.Delete(packageDirectory, recursive: true);
        }
    }

    [TestMethod]
    public void Load_MissingFile_ReturnsNull()
    {
        Assert.IsNull(Load("nfmm/nonexistent"));
    }

    [TestMethod]
    public void Load_PvpPlugin_ReadsConfigSchema()
    {
        var plugin = Load("nfmm/pvp");

        Assert.IsNotNull(plugin);

        var property = plugin.ConfigProperties.Single(p => p.Name == "constraint");
        Assert.AreEqual(typeof(string), property.Type);
        Assert.AreEqual("Type", property.Label);

        CollectionAssert.AreEqual(
            new[] { "racing", "wasting", "both" },
            property.Options.Select(o => o.Value).ToArray()
        );

        var walls = plugin.ConfigProperties.Single(p => p.Name == "walls");
        Assert.AreEqual(typeof(string), walls.Type);
        Assert.AreEqual("Converging walls", walls.Label);
        CollectionAssert.AreEqual(
            new[] { "off", "1", "2", "3", "4", "5", "6", "7", "8", "9", "10" },
            walls.Options.Select(o => o.Value).ToArray()
        );

        var laps = plugin.ConfigProperties.Single(p => p.Name == "laps");
        Assert.AreEqual("stage", laps.Options[0].Value);
        Assert.AreEqual("20", laps.Options[^1].Value);
        Assert.AreEqual("constraint", laps.VisibleWhenProperty);
        Assert.AreEqual("wasting", laps.VisibleWhenValue);
        Assert.IsTrue(laps.InvertVisibility);

        var fixing = plugin.ConfigProperties.Single(p => p.Name == "fixing");
        CollectionAssert.AreEqual(new[] { "unlimited", "limited", "none" }, fixing.Options.Select(o => o.Value).ToArray());

        var fixLimit = plugin.ConfigProperties.Single(p => p.Name == "fix_limit");
        Assert.AreEqual(typeof(int), fixLimit.Type);
        Assert.AreEqual("fixing", fixLimit.VisibleWhenProperty);
        Assert.AreEqual("limited", fixLimit.VisibleWhenValue);
        Assert.AreEqual("3", fixLimit.Options[0].Value);
        CollectionAssert.AreEquivalent(
            Enumerable.Range(1, 10).Select(value => value.ToString()).ToArray(),
            fixLimit.Options.Select(option => option.Value).ToArray()
        );
    }

    [TestMethod]
    public void Load_TimeTrialPlugin_HasNoConfigProperties()
    {
        var plugin = Load("nfmm/timetrial");

        Assert.IsNotNull(plugin);
        Assert.IsEmpty(plugin.ConfigProperties);
    }

    /// <summary>
    /// A gamemode that ships both a plugin and Luau scripts (every gamemode does
    /// right now) resolves to the plugin - that is the whole point of the port.
    /// </summary>
    [TestMethod]
    public void Resolver_PrefersPlugin_OverLuauScripts()
    {
        Load("nfmm/pvp");

        var factory = NFMWorldLibrary.Multiplayer.GamemodeFactory.Create(
            "nfmm/pvp",
            new Dictionary<string, object> { ["constraint"] = "both" }
        );

        Assert.IsInstanceOfType<NativeGamemodeFactory>(factory);
    }

    [TestMethod]
    public void Resolver_CarriesConfigIntoTheGamemode()
    {
        Load("nfmm/pvp");

        var factory = (NativeGamemodeFactory)NFMWorldLibrary.Multiplayer.GamemodeFactory.Create(
            "nfmm/pvp",
            new Dictionary<string, object> { ["constraint"] = "both" }
        );

        Assert.IsNotNull(factory);
        Assert.AreEqual("nfmm/pvp", factory.GamemodeId);
        Assert.IsTrue(factory.HasServerGamemode);
    }
}
