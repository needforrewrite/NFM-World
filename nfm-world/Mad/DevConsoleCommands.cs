using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Gameplay;
using NFMWorld.UI;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Gamemodes.RaceHost;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Util;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using Logging = NFMWorldLibrary.Logging;

namespace NFMWorld;

public static class DevConsoleCommands
{
    private static readonly DistantOutlineBehavior[] DistantOutlineBehaviors = Enum.GetValues<DistantOutlineBehavior>();

    public static void RegisterAll(DevConsole console)
    {
        // TODO: map, car, go_tt, etc will break campaign flow (because they do not hook existing events) and so should
        //       be debug-only or implemented in a way that does not require setting the phase

        // general
        console.RegisterCommand("help", (c, args) => PrintHelp(c));
        console.RegisterCommand("version", (c, args) => PrintVersion());
        console.RegisterCommand("clear", (c, args) => ClearLog(c));
        console.RegisterCommand("speed", SetSpeed);
        console.RegisterCommand("map", LoadStage);
        console.RegisterCommand("setpos", SetPos);
        console.RegisterCommand("create", CreateObject);
        console.RegisterCommand("reset", (c, args) => ResetCar(c));
        console.RegisterCommand("exit", (c, args) => ExitApplication(c));
        console.RegisterCommand("quit", (c, args) => ExitApplication(c));
        console.RegisterCommand("fov", SetFov);
        console.RegisterCommand("followy", SetFollowY);
        console.RegisterCommand("followz", SetFollowZ);
        console.RegisterCommand("car", SwitchCar);
        console.RegisterCommand("breakx", BreakX);
        console.RegisterCommand("breaky", BreakY);
        console.RegisterCommand("breakz", BreakZ);
        console.RegisterCommand("waste", WastePlayer);
        console.RegisterCommand("tune", TuneGamemode);
        DevPluginCommands.Register(console);

        // rendering
        console.RegisterCommand("r_frametrace", SetFrameTrace);
        console.RegisterCommand("r_blackpoint", SetBlackPoint);
        console.RegisterCommand("r_whitepoint", SetWhitePoint);
        console.RegisterCommand("r_outline_mode", SetOutlineMode);
        console.RegisterCommand("r_displaytrackers", (c, args) => GameSparker.devRenderTrackers = !GameSparker.devRenderTrackers);
        console.RegisterCommand("r_ainav", SetAiNav);
        console.RegisterCommand(
            "r_debugdisplay",
            (c, _) =>
            {
                BaseStageRenderingPhase.DebugDisplay = !BaseStageRenderingPhase.DebugDisplay;
                Logging.Info(BaseStageRenderingPhase.DebugDisplay.ToString());
            }
        );

        // gamemode
        console.RegisterCommand(
            "go_lua",
            (c, args) =>
            {
                if (args.Length < 1)
                {
                    Logging.Info("Usage: go_lua <script_path> (relative to data/gamemodes/)");

                    return;
                }

                if (GameSparker.CurrentPhase is RacePhase inRacePhase)
                {
                    var factory = GamemodeFactory.Create(args[0]);
                    var inRace = new RacePhase(
                        inRacePhase.StageName!,
                        factory,
                        inRacePhase.Players,
                        LocalRaceHost.CreateDeferred(
                            inRacePhase.StageName!,
                            factory,
                            new ClientGamemodeParameters { Players = inRacePhase.Players }
                        )
                    );
                    inRace.Exited += (sender, args2) => { GameSparker.PopGroup(PhaseManager.Groups.Event); };
                    GameSparker.SetPhase(inRace);
                }
            }
        );
        console.RegisterCommand("disconnect", (c, args) => Disconnect(c));
        console.RegisterCommand("server", SelectServer, hidden: true);

        //ui
        console.RegisterCommand("ui_open_devcam", (c, args) => ToggleCameraSettings(c));
        console.RegisterCommand("ui_open_devmsg", ShowMessageTest);
        console.RegisterCommand("ui_test_notification", ShowNotificationTest);
        console.RegisterCommand("profile_frames", (_, _) => _ = CaptureFramesAsync());

        console.RegisterCommand("music_remastered", RemasteredMusic);

#if DEBUG
        console.RegisterCommand(
            "fix",
            (c, args) =>
            {
                if (GameSparker.CurrentPhase is RacePhase inRacePhase && inRacePhase.ClientCar is { } car)
                {
                    car.Fix();
                }
            }
        );
        console.RegisterCommand("unlock_cosmetics", (_, _) => Accounts.CosmeticInventory.ToggleEverything());
        console.RegisterCommand("html_test", (console, args) => GameSparker.PushPhase(new XamlTestPhase()));
        console.RegisterCommand("yoga_test", (console, args) => GameSparker.PushPhase(new YogaTestPhase()));
        console.RegisterCommand("yoga_reload", (console, args) => GameSparker.UiRenderer?.Reload());
#endif

        //cheats
        //console.RegisterCommand("sv_cheats", SVCheats);
        //console.RegisterCommand("god", Godmode);

        //im sobbing
        console.RegisterCommand("calc", (c, args) => OpenCalculator(c));

        // argument autocompleters
        // car command: only autocomplete first argument (position 0)
        console.RegisterArgumentAutocompleter(
            "car",
            (args, position) =>
                position == 0
                    ? BackendGameSparker.cars.Values.SelectMany(i => i).Select(a => a.FileName).ToArray()
                    : []
        );

        // create command: only autocomplete first argument (position 0) - the stage/road name
        console.RegisterArgumentAutocompleter(
            "create",
            (args, position) =>
                position == 0
                    ? BackendGameSparker.stage_parts.Select(part => part.FileName)
                        .Concat(BackendGameSparker.vendor_stage_parts.Select(part => part.FileName))
                        .Concat(BackendGameSparker.user_stage_parts.Select(part => part.FileName))
                        .ToArray()
                    : []
        );

        // map command: only autocomplete first argument (position 0)
        console.RegisterArgumentAutocompleter(
            "map",
            (args, position) =>
                position == 0 ? GameSparker.GetAvailableStages() : []
        );

        console.RegisterArgumentAutocompleter(
            "r_outline_mode",
            (args, position) =>
                position == 0
                    ? ["next", "prev", "distance", "distance_cutoff", "classic", "always", "hide"]
                    : []
        );
    }

    private static void SetOutlineMode(DevConsole console, string[] args)
    {
        if (args.Length == 0)
        {
            LogOutlineMode();
            Logging.Info("Usage: r_outline_mode <next|prev|distance|distance_cutoff|classic|always|hide|0-4>");

            return;
        }

        if (!TryParseOutlineMode(args[0], out var behavior))
        {
            Logging.Info("Usage: r_outline_mode <next|prev|distance|distance_cutoff|classic|always|hide|0-4>");

            return;
        }

        World.DistantOutlineBehavior = behavior;
        LogOutlineMode();
    }

    private static void LogOutlineMode()
    {
        Logging.Info(
            $"Distant outline mode={World.DistantOutlineBehavior} value={(int)World.DistantOutlineBehavior} "
            + $"half={World.OutlineThickness:0.###} classicCutoff={World.OutlineClassicCutoffDistance:0.###} "
            + $"falloffStart={World.OutlineFalloffStartDistance:0.###} min={World.OutlineMinimumVisibleThickness:0.###} "
            + $"linearFade={World.OutlineLinearFadeDistance:0.###}"
        );
    }

    private static bool TryParseOutlineMode(string value, out DistantOutlineBehavior behavior)
    {
        if (value.Equals("next", StringComparison.OrdinalIgnoreCase))
        {
            behavior = GetAdjacentOutlineMode(1);

            return true;
        }

        if (value.Equals("prev", StringComparison.OrdinalIgnoreCase))
        {
            behavior = GetAdjacentOutlineMode(-1);

            return true;
        }

        if (int.TryParse(value, out var numeric) && Enum.IsDefined(typeof(DistantOutlineBehavior), numeric))
        {
            behavior = (DistantOutlineBehavior)numeric;

            return true;
        }

        switch (value.ToLowerInvariant())
        {
            case "distance":
            case "distance_falloff":
                behavior = DistantOutlineBehavior.DistanceFalloff;

                return true;
            case "distance_cutoff":
            case "distance_falloff_with_cutoff":
                behavior = DistantOutlineBehavior.DistanceFalloffWithCutoff;

                return true;
            case "classic":
            case "classic_cutoff":
            case "nfm":
                behavior = DistantOutlineBehavior.ClassicCutoff;

                return true;
            case "always":
            case "always_render":
                behavior = DistantOutlineBehavior.AlwaysRender;

                return true;
            case "hide":
            case "hide_outlines":
            case "off":
                behavior = DistantOutlineBehavior.HideOutlines;

                return true;
            default:
                behavior = default;

                return false;
        }
    }

    private static DistantOutlineBehavior GetAdjacentOutlineMode(int offset)
    {
        var currentIndex = Array.IndexOf(DistantOutlineBehaviors, World.DistantOutlineBehavior);

        if (currentIndex < 0)
            return DistantOutlineBehaviors[0];

        var nextIndex = (currentIndex + offset + DistantOutlineBehaviors.Length) % DistantOutlineBehaviors.Length;

        return DistantOutlineBehaviors[nextIndex];
    }

    private static void RemasteredMusic(DevConsole console, string[] args)
    {
        GameSparker.UseRemasteredMusic = !GameSparker.UseRemasteredMusic;
        Logging.Info($"Remastered music is now {(GameSparker.UseRemasteredMusic ? "enabled" : "disabled")}.");
        Logging.Info("Change stage for the change to teka effect.");
    }

    private static void WastePlayer(DevConsole console, string[] args)
    {
        if (GameSparker.CurrentPhase is RacePhase inRacePhase)
        {
            inRacePhase.GetCarVisual(0).VisuallyWasted = true;
        }
    }

    private static void SelectServer(DevConsole console, string[] args)
    {
        if (OperatingSystem.IsBrowser())
        {
            Logging.Info("Server switching is available in the desktop client.");

            return;
        }

        var environment = args.Length == 1 ? args[0].ToLowerInvariant() : "";

        if (environment is not ("live" or "dev" or "default"))
        {
            Logging.Info($"Current archive: {ArchiveEndpoint.Url}. Lobby: {LobbyEndpoint.Host}:{LobbyEndpoint.Port}.");
            Logging.Info("Usage: server <live|dev|default>");

            return;
        }

        if (GameSparker.CurrentPhase is not MainMenuPhase)
        {
            Logging.Info("Return to the main menu before switching server environments.");

            return;
        }

        Logging.Info($"Restarting NFM World with server environment '{environment}'.");
        GameSparker.Game.Restart(environment);
    }

    private static void Connect(DevConsole console, string[] args)
    {
        if (args.Length < 1)
        {
            Logging.Info(
                "Connect to a lobby. Usage: connect <host> [port] [ws|wss] "
                + $"(default {LobbyEndpoint.Host}:{LobbyEndpoint.Port}; remote hosts use wss)"
            );

            return;
        }

        if (args.Length < 2 || !ushort.TryParse(args[1], out ushort port))
            port = LobbyEndpoint.Port;

        var insecure = args.Length >= 3
            ? args[2].Equals("ws", StringComparison.OrdinalIgnoreCase)
            : LobbyConnection.IsLocal(args[0]);

        if (!LobbyConnection.TryOpen(args[0], port, insecure, out var error))
            Logging.Info(error);
    }

    private static void BreakX(DevConsole console, string[] args)
    {
        if (args.Length < 1 || !float.TryParse(args[0], out float amount))
        {
            amount = 150;
        }

        if (GameSparker.CurrentPhase is not RacePhase inRacePhase || inRacePhase.ClientCar is not { } car)
            return;

        var visual = inRacePhase.GetCarVisual(0);
        var stats = car.Stats;
        MeshDamage.DamageX(stats, car, visual, 0, amount);
        MeshDamage.DamageX(stats, car, visual, 1, amount);
        MeshDamage.DamageX(stats, car, visual, 2, amount);
        MeshDamage.DamageX(stats, car, visual, 3, amount);
    }

    private static void BreakY(DevConsole console, string[] args)
    {
        if (args.Length < 1 || !float.TryParse(args[0], out float amount))
        {
            amount = 150;
        }

        if (GameSparker.CurrentPhase is not RacePhase inRacePhase || inRacePhase.ClientCar is not { } car)
            return;

        var visual = inRacePhase.GetCarVisual(0);
        var stats = car.Stats;
        var nbsq = 0;
        var squash = car.CarPhysics.RoofDamage;
        var mtouch = car.CarPhysics.Mtouch;
        MeshDamage.DamageY(stats, car, visual, 0, amount, mtouch, ref nbsq, ref squash);
        MeshDamage.DamageY(stats, car, visual, 1, amount, mtouch, ref nbsq, ref squash);
        MeshDamage.DamageY(stats, car, visual, 2, amount, mtouch, ref nbsq, ref squash);
        MeshDamage.DamageY(stats, car, visual, 3, amount, mtouch, ref nbsq, ref squash);
    }

    private static void BreakZ(DevConsole console, string[] args)
    {
        if (args.Length < 1 || !float.TryParse(args[0], out float amount))
        {
            amount = 150;
        }

        if (GameSparker.CurrentPhase is not RacePhase inRacePhase || inRacePhase.ClientCar is not { } car)
            return;

        var visual = inRacePhase.GetCarVisual(0);
        var stats = car.Stats;
        MeshDamage.DamageZ(stats, car, visual, 0, amount);
        MeshDamage.DamageZ(stats, car, visual, 1, amount);
        MeshDamage.DamageZ(stats, car, visual, 2, amount);
        MeshDamage.DamageZ(stats, car, visual, 3, amount);
    }

    private static void SetBlackPoint(DevConsole console, string[] args)
    {
        if (args.Length < 1 || !float.TryParse(args[0], out var blackPoint))
        {
            Logging.Info("Usage: r_blackpoint <value>");

            return;
        }

        World.BlackPoint = blackPoint;
        Logging.Info($"Set black point to {blackPoint}");
    }

    private static void SetWhitePoint(DevConsole console, string[] args)
    {
        if (args.Length < 1 || !float.TryParse(args[0], out var whitePoint))
        {
            Logging.Info("Usage: r_whitepoint <value>");

            return;
        }

        World.WhitePoint = whitePoint;
        Logging.Info($"Set white point to {whitePoint}");
    }

    private static void SetAiNav(DevConsole console, string[] args)
    {
        if (args.Length < 1)
        {
            Logging.Info("Usage: r_ainav off|all|<slot>");

            return;
        }

        if (args[0] == "off")
        {
            GameSparker.AiNavSelection = -1;

            return;
        }

        if (args[0] == "all")
        {
            GameSparker.AiNavSelection = -2;

            return;
        }

        if (int.TryParse(args[0], out var slot) && slot >= 0)
        {
            GameSparker.AiNavSelection = slot;

            return;
        }

        Logging.Info("Usage: r_ainav off|all|<slot>");
    }

    private static void SetFrameTrace(DevConsole console, string[] args)
    {
        if (args.Length < 1 || !int.TryParse(args[0], out var isDeveloper))
        {
            isDeveloper = !FrameTrace.IsEnabled ? 1 : 0;
        }

        FrameTrace.IsEnabled = isDeveloper != 0;
        Logging.Info($"Frame trace {(FrameTrace.IsEnabled ? "enabled" : "disabled")}");
    }

    private static void OpenCalculator(DevConsole console)
    {
        Logging.Info("F@cked by SkyBULLET!");
        System.Diagnostics.Process.Start("calc.exe");
    }

    private static void ToggleCameraSettings(DevConsole console)
    {
        console.ToggleCameraSettings();
        Logging.Info("Camera settings window toggled");
    }

    private static void PrintVersion()
    {
        var assembly = Assembly.GetEntryAssembly() ?? typeof(GameSparker).Assembly;
        var build = BuildInformation.Read(assembly);
        Logging.Info(GameSparker.version);
        Logging.Info($"Branch: {build.Branch}");
        Logging.Info($"Commit: {build.Commit}");
        var date = build.BuiltAtUtc?.ToString("MMM dd yyyy 'UTC'", CultureInfo.InvariantCulture) ?? "unknown";
        var number = build.BuildNumber?.ToString(CultureInfo.InvariantCulture) ?? "unknown";
        Logging.Info($"Protocol version {Protocol.Version}");
        Logging.Info($"Exe version: {GameSparker.ExeVersion}");
        Logging.Info($"Exe build: {date} (build {number})");
        Logging.Info($"Configuration: {build.Configuration}, target: {build.TargetFramework}, RID: {build.RuntimeIdentifier}");
        Logging.Info($"Renderer: {GameSparker.GraphicsDevice?.GetType().FullName ?? "not initialized"}");
        Logging.Info($"Runtime: {RuntimeInformation.FrameworkDescription} ({RuntimeInformation.ProcessArchitecture})");
        Logging.Info($"Platform: {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})");
    }

    private static void PrintHelp(DevConsole console)
    {
        Logging.Info("Available commands:");

        foreach (var command in console.GetCommandNames())
        {
            Logging.Info($"- {command}");
        }
    }

    private static async Task CaptureFramesAsync()
    {
        if (FrameProfile.Enabled)
            return;

        Logging.Info("Close the console. Capturing 120 frames in one second.");
        await Task.Delay(1000);
        await LoadingWork.NextFrame;

        if (FrameProfile.Enabled)
            return;

        FrameProfile.Start(120);
        while (FrameProfile.Enabled)
            await LoadingWork.NextFrame;
        Logging.Info(FrameProfile.Report());
    }

    private static void ClearLog(DevConsole console)
    {
        console.ClearLog();
    }

    private static void SetSpeed(DevConsole console, string[] args)
    {
        if (args.Length < 1 || !float.TryParse(args[0], out var speed))
        {
            Logging.Info("Usage: speed <value>");

            return;
        }

        if (GameSparker.CurrentPhase is RacePhase inRacePhase && inRacePhase.ClientCar is { } car)
        {
            car.CarPhysics.Speed = (fix64)speed;
        }

        Logging.Info($"Set player car speed to {speed}");
    }

    private static void ResetCar(DevConsole console)
    {
        if (GameSparker.CurrentPhase is not RacePhase inRacePhase || inRacePhase.ClientCar is not { } originalCar)
            return;

        if (inRacePhase.GamemodeInstance is BaseClientGamemode gm)
            gm.ClientPlayer.Car = new BackendCar(originalCar.Rad, 0, 0, 0, true);

        Logging.Info("Position reset");
    }

    private static void ExitApplication(DevConsole console)
    {
        Logging.Info("Exiting application...");
        System.Environment.Exit(0); // Terminates the application
    }

    /// <summary>
    /// Live feel-tuning for gamemode arcade values (e.g. Rocket's jump/boost/air-yaw), without a
    /// rebuild or a race restart: "tune" lists the current values, "tune <name> <value>" sets
    /// one. The gamemode type lives in a plugin assembly the host does not reference, so the
    /// values are reached reflectively through its Tuning object.
    /// </summary>
    private static void TuneGamemode(DevConsole console, string[] args)
    {
        if (GameSparker.CurrentPhase is not RacePhase inRacePhase)
        {
            Logging.Info("Not in a race.");

            return;
        }

        var gamemode = inRacePhase.GamemodeInstance;
        var tuning = gamemode?.GetType().GetProperty("Tuning")?.GetValue(gamemode);

        if (tuning is null)
        {
            Logging.Info($"Gamemode '{gamemode?.GetType().Name ?? "none"}' has no tuning values.");

            return;
        }

        if (args.Length == 0)
        {
            Logging.Info($"{gamemode!.GetType().Name} tuning (tune <name> <value>):");
            foreach (var entry in tuning.GetType().GetFields())
                Logging.Info($"- {entry.Name} = {entry.GetValue(tuning)}");

            return;
        }

        var name = args[0];
        var field = tuning.GetType().GetField(name);

        if (field is null)
        {
            Logging.Info($"Unknown tuning value '{name}'.");

            return;
        }

        if (args.Length < 2
            || !double.TryParse(args[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
        {
            Logging.Info($"Usage: tune {name} <number> (current: {field.GetValue(tuning)})");

            return;
        }

        field.SetValue(tuning, value);
        Logging.Info($"{name} = {value}");
    }

    private static void SetPos(DevConsole console, string[] args)
    {
        if (args.Length < 3
            || !int.TryParse(args[0], out var x)
            || !int.TryParse(args[1], out var y)
            || !int.TryParse(args[2], out var z))
        {
            Logging.Info("Usage: setpos <x> <y> <z>");

            return;
        }

        if (GameSparker.CurrentPhase is RacePhase inRacePhase && inRacePhase.ClientCar is { } mesh)
        {
            mesh.Position = new f64Vector3(x, y, z);
            Logging.Info($"Teleported player to ({x}, {y}, {z})");
        }
    }

    private static void CreateObject(DevConsole console, string[] args)
    {
        if (args.Length < 5
            || !int.TryParse(args[1], out var x)
            || !int.TryParse(args[2], out var y)
            || !int.TryParse(args[3], out var z)
            || !int.TryParse(args[4], out var r))
        {
            Logging.Info("Usage: create <object_name> <x> <y> <z> <r>");

            return;
        }

        var objectName = args[0];

        if (GameSparker.CurrentPhase is RacePhase { CurrentStage.Backend: { } backend })
        {
            backend.CreateObject(objectName, x, y, z, r);
        }
        else
        {
            Logging.Info("Not in game.");
        }
    }

    private static void LoadStage(DevConsole console, string[] args)
    {
        if (args.Length < 1)
        {
            Logging.Info("Usage: map <stage_file>");

            return;
        }

        var stageName = args[0];

        if (GameSparker.CurrentPhase is RacePhase inRacePhase)
        {
            if (!TheVFS.VFS.FileExists($"data/stages/{stageName}.txt")
                && !TheVFS.VFS.FileExists($"data/stages/{stageName}.radpack"))
            {
                Logging.Warning($"Stage '{stageName}' not found. Keeping the current stage.");

                return;
            }

            Logging.Info($"Switched to stage '{stageName}'");

            // A factory belongs to one run and releases what it loaded in End(), which the
            // phase being replaced calls on its way out - this frame, after the new phase is
            // already live. Sharing it would unload the gamemode's plugin out from under the
            // race that just started, so the new run gets its own. The config carries over,
            // including its absence: a Lua gamemode validates that every property it declares
            // was supplied, so an invented empty config is not the same as none.
            var config = inRacePhase.Gamemode.Config;
            var factory = config is null
                ? GamemodeFactory.Create(inRacePhase.Gamemode.GamemodeId)
                : GamemodeFactory.Create(inRacePhase.Gamemode.GamemodeId, config);

            var inRace = new RacePhase(
                stageName,
                factory,
                inRacePhase.Players,
                LocalRaceHost.CreateDeferred(stageName, factory, new ClientGamemodeParameters { Players = inRacePhase.Players })
            );
            inRace.Exited += (sender, args2) => { GameSparker.PopGroup(PhaseManager.Groups.Event); };
            GameSparker.SetPhase(inRace);
        }
    }

    private static void SwitchCar(DevConsole console, string[] args)
    {
        if (args.Length < 1)
        {
            Logging.Info("Usage: car <car_id>");

            return;
        }

        var carId = string.Join(" ", args);
        var (_, car) = BackendGameSparker.GetCar(carId);

        if (car == null)
        {
            Logging.Warning($"Car '{carId}' not found.");

            return;
        }

        if (GameSparker.CurrentPhase is RacePhase inRacePhase)
        {
            var newPlayers = inRacePhase.Players.Select(p => p.IsClientPlayer
                ? new ClientSidePlayerInfo
                {
                    CarName = car.FileName,
                    Color = p.Color,
                    PlayerName = p.PlayerName,
                    IsBot = p.IsBot,
                    IsClientPlayer = true
                }
                : p
            ).ToArray();
            // Its own factory, for the same reason as `map`: the phase being replaced
            // releases the shared one on its way out.
            var config = inRacePhase.Gamemode.Config;
            var factory = config is null
                ? GamemodeFactory.Create(inRacePhase.Gamemode.GamemodeId)
                : GamemodeFactory.Create(inRacePhase.Gamemode.GamemodeId, config);

            var inRace = new RacePhase(
                inRacePhase.StageName!,
                factory,
                newPlayers,
                LocalRaceHost.CreateDeferred(
                    inRacePhase.StageName!,
                    factory,
                    new ClientGamemodeParameters
                    {
                        Players = newPlayers
                    }
                )
            );
            inRace.Exited += (sender, args2) => { GameSparker.PopGroup(PhaseManager.Groups.Event); };
            GameSparker.SetPhase(inRace);
        }

        IBackend.Backend.StopAllSounds();

        Logging.Info($"Switched to car '{carId}'");
    }


    private static void SetFov(DevConsole console, string[] args)
    {
        if (args.Length < 1 || !float.TryParse(args[0], out var fov))
        {
            Logging.Info("Usage: fov <fov in degrees>");

            return;
        }

        CameraSettings.Fov = fov;
    }

    private static void SetFollowY(DevConsole console, string[] args)
    {
        if (args.Length < 1 || !int.TryParse(args[0], out var yoff))
        {
            Logging.Info("Usage: followy <yoff>");

            return;
        }

        FollowCamera.FollowYOffset = yoff;
    }

    private static void SetFollowZ(DevConsole console, string[] args)
    {
        if (args.Length < 1 || !int.TryParse(args[0], out var zoff))
        {
            Logging.Info("Usage: followz <zoff>");

            return;
        }

        FollowCamera.FollowZOffset = zoff;
    }

    private static void ShowNotificationTest(DevConsole console, string[] args)
    {
        var seconds = 5;

        if (args.Length > 1 || (args.Length == 1 && !int.TryParse(args[0], out seconds)) || seconds is < 0 or > 60)
        {
            Logging.Info("Usage: ui_test_notification [delay in seconds, 0–60]");

            return;
        }

        if (seconds > 0)
            Logging.Info($"Test notification in {seconds}s.");
        _ = ShowAfterDelay();

        async Task ShowAfterDelay()
        {
            if (seconds > 0)
            {
                await Task.Delay(TimeSpan.FromSeconds(seconds));
                await LoadingWork.NextFrame;
            }

            GameSparker.UiRenderer?.Notifications.Show(console, "Test notification", "This is a test notification.");
        }
    }

    private static void ShowMessageTest(DevConsole console, string[] args)
    {
        if (args.Length == 0)
        {
            Logging.Info("Usage: msg <ok|yesno|okcancel|custom>");

            return;
        }

        switch (args[0].ToLower())
        {
            case "ok":
                GameSparker.MessageWindow.ShowMessage(
                    "Information",
                    "This is a simple message with an OK button.",
                    result => Logging.Info($"User clicked: {result}")
                );

                break;

            case "yesno":
                GameSparker.MessageWindow.ShowYesNo(
                    "Confirmation",
                    "Do you want to continue?",
                    result =>
                    {
                        Logging.Info($"User clicked: {result}");

                        Logging.Info(result == MessageWindow.MessageResult.Yes ? "User confirmed!" : "User declined.");
                    }
                );

                break;

            case "okcancel":
                GameSparker.MessageWindow.ShowOKCancel(
                    "Warning",
                    "Are you sure you want to proceed? This action cannot be undone.",
                    result => Logging.Info($"User clicked: {result}")
                );

                break;

            case "custom":
                GameSparker.MessageWindow.ShowCustom(
                    "Choose Option",
                    "Please select one of the following options:",
                    new[] { "Option A", "Option B", "Option C" },
                    result => Logging.Info($"User selected: {result}")
                );

                break;

            default:
                Logging.Info("Invalid argument. Use: ok, yesno, okcancel, or custom");

                break;
        }
    }

    private static void Disconnect(DevConsole console)
    {
        if (GameSparker.CurrentPhase is not RacePhase)
        {
            Logging.Info("Not in game.");

            return;
        }

        GameSparker.PopToRoot();
        IBackend.Backend.StopAllSounds();

        Logging.Info("Returned to main menu.");
    }
}
