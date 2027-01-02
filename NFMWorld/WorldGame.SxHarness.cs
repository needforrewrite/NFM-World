using System.Globalization;
using System.Numerics;
using System.Text.Json;
using NFMWorld.Accounts;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Gameplay;
using NFMWorld.Graphics;
using NFMWorld.Platform.SDL3;
using NFMWorld.Reactor;
using NFMWorld.Reactor.CodeEditing;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI;
using NFMWorld.UI.Hud;
using NFMWorld.UI.Components;
using NFMWorld.UI.Routes;
using NFMWorld.UI.ViewModels;
using NFMWorld.Util;
using NFMWorldLibrary.Cosmetics;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Hud;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Multiplayer.Packets.C2S;
using NFMWorldLibrary.Multiplayer.Packets.S2C;
using NFMWorldLibrary.Plugins;
using NFMWorldLibrary.Util;
using SignalsDotnet;
using LobbyPage = NFMWorld.UI.ViewModels.UiState.LobbyPage;

namespace NFMWorld;

public partial class WorldGame
{
    static partial void RunSxHarness(string[] args)
    {
        var scriptPath = args.Single(arg => arg.StartsWith("--sx-harness=", StringComparison.Ordinal))[13..];
        using var script = JsonDocument.Parse(File.ReadAllText(scriptPath));
        var config = script.RootElement;
        var width = config.TryGetProperty("width", out var w) ? w.GetInt32() : 1280;
        var height = config.TryGetProperty("height", out var h) ? h.GetInt32() : 720;
        var scaleOverride = args.FirstOrDefault(arg => arg.StartsWith("--sx-scale=", StringComparison.Ordinal));
        var scale = scaleOverride is not null ? float.Parse(scaleOverride[11..], CultureInfo.InvariantCulture)
            : config.TryGetProperty("scale", out var s) ? s.GetSingle() : height / 720f;

        if (width is < 320 or > 7680 || height is < 240 or > 4320 || !float.IsFinite(scale) || scale is < 0.25f or > 4f)
            throw new ArgumentOutOfRangeException(nameof(args), "Unsupported harness dimensions or scale.");
        var output = Path.GetFullPath(
            config.GetProperty("output").GetString()!,
            Path.GetDirectoryName(Path.GetFullPath(scriptPath))!
        );
        if (scaleOverride is not null)
            output = Path.Combine(output, "scale-" + scale.ToString(CultureInfo.InvariantCulture));
        output = ResolveHarnessOutput(output);
        Directory.CreateDirectory(output);
        var sceneMode = config.TryGetProperty("scene", out var sceneFlag) && sceneFlag.GetBoolean();
        var sandbox = Path.Combine(output, "sandbox");
        // A scene run edits and saves real documents, so it starts from nothing each time.
        if (sceneMode && Directory.Exists(sandbox))
            Directory.Delete(sandbox, recursive: true);
        VFS.MountDirectory(AppContext.BaseDirectory);
        VFS.MountWriteDestination(sandbox);

        if (config.TryGetProperty("files", out var files))
        {
            Directory.CreateDirectory(sandbox);
            foreach (var file in files.EnumerateObject())
                File.WriteAllText(Path.Combine(sandbox, Path.GetFileName(file.Name)), HarnessText(file.Value));
        }

        // Long file contents read better in a script as an array of lines.
        static string HarnessText(JsonElement value) => value.ValueKind == JsonValueKind.Array
            ? string.Join('\n', value.EnumerateArray().Select(line => line.GetString()))
            : value.GetString()!;

        SdlWindow.Headless = true;
        using var game = new WorldGame();
        GameSparker.Game = game;
        GameSparker.GraphicsDevice = game._device;
        game._device.Swapchain.Resize(width, height, 1);
        using var graphics = new AposRenderer(game._device);
        TheGraphics.G.Scale = scale;
        Effects.Initialize(game._device);
        using var ui = new WorldXaml.UI.Yoga.UiRenderer();
        GameSparker.UiRenderer = ui;

        // The harness never runs WorldGame.Initialize, which is where the game wires the
        // process-wide clipboard, so an in-memory one stands in for captures.
        var harnessClipboard = "clipboard text";
        TextInput.DefaultGetClipboardText = () => harnessClipboard;
        TextInput.DefaultSetClipboardText = value => harnessClipboard = value;

        if (sceneMode)
            game.PrepareHarnessScene(width, height, sandbox);

        var viewName = config.TryGetProperty("view", out var view) ? view.GetString() : "stage-editor";
        BasePhase phase = viewName switch
        {
            "stage-editor" => new StageEditorPhase(game._device),
            "model-editor" => new ModelEditorPhase(game._device),
            "garage" => new FixturePhase(GarageFixture),
            "garage-inventory-live" => new GarageInventoryPhase(sandbox, achievements: false),
            "garage-achievements" => new GarageInventoryPhase(sandbox, achievements: true),
            "car-picker" => new GarageInventoryPhase(
                sandbox,
                achievements: false,
                gamemode: config.GetProperty("gamemode").GetString(),
                ownCar: !config.TryGetProperty("forBot", out var forBot) || !forBot.GetBoolean()
            ),
            "garage-unlocks" => new GarageInventoryPhase(sandbox, achievements: false, unlocks: true),
            "campaign" => new FixturePhase(CampaignFixture),
            "stage-select" => new FixturePhase(StageSelectFixture),
            "stage-select-preview" => new FixturePhase(StageSelectPreviewFixture),
            "stage-select-local" => new FixturePhase(StageSelectLocalFixture),
            "stage-select-compact" => new FixturePhase(StageSelectCompactFixture),
            "lobby-create" => new FixturePhase(LobbyCreateFixture),
            "lobby-room" => new FixturePhase(LobbyRoomFixture),
            "race-chat" => new FixturePhase(RaceChatFixture),
            "lobby-match" => new FixturePhase(() => LobbyMatchFixture()),
            "lobby-match-teams" => new FixturePhase(() => LobbyMatchFixture(teams: 4)),
            "lobby-match-live" => new FixturePhase(() => LobbyMatchFixture(2)),
            "lobby-match-finished" => new FixturePhase(() => LobbyMatchFixture(3)),
            "main-menu" => new FixturePhase(() => MainMenuFixture(
                    config.TryGetProperty("signedIn", out var signedIn) && signedIn.GetBoolean(),
                    config.TryGetProperty("deletionPending", out var deletionPending) ? deletionPending.GetString() ?? "" : "",
                    config.TryGetProperty("updateFixture", out var update) && update.GetBoolean()
                )
            ),
            "text-input" => new FixturePhase(TextInputFixture),
            "text-area" => new FixturePhase(TextAreaFixture),
            "code-editor" => new FixturePhase(() => CodeEditorFixture(
                    config.TryGetProperty("language", out var language) ? language.GetString()! : "stage"
                )
            ),
            "replay-browser" => new FixturePhase(ReplayBrowserFixture),
            "replay-browser-local" => ReplayBrowserLocalFixture(),
            "replay-browser-upload-rejected" => ReplayBrowserUploadFixture(),
            "my-content" => new FixturePhase(MyContentFixture),
            "campaign-editor" => CampaignEditorFixture(),
            "community" => new FixturePhase(CommunityFixture),
            "replay-viewer" => new FixturePhase(ReplayViewerFixture),
            "replay-camera" => new FixturePhase(ReplayCameraFixture),
            "race-replay" => OnlineRaceFixture(config.TryGetProperty("lagPrediction", out var lag) && lag.GetBoolean()),
            "local-race" => LocalRaceFixture(
                config.GetProperty("gamemode").GetString()!,
                config.TryGetProperty("options", out var options)
                    ? options.EnumerateObject().ToDictionary(option => option.Name, option => (object)option.Value.ToString())
                    : [],
                config.TryGetProperty("car", out var raceCar) ? raceCar.GetString()! : "nfmm/radicalone",
                config.TryGetProperty("skin", out var raceSkin) ? raceSkin.GetString() : null,
                config.TryGetProperty("opponents", out var opponents) ? opponents.GetInt32() : FreePlayRoster.MaxOpponents
            ),
            "race-hud" => new FixturePhase(() => RaceHudFixture(config)),
            "race-results" => new FixturePhase(RaceResultsFixture),
            "time-trial" => new FixturePhase(TimeTrialFixture),
            "free-play" => new FixturePhase(FreePlayFixture),
            "quick-select" => new FixturePhase(QuickSelectFixture),
            _ => throw new InvalidOperationException($"Unknown harness view: {viewName}")
        };
        // A scene's phase is on the phase stack, which disposes it.
        using var ownedPhase = sceneMode ? null : phase;

        if (config.TryGetProperty("pieceCount", out var count))
        {
            if (phase is not StageEditorPhase)
                throw new InvalidOperationException("pieceCount requires the stage-editor view.");
            var tab = new StageEditorTab { TabName = "Layout fixture", Stage = new EditorStage() };

            if (config.TryGetProperty("stagePalette", out var preset))
            {
                var prefabFields = preset.GetString()!.Split('=', 3);
                tab.Prefabs[prefabFields[0]] = (prefabFields[2], prefabFields[1]);
            }

            tab.SpeedColors = config.TryGetProperty("speedColors", out var speedColors) && speedColors.GetBoolean();
            var fixHoop = config.TryGetProperty("fixHoop", out var hoop) && hoop.GetBoolean();
            var rad = fixHoop
                ? NFMWorldLibrary.Rad.RadParser.ParseRad(VFS.ReadAllText("data/models/nfmm/stage/fixpoint.rad"), "nfmm/fixpoint")
                : new NFMWorldLibrary.Rad.Rad3d([], false, "fixture/road");

            for (var i = 0; i < count.GetInt32(); i++)
            {
                var obj = NFMWorldLibrary.Backend.StageObject.CreateDefaultObject(
                    rad,
                    new f64Vector3(0, 250, 0),
                    NFMWorldLibrary.FixedMath.f64Euler.Identity,
                    fixHoop ? PiecePlacementType.FixHoop : PiecePlacementType.CollisionObject
                );
                tab.ScenePieces.Add(new StagePieceInstance(obj, i));
            }

            tab.ActivePieceId = 0;
            tab.SelectedPieceIds.Add(0);
            const System.Reflection.BindingFlags fields = System.Reflection.BindingFlags.Instance
                                                          | System.Reflection.BindingFlags
                .NonPublic;
            ((List<StageEditorTab>)typeof(StageEditorPhase).GetField("_tabs", fields)!.GetValue(phase)!).Add(tab);
            typeof(StageEditorPhase).GetField("_activeTabIndex", fields)!.SetValue(phase, 0);
        }

        if (config.TryGetProperty("modelTab", out var modelTab))
        {
            if (phase is not ModelEditorPhase modelEditor)
                throw new InvalidOperationException("modelTab requires the model-editor view.");
            var isStage = modelTab.GetString() == "stage";
            const System.Reflection.BindingFlags fields = System.Reflection.BindingFlags.Instance
                                                          | System.Reflection.BindingFlags
                .NonPublic;
            ((List<ModelEditorTab>)typeof(ModelEditorPhase).GetField("_tabs", fields)!.GetValue(modelEditor)!)
                .Add(
                    new ModelEditorTab
                    {
                        ModelPath = $"./data/models/user/{(isStage ? "stage" : "cars")}/fixture.rad",
                        TextContent = "// fixture\n",
                        SavedText = "// fixture\n",
                        ModelType = isStage
                            ? ModelEditorTab.ModelTypeEnum.Stage
                            : ModelEditorTab.ModelTypeEnum.Car
                    }
                );
            modelEditor.SetActiveTab(0);

            if (config.TryGetProperty("modelSource", out var modelSource))
            {
                var model = modelEditor.ActiveTab!;
                model.TextContent = model.SavedText = HarnessText(modelSource);

                if (modelEditor.ReloadActiveTabFromText() is { } error)
                    throw new InvalidOperationException(error);
                if (config.TryGetProperty("selectedPolygons", out var selected))
                    model.SelectPolygons(selected.EnumerateArray().Select(index => index.GetInt32()));
            }
        }

        if (config.TryGetProperty("stockParts", out var stockParts) && stockParts.GetBoolean())
        {
            if (phase is not StageEditorPhase stageEditor)
                throw new InvalidOperationException("stockParts requires the stage-editor view.");
            const System.Reflection.BindingFlags fields = System.Reflection.BindingFlags.Instance
                                                          | System.Reflection.BindingFlags.NonPublic;
            var available = (System.Collections.ObjectModel.KeyedCollection<string, NFMWorldLibrary.Rad.Rad3d>)typeof(
                    StageEditorPhase
                )
                .GetField("_availableParts", fields)!.GetValue(stageEditor)!;

            foreach (var file in BackendGameSparker.StageRads)
            {
                var path = $"data/models/nfmm/stage/{file}.rad";
                var rad = NFMWorldLibrary.Rad.RadParser.ParseRad(
                    System.Text.Encoding.UTF8.GetString(VFS.ReadAllBytes(path)),
                    $"nfmm/{file}"
                );
                available.Add(rad);
            }
        }

        if (config.TryGetProperty("onlineParts", out var onlineParts) && onlineParts.GetBoolean())
        {
            if (phase is not StageEditorPhase stageEditor)
                throw new InvalidOperationException("onlineParts requires the stage-editor view.");
            const System.Reflection.BindingFlags fields = System.Reflection.BindingFlags.Instance
                                                          | System.Reflection.BindingFlags
                .NonPublic;
            var hash = new string('b', 64);
            var reference = NFMWorldLibrary.Radpack.RadpackReader.ArchivePrefix + hash;
            var available = (System.Collections.ObjectModel.KeyedCollection<string, NFMWorldLibrary.Rad.Rad3d>)typeof(
                    StageEditorPhase
                )
                .GetField("_availableParts", fields)!.GetValue(stageEditor)!;
            available.Add(new NFMWorldLibrary.Rad.Rad3d([], false, reference));
            ((Dictionary<string, string>)typeof(StageEditorPhase).GetField("_onlinePartNames", fields)!
                .GetValue(stageEditor)!)[reference] = "Published road";
            var results = (List<NFMWorldLibrary.Content.RemoteAsset>)typeof(StageEditorPhase)
                .GetField("_onlinePartResults", fields)!.GetValue(stageEditor)!;
            results.Add(
                new NFMWorldLibrary.Content.RemoteAsset(1, "Published road", "StagePiece", hash, 4096, null, "author", true)
            );
            results.Add(
                new NFMWorldLibrary.Content.RemoteAsset(
                    2,
                    "Remote ramp",
                    "StagePiece",
                    new string('c', 64),
                    4096,
                    null,
                    null,
                    true
                )
            );
            typeof(StageEditorPhase).GetField("_partsCategory", fields)!.SetValue(stageEditor, 4);
            typeof(StageEditorPhase).GetField("_onlinePartStatus", fields)!.SetValue(
                stageEditor,
                "2 public stage part(s). Click one to download and place it."
            );
        }

        // Popups ask the current phase what it can do.
        if (sceneMode || phase is GarageInventoryPhase)
            GameSparker.Phases.SetRoot(phase);
        else
            ui.ShowPhase(phase);
        using var target = game._device.CreateRenderTarget(new RenderTargetDesc(width, height, TextureFormat.Rgba8));
        var pixels = new byte[checked(width * height * 4)];
        var captures = new Dictionary<string, byte[]>();
        var remembered = new Dictionary<string, string>();
        var pressedKeys = new HashSet<Key>();

        IEnumerable<Component> Nodes(Component parent)
        {
            yield return parent;

            foreach (var child in parent.VisualChildren.OfType<Component>())

            foreach (var node in Nodes(child))

                yield return node;
        }

        Component Find(string name)
        {
            var found = Nodes(ui.ActiveRoot!).Where(node => node.Name == name).ToArray();

            return found.Length == 1
                ? found[0]
                : throw new InvalidOperationException($"Expected one node named '{name}', found {found.Length}.");
        }

        static string TextOf(Component node)
            => string.Concat(node.VisualChildren.OfType<TextNode>().Select(child => child.Text));

        // The middle of the control showing this text. A control that is covered or scrolled away is an error.
        Vector2 LabelPoint(string text)
        {
            var found = Nodes(ui.ActiveRoot!).Where(node => node.IsDisplayed && TextOf(node) == text).ToArray();

            if (found.Length != 1)
                throw new InvalidOperationException($"Expected one control labelled '{text}', found {found.Length}.");
            var middle = found[0].LayoutBorderPosition + found[0].LayoutBorderSize / 2;

            if (!FocusManager.HitTestChain(ui.ActiveRoot!, middle)
                .Any(hit => ReferenceEquals(hit, found[0]) || ReferenceEquals(hit, found[0].VisualParent)))
                throw new InvalidOperationException($"'{text}' cannot be clicked at {middle}.");

            return middle;
        }

        static bool Flag(JsonElement step, string name)
            => step.TryGetProperty(name, out var flag) && flag.GetBoolean();

        Vector2 Point(JsonElement step)
        {
            Vector2 at;

            if (step.TryGetProperty("target", out var name))
            {
                var node = Find(name.GetString()!);
                at = node.LayoutBorderPosition + node.LayoutBorderSize / 2;
            }
            else if (step.TryGetProperty("label", out var labelled))
                at = LabelPoint(labelled.GetString()!);
            else if (step.TryGetProperty("screen", out var path))
                at = (Vector2)(ReadHarnessState(GameSparker.CurrentPhase, path.GetString()!)
                               ?? throw new InvalidOperationException($"No position there: {step}"));
            else if (HarnessScenePoint(phase, step) is { } scenePoint)
                at = scenePoint;
            else
                at = new Vector2(step.GetProperty("x").GetSingle(), step.GetProperty("y").GetSingle());

            if (step.TryGetProperty("shiftBy", out var shiftBy))
                at += new Vector2(shiftBy[0].GetSingle(), shiftBy[1].GetSingle());

            return at;
        }

        Keys HeldKeys()
        {
            var held = default(Keys);
            foreach (var held1 in pressedKeys)
                held |= held1;

            return held;
        }

        void KeyDown(Key pressed)
        {
            pressedKeys.Add(pressed);
            GameSparker.KeyPressed(pressed, HeldKeys(), false);
        }

        void KeyUp(Key released)
        {
            pressedKeys.Remove(released);
            GameSparker.KeyReleased(released, HeldKeys(), false);
        }

        // Editors follow the modifier keys themselves, so a scene run presses them like a keyboard does.
        void WithModifiers(JsonElement step, Action action)
        {
            Key[] modifiers =
            [
                .. Flag(step, "ctrl") ? [Key.LControlKey] : Array.Empty<Key>(),
                .. Flag(step, "shift") ? [Key.LShiftKey] : Array.Empty<Key>(),
                .. Flag(step, "alt") ? [Key.LMenu] : Array.Empty<Key>()
            ];
            if (sceneMode)
                foreach (var modifier in modifiers)
                    KeyDown(modifier);
            action();
            if (sceneMode)
                foreach (var modifier in modifiers)
                    KeyUp(modifier);
        }

        void MovePointer(Vector2 at, MouseButtons held, JsonElement step)
        {
            if (sceneMode)
                GameSparker.MouseMoved(
                    (int)at.X,
                    (int)at.Y,
                    false,
                    held,
                    Flag(step, "ctrl"),
                    Flag(step, "shift"),
                    Flag(step, "alt")
                );
            else
                ui.HandleMouseMoved((int)at.X, (int)at.Y, held, false, false, false);
            NFMWorld.Reactor.Sx.Renderer.Flush();
        }

        void Press(Vector2 at, MouseButton pressed, MouseButtons held, bool ctrl, bool shift, bool alt)
        {
            if (sceneMode)
                GameSparker.MousePressed((int)at.X, (int)at.Y, false, pressed, held, ctrl, shift, alt);
            else
                ui.HandleMousePressed((int)at.X, (int)at.Y, pressed, held, ctrl, shift, alt);
        }

        void Release(Vector2 at, MouseButton pressed, bool ctrl, bool shift, bool alt)
        {
            if (sceneMode)
                GameSparker.MouseReleased((int)at.X, (int)at.Y, false, pressed, MouseButtons.None, ctrl, shift, alt);
            else
                ui.HandleMouseReleased((int)at.X, (int)at.Y, pressed, MouseButtons.None, ctrl, shift, alt);
        }

        // A step may ask for another button, which is how a context menu opens.
        static (MouseButton Pressed, MouseButtons Held) ButtonOf(JsonElement step)
            => (step.TryGetProperty("button", out var button) ? button.GetString() : "primary") switch
            {
                "secondary" => (MouseButton.Secondary, MouseButtons.Secondary),
                "middle" => (MouseButton.Middle, MouseButtons.Middle),
                "primary" => (MouseButton.Primary, MouseButtons.Primary),
                var other => throw new InvalidOperationException($"Unknown mouse button: {other}")
            };

        void Render()
        {
            GameThreadContext.EnsureInstalled().ExecutePendingTasks();
            LoadingWork.Update();
            ui.Notifications.Update();
            NFMWorld.Reactor.Sx.Renderer.Flush();
            ui.ActiveRoot?.Update();

            if (sceneMode)
            {
                GameSparker.CurrentPhase.BeginGameTick();
                GameSparker.GameTick();
                GameSparker.CurrentPhase.GameTick();
                GameSparker.CurrentPhase.EndGameTick();
                NFMWorld.Reactor.Sx.Renderer.Flush();
                ui.ActiveRoot?.Update();
            }

            GameSparker.Phases.FlushDisposals();
            var recording = game._device.AcquireCommandBuffer();
            ICommandBuffer cb = sceneMode ? new HarnessCommandBuffer(recording, target) : recording;

            // Bakes the car pictures; the phase draws nothing else.
            if (phase is CampaignEditorPhase)
                phase.Render(cb, 1);
            else if (phase is GarageInventoryPhase { PicksCar: true } picker)
                picker.RenderThumbnails(cb);
            else if (phase is GarageInventoryPhase || UiState.Garage.Page.Value is GaragePage.Inventory or GaragePage.Colors)
            {
                CarThumbnails.RenderNotices(cb);
                CarThumbnails.RenderPending(cb, CarThumbnails.IsItemKey);
            }

            cb.SetRenderTarget(target);
            cb.SetViewport(new Viewport(0, 0, width, height));
            cb.SetScissorRect(new ScissorRect(0, 0, width, height));
            cb.Clear(ClearOptions.Color | ClearOptions.Depth, new ColorRgba(0.12f, 0.16f, 0.22f, 1));
            graphics.BeginFrame(cb);

            if (sceneMode)
            {
                GameSparker.CurrentPhase.Render(cb, 1);
                GameSparker.CurrentPhase.Render3DOverlays(cb);
            }

            ui.Render();
            graphics.Render();
            game._device.Submit(recording);
        }

        void ReadFrame()
        {
            game._device.ReadTexture(target.ColorTexture, 0, 0, width, height, pixels);

            if (!game._device.HasBottomLeftFramebufferOrigin)
                return;
            var stride = width * 4;
            var row = new byte[stride];

            for (var y = 0; y < height / 2; y++)
            {
                pixels.AsSpan(y * stride, stride).CopyTo(row);
                pixels.AsSpan((height - 1 - y) * stride, stride).CopyTo(pixels.AsSpan(y * stride, stride));
                row.CopyTo(pixels.AsSpan((height - 1 - y) * stride, stride));
            }
        }

        // How many pixels of a region differ from an earlier capture.
        int ChangedPixels(JsonElement step)
        {
            ReadFrame();
            var before = captures[step.GetProperty("from").GetString()!];
            var (left, top, right, bottom) = (0, 0, width, height);

            if (step.TryGetProperty("target", out var within))
            {
                var node = Find(within.GetString()!);
                (left, top) = ((int)node.LayoutBorderPosition.X, (int)node.LayoutBorderPosition.Y);
                (right, bottom) = (left + (int)node.LayoutBorderSize.X, top + (int)node.LayoutBorderSize.Y);
            }
            else if (step.TryGetProperty("region", out var region))
            {
                (left, top) = (region[0].GetInt32(), region[1].GetInt32());
                (right, bottom) = (left + region[2].GetInt32(), top + region[3].GetInt32());
            }

            var changed = 0;

            for (var y = Math.Max(0, top); y < Math.Min(height, bottom); y++)

            for (var x = Math.Max(0, left); x < Math.Min(width, right); x++)
            {
                var i = (y * width + x) * 4;
                if (Math.Abs(pixels[i] - before[i])
                    + Math.Abs(pixels[i + 1] - before[i + 1])
                    + Math.Abs(
                        pixels[i + 2] - before[i + 2]
                    )
                    > 24)
                    changed++;
            }

            return changed;
        }

        void WaitUntil(Func<bool> ready)
        {
            var elapsed = System.Diagnostics.Stopwatch.StartNew();

            while (!ready())
            {
                if (elapsed.Elapsed > TimeSpan.FromSeconds(10))
                    throw new InvalidOperationException("Timed out waiting for asynchronous UI work.");
                Render();
                Thread.Sleep(5);
            }
        }

        void Save(string name)
        {
            if (Path.GetFileName(name) != name)
                throw new InvalidOperationException("Capture names must be plain file names.");
            ReadFrame();
            captures[name] = [.. pixels];

            using (var stream = File.Create(Path.Combine(output, name + ".png")))
                PngCodec.Encode(stream, pixels, width, height);
            var layout = Nodes(ui.ActiveRoot!).Select(node => new
            {
                node.Name,
                Type = node.GetType().Name,
                node.LayoutBorderPosition.X,
                node.LayoutBorderPosition.Y,
                Width = node.LayoutBorderSize.X,
                Height = node.LayoutBorderSize.Y,
                node.IsHovered,
                node.IsDisplayed,
                node.ScrollableWidth,
                node.ScrollableHeight,
                node.ScrollLeft,
                node.ScrollTop,
                ContentWidth = node.LayoutContentSize.X,
                ContentHeight = node.LayoutContentSize.Y,
                BorderLeft = node.LayoutBorderLeft,
                BorderRight = node.LayoutBorderRight,
                PaddingLeft = node.LayoutPaddingLeft,
                PaddingRight = node.LayoutPaddingRight
            });
            File.WriteAllText(
                Path.Combine(output, name + ".json"),
                JsonSerializer.Serialize(
                    layout,
                    new JsonSerializerOptions
                {
                    WriteIndented = true
                }
                )
            );
            Console.WriteLine($"SX HARNESS: {name} ({width}x{height}, scale {scale.ToString(CultureInfo.InvariantCulture)})");
        }

        Render();

        if (config.TryGetProperty("stageSource", out var stageSource))
        {
            if (!sceneMode || phase is not StageEditorPhase opened)
                throw new InvalidOperationException("stageSource requires the stage-editor view with \"scene\": true.");
            var loading = OpenHarnessStage(opened, HarnessText(stageSource));
            WaitUntil(() => loading.IsCompleted);
            loading.GetAwaiter().GetResult();
            Render();
        }

        foreach (var step in config.GetProperty("steps").EnumerateArray())
        {
            switch (step.GetProperty("action").GetString())
            {
                case "click":
                case "hover":
                    var point = Point(step);

                    if (step.GetProperty("action").GetString() == "hover")
                    {
                        MovePointer(point, MouseButtons.None, step);

                        break;
                    }

                    WithModifiers(
                        step,
                        () =>
                        {
                            var (pressed, held) = ButtonOf(step);
                            var (ctrl, shift, alt) = (Flag(step, "ctrl"), Flag(step, "shift"), Flag(step, "alt"));
                            MovePointer(point, MouseButtons.None, step);
                            // The viewport picks its gizmo handle while drawing.
                            if (sceneMode)
                                Render();
                            Press(point, pressed, held, ctrl, shift, alt);
                            Release(point, pressed, ctrl, shift, alt);

                            if (!Flag(step, "double"))
                                return;
                            Render();
                            Press(point, pressed, held, false, false, false);
                            Release(point, pressed, false, false, false);
                        }
                    );

                    break;
                case "drag":
                    var from = Point(step);
                    var to = step.TryGetProperty("to", out var destination)
                        ? Point(destination)
                        : from + new Vector2(step.GetProperty("by")[0].GetSingle(), step.GetProperty("by")[1].GetSingle());
                    WithModifiers(
                        step,
                        () =>
                        {
                            const int moves = 8;
                            var (pressed, held) = ButtonOf(step);
                            var (ctrl, shift, alt) = (Flag(step, "ctrl"), Flag(step, "shift"), Flag(step, "alt"));
                            MovePointer(from, MouseButtons.None, step);
                            Render();
                            Press(from, pressed, held, ctrl, shift, alt);

                            for (var move = 1; move <= moves; move++)
                            {
                                var at = Vector2.Lerp(from, to, move / (float)moves);
                                MovePointer(at, held, step);
                                if (sceneMode && pressed == MouseButton.Primary)
                                    GameSparker.MouseDragged(
                                        (int)at.X,
                                        (int)at.Y,
                                        (int)from.X,
                                        (int)from.Y,
                                        pressed,
                                        held,
                                        ctrl,
                                        shift,
                                        alt
                                    );
                                Render();
                            }

                            if (step.TryGetProperty("dragging", out var during))
                                Save(during.GetString()!);
                            Release(to, pressed, ctrl, shift, alt);
                        }
                    );

                    break;
                case "dialog":
                    // What the next OS file dialog returns: a file in the sandbox, or null to cancel it.
                    var chosen = step.GetProperty("file").GetString();
                    SdlFileDialog.Answer = _ => chosen is null ? null : Path.Combine(sandbox, chosen);

                    break;
                case "remember":
                    remembered[step.GetProperty("as").GetString()!] =
                        DescribeHarnessState(ReadHarnessState(GameSparker.CurrentPhase, step.GetProperty("path").GetString()!));

                    break;
                case "print-state":
                    Console.WriteLine(
                        $"SX HARNESS: {step.GetProperty("path")} = "
                        + DescribeHarnessState(ReadHarnessState(GameSparker.CurrentPhase, step.GetProperty("path").GetString()!))
                    );

                    break;
                case "assert-state":
                    var actual = ReadHarnessState(GameSparker.CurrentPhase, step.GetProperty("path").GetString()!);

                    if (!MatchesHarnessState(actual, step)
                        || (step.TryGetProperty("same", out var same)
                            && remembered[same.GetString()!] != DescribeHarnessState(actual))
                        || (step.TryGetProperty("changed", out var changed)
                            && remembered[changed.GetString()!] == DescribeHarnessState(actual)))
                        throw new InvalidOperationException($"Unexpected state {DescribeHarnessState(actual)}: {step}");

                    break;
                case "waste":

                    if (!sceneMode
                        || GameSparker.CurrentPhase is not RacePhase { GamemodeInstance: BaseClientGamemode gamemode }
                        || gamemode.Players[step.GetProperty("slot").GetInt32()].Car is not { } wrecked)
                        throw new InvalidOperationException("waste requires the local-race view with \"scene\": true.");
                    wrecked.CarPhysics.DamagePoints = wrecked.Stats.Maxmag + 1;

                    break;
                case "wait-phase":
                    WaitUntil(() => GameSparker.CurrentPhase.GetType().Name == step.GetProperty("value").GetString());

                    break;
                case "wait-state":
                    WaitUntil(() => MatchesHarnessState(
                            ReadHarnessState(GameSparker.CurrentPhase, step.GetProperty("path").GetString()!),
                            step
                        )
                    );

                    break;
                case "assert-file":
                    var fileText = File.ReadAllText(Path.Combine(sandbox, step.GetProperty("file").GetString()!));

                    if (!MatchesHarnessState(fileText, step))
                        throw new InvalidOperationException($"Unexpected file content: {step}\n{fileText}");

                    break;
                case "assert-diff":
                    var changedPixels = ChangedPixels(step);

                    if (!MatchesHarnessState(changedPixels, step))
                        throw new InvalidOperationException($"{changedPixels} pixels changed: {step}");
                    Console.WriteLine($"SX HARNESS: {changedPixels} pixels differ from {step.GetProperty("from")}");

                    break;
                case "text":
                    foreach (var character in step.GetProperty("value").GetString()!)
                        ui.HandleKeyTyped(character);

                    break;
                case "key":
                    var key = Enum.Parse<Key>(step.GetProperty("value").GetString()!);

                    if (sceneMode)
                    {
                        WithModifiers(step, () => { KeyDown(key); Render(); KeyUp(key); });

                        break;
                    }

                    // Modifiers are how the editing shortcuts are reached; without them the
                    // step can only exercise plain navigation keys.
                    var heldKeys = default(Keys);
                    if (Flag(step, "ctrl"))
                        heldKeys |= Key.LControlKey;
                    if (Flag(step, "shift"))
                        heldKeys |= Key.LShiftKey;
                    if (Flag(step, "alt"))
                        heldKeys |= Key.LMenu;
                    if (!SettingsView.HandleKeyPressed(ui.ActiveRoot, key))
                        ui.HandleKeyPressed(key, heldKeys);
                    ui.HandleKeyReleased(key, heldKeys);
                    if (phase is GarageInventoryPhase)
                        phase.KeyPressed(key, false, heldKeys);

                    break;
                case "assert-input-aligned":
                    var field = Find(step.GetProperty("target").GetString()!);
                    var otherField = Find(step.GetProperty("anchor").GetString()!);
                    var input = field.VisualChildren.OfType<TextInput>().Single();
                    var otherInput = otherField.VisualChildren.OfType<TextInput>().Single();

                    if (Math.Abs(input.LayoutBorderPosition.X - otherInput.LayoutBorderPosition.X) > 1
                        || Math.Abs(input.LayoutBorderSize.X - otherInput.LayoutBorderSize.X) > 1)
                        throw new InvalidOperationException($"Inputs do not align: {step}");

                    break;
                case "assert-min-height":

                    if (Find(step.GetProperty("target").GetString()!).LayoutBorderSize.Y
                        < step.GetProperty("height").GetSingle()
                        * scale)
                        throw new InvalidOperationException($"Control was squeezed: {step}");

                    break;
                case "assert-vertical-scroll":

                    if (Find(step.GetProperty("target").GetString()!).ScrollableHeight < 0.5f)
                        throw new InvalidOperationException(
                            $"Expected the target to have content to scroll: {step}"
                        );

                    break;
                case "assert-no-horizontal-scroll":
                    var scrolled = Find(step.GetProperty("target").GetString()!);

                    if (scrolled.ScrollableWidth > 0.5f)
                        throw new InvalidOperationException(
                            $"Expected no horizontal overflow, found {scrolled.ScrollableWidth}: {step}"
                        );

                    break;
                case "assert-size":
                    var sized = Find(step.GetProperty("target").GetString()!);

                    if (step.TryGetProperty("width", out var expectedWidth)
                        && Math.Abs(sized.LayoutBorderSize.X - expectedWidth.GetSingle() * scale) > 1)
                        throw new InvalidOperationException(
                            $"Expected width {expectedWidth.GetSingle() * scale}, got {sized.LayoutBorderSize.X}: {step}"
                        );
                    if (step.TryGetProperty("height", out var expectedHeight)
                        && Math.Abs(sized.LayoutBorderSize.Y - expectedHeight.GetSingle() * scale) > 1)
                        throw new InvalidOperationException(
                            $"Expected height {expectedHeight.GetSingle() * scale}, got {sized.LayoutBorderSize.Y}: {step}"
                        );

                    break;
                case "assert-hover":

                    if (!Find(step.GetProperty("target").GetString()!).IsHovered)
                        throw new InvalidOperationException($"Expected hovered target: {step}");

                    break;
                case "assert-same-height":
                    var firstPanel = Find(step.GetProperty("target").GetString()!);
                    var secondPanel = Find(step.GetProperty("anchor").GetString()!);

                    if (Math.Abs(firstPanel.LayoutBorderSize.Y - secondPanel.LayoutBorderSize.Y) > 1)
                        throw new InvalidOperationException($"Expected panels to share the same height: {step}");

                    break;
                case "assert-aligned":
                    var popup = Find(step.GetProperty("target").GetString()!);
                    var anchor = Find(step.GetProperty("anchor").GetString()!);

                    if (Math.Abs(popup.LayoutBorderPosition.X - anchor.LayoutBorderPosition.X) > 1)
                        throw new InvalidOperationException(
                            $"Popup X={popup.LayoutBorderPosition.X}, anchor X={anchor.LayoutBorderPosition.X}"
                        );

                    break;
                case "assert-pixel":
                    var sampleNode = Find(step.GetProperty("target").GetString()!);
                    var sampleX = (int)(sampleNode.LayoutBorderPosition.X
                                        + sampleNode.LayoutBorderSize.X
                                        * step.GetProperty("u").GetSingle());
                    var sampleY = (int)(sampleNode.LayoutBorderPosition.Y
                                        + sampleNode.LayoutBorderSize.Y
                                        * step.GetProperty("v").GetSingle());
                    if (game._device.HasBottomLeftFramebufferOrigin)
                        sampleY = height - 1 - sampleY;
                    game._device.ReadTexture(target.ColorTexture, sampleX, sampleY, 1, 1, pixels.AsSpan(0, 4));
                    var rgb = step.GetProperty("rgb");
                    var matchesColor = Math.Abs(pixels[0] - rgb[0].GetInt32()) <= 4
                                       && Math.Abs(pixels[1] - rgb[1].GetInt32()) <= 4
                                       && Math.Abs(pixels[2] - rgb[2].GetInt32()) <= 4;
                    var excludeColor = step.TryGetProperty("exclude", out var exclude) && exclude.GetBoolean();

                    if (matchesColor == excludeColor)
                        throw new InvalidOperationException($"Unexpected pixel ({pixels[0]}, {pixels[1]}, {pixels[2]}): {step}");

                    break;
                case "frames":
                    // Lets work spread over frames, such as baked car pictures, finish.
                    for (var frame = step.GetProperty("value").GetInt32(); frame > 0; frame--)
                        Render();

                    break;
                case "dismiss-notifications":
                    ui.Notifications.ClearAll();
                    Render();

                    break;
                case "wait-visible":
                    var visibleName = step.GetProperty("target").GetString()!;
                    WaitUntil(() => Nodes(ui.ActiveRoot!).Any(node => node.Name == visibleName && node.IsDisplayed));

                    break;
                case "wait-text":
                    var textName = step.GetProperty("target").GetString()!;
                    var expectedText = step.GetProperty("value").GetString()!;
                    WaitUntil(() => Nodes(ui.ActiveRoot!).FirstOrDefault(node => node.Name == textName) is { } textNode
                                    && string.Concat(textNode.VisualChildren.OfType<TextNode>().Select(node => node.Text))
                        .Contains(expectedText, StringComparison.Ordinal)
                    );

                    break;
                case "assert-visible" when step.TryGetProperty("label", out var shownLabel):
                    LabelPoint(shownLabel.GetString()!);

                    break;
                case "assert-visible":

                    if (!Find(step.GetProperty("target").GetString()!).IsDisplayed)
                        throw new InvalidOperationException($"Expected visible target: {step}");

                    break;
                case "assert-text":
                    var label = Find(step.GetProperty("target").GetString()!);
                    var actualText = string.Concat(label.VisualChildren.OfType<TextNode>().Select(node => node.Text));

                    if (!actualText.Contains(step.GetProperty("value").GetString()!, StringComparison.Ordinal))
                        throw new InvalidOperationException($"Expected text was not shown: {step}; actual: {actualText}");

                    break;
                case "assert-count":
                    var countPrefix = step.GetProperty("prefix").GetString()!;
                    var nodeCount = Nodes(ui.ActiveRoot!).Count(
                        node => node.Name?.StartsWith(countPrefix, StringComparison.Ordinal) == true
                    );

                    if (nodeCount != step.GetProperty("count").GetInt32())
                        throw new InvalidOperationException($"Unexpected node count {nodeCount}: {step}");

                    break;
                case "scroll":
                    var scrollPoint = Point(step);

                    if (sceneMode)
                    {
                        WithModifiers(
                            step,
                            () => GameSparker.MouseScrolled(
                                (int)scrollPoint.X,
                                (int)scrollPoint.Y,
                                step.GetProperty("delta").GetInt32(),
                                false,
                                MouseButtons.None,
                                Flag(step, "ctrl"),
                                Flag(step, "shift"),
                                Flag(step, "alt")
                            )
                        );

                        break;
                    }

                    ui.HandleMouseScrolled(
                        (int)scrollPoint.X,
                        (int)scrollPoint.Y,
                        step.GetProperty("delta").GetInt32(),
                        MouseButtons.None,
                        false,
                        false,
                        false
                    );

                    break;
                case "capture":

                    break;
                default:

                    throw new InvalidOperationException($"Unknown harness action: {step}");
            }

            Render();
            if (step.TryGetProperty("capture", out var capture))
                Save(capture.GetString()!);
        }

        SdlFileDialog.Answer = null;
        GameSparker.UiRenderer = null;
    }

    /// <summary>Mounts a menu tree with no gameplay behind it, for layout captures.</summary>
    private static Node CampaignFixture()
    {
        var state = new CampaignState();
        state.Title.Value = "NFM 2";
        state.Stages.Value = Enumerable.Range(1, 17)
            .Select(i => new CampaignStageRow("stage" + i, i, "Fixture Stage " + i, i <= 9, i <= 8))
            .ToArray();
        state.Selected.Value = "stage8";
        state.Opponents.Value = 6;
        state.CarName.Value = "Tornado Shark";
        state.Unlocks.Value = "High Rider";

        return CampaignView.Build(
            state,
            new CampaignView.Actions(id => state.Selected.Value = id, static _ => { })
        );
    }

    /// <summary>The real garage controller over a shipped car and a set of owned items.</summary>
    private sealed class GarageInventoryPhase : BasePhase
    {
        private readonly GarageController _garage;
        private readonly bool _unlocks;

        public bool PicksCar { get; }

        public void RenderThumbnails(ICommandBuffer cb)
        {
            CarThumbnails.RenderNotices(cb);
            _garage.RenderThumbnails(cb);
        }

        public GarageInventoryPhase(
            string sandbox,
            bool achievements,
            bool unlocks = false,
            string? gamemode = null,
            bool ownCar = true
        )
        {
            PicksCar = gamemode is not null;
            var backend = IBackend.Backend;
            BackendGameSparker.Load();
            // Loading the game points writes at the working directory, where the developer's own saves are.
            VFS.MountWriteDestination(sandbox);
            IBackend.Backend = backend;
            _ = GameSparker.AccountManager;

            const string car = "nfmm/2000tornados";
            CosmeticItem[] items =
            [
                new(1, "Crimson Checker", CosmeticKind.Pattern, "Checker", [0xB3122E], false, ItemRarity.Rare),
                new(2, "Graphite Checker", CosmeticKind.Pattern, "Checker", [0x1C1C20], false, ItemRarity.Common),
                new(3, "Stardust Trail", CosmeticKind.Trail, "Stars", [0xFFD45A, 0xFFF6D5], false, ItemRarity.Uncommon),
                new(4, "Stonecold", CosmeticKind.Stonecold, "", [], false, ItemRarity.UltraRare),
                new(5, "Custom Outline", CosmeticKind.OutlineColor, "", [0xFFFFFF], true, ItemRarity.Rare),
                new(6, "Outline Gradient", CosmeticKind.OutlineGradient, "", [0xFF2E88, 0x2E7BFF], true, ItemRarity.Rare),
                new(7, "Three-Stop", CosmeticKind.ThreeStopGradient, "", [0xFF7A18, 0x6A35C2], true, ItemRarity.Rare),
                new(8, "Metal Flake", CosmeticKind.Coat, "Flake", [], false, ItemRarity.Rare),
                new(9, "Cold Fire", CosmeticKind.Wasted, "TintedFire", [0x40A0FF], false, ItemRarity.Uncommon),
                new(10, "Toxic Fire", CosmeticKind.Wasted, "TintedFire", [0x6BE83A], false, ItemRarity.Rare),
                new(11, "Burnt Rubber", CosmeticKind.SkidMarks, "", [0x1E1E1E], false, ItemRarity.Common),
                new(12, "Custom Dust", CosmeticKind.DustColor, "", [0xC8A2FF], true, ItemRarity.Rare),
                new(13, "Another Car's Skin", CosmeticKind.Skin, "nfmm/formula7|NFM 1", [], false, ItemRarity.Rare),
                new(14, "Speed Edition Paint", CosmeticKind.Coat, "Speed", [], false, ItemRarity.Rare)
            ];
            typeof(CosmeticInventory).GetProperty("Current")!
                .SetValue(
                    null,
                    new InventoryResponse(items, 340, false, "", [new OwnedItemInfo(9, "Achievement (Cars wasted: 50)", true)])
                );
            _unlocks = unlocks;
            CarCosmeticsStore.Set(car, new CarCosmetics());
            // A bot's picker has to ignore the player's paint, so give it some to ignore.
            if (!ownCar)
                CarPaint.Set(car, 0, new Color3(255, 0, 255));

            var backendCar = new NFMWorldLibrary.Backend.BackendCar(BackendGameSparker.GetCar(car).Rad!, 0, 0, 0, true);

            if (gamemode is null)
                _garage = new GarageController([backendCar], backendCar);
            else
            {
                // The lobby's picker for a gamemode.
                var summary = GamemodeCatalog.Summary(gamemode);
                static Task<NFMWorldLibrary.Rad.Rad3d?> Read(string id, CancellationToken ct)
                    => Task.FromResult<NFMWorldLibrary.Rad.Rad3d?>(null);

                _garage = new GarageController(
                    [backendCar],
                    backendCar,
                    quickSelect: true,
                    confirmLabel: "Select car",
                    roleFilter: RoleCarFilter.Create(summary, null, Read),
                    gamemodeName: GamemodeCatalog.DisplayName(gamemode),
                    roles: RoleCarFilter.ForRoles(summary, null, Read),
                    ownCar: ownCar
                );
            }

            typeof(GarageController)
                .GetField("_achievements", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .SetValue(
                    _garage,
                    new AchievementEntry[]
                    {
                        new(items[8], "Scrapper", "Cars wasted: 50", 50, 50, true),
                        new(items[9], "Demolisher", "Cars wasted: 250", 96, 250, false),
                        new(items[10], "Regular Commute", "Checkpoints passed: 500", 410, 500, false),
                        new(
                            items[0],
                            "12 Can't Pull Me Over",
                            "Win Twisted Revenge by racing without being hit by a Sword of Justice in the race",
                            0,
                            1,
                            false
                        )
                    }
                );
            _garage.Enter();
            if (achievements)
                _garage.ShowAchievements();
        }

        public override void Enter()
        {
            base.Enter();
            var items = CosmeticInventory.Items;

            if (_unlocks)
            {
                // Through the real comparison: one achievement, a drop, and several items at once.
                var none = new InventoryResponse([], 0, false, "", []);
                var one = none with
                {
                    Items = [items[8], items[3]],
                    Owned =
                    [
                        new OwnedItemInfo(4, "Race drop", true),
                        new OwnedItemInfo(9, "", true, new AchievementInfo("Scrapper", "Cars wasted: 50"))
                    ]
                };
                var many = none with
                {
                    Items = [.. items], Owned = [.. items.Take(4).Select(i => new OwnedItemInfo(i.Id, "", true))]
                };

                foreach (var notice in InventoryRewards.Between(none, many).Concat(InventoryRewards.Between(none, one)))
                    CosmeticInventory.Show(notice);

                return;
            }

            CosmeticInventory.Show(
                new InventoryNotice("Duplicate drop: Cold Fire", "You already own it, so you got 25 Madness Points.", items[8])
            );
            CosmeticInventory.Show(
                new InventoryNotice("Crimson Checker", "Race drop", items[0], IsNew: true, Unlocked: "New item")
            );
        }

        internal override Action<CosmeticItem> CustomizeItem => _garage.CustomizeWith;

        public override Node BuildUi() => _garage.BuildUi();

        public override void KeyPressed(Key key, bool imguiWantsKeyboard, in Keys keys)
            => _garage.KeyPressed(key, imguiWantsKeyboard, keys);
    }

    private sealed class FixturePhase(Func<Node?> build) : BasePhase
    {
        public override Node? BuildUi() => build();
    }

    /// <summary>
    /// The real main menu: the page list plus the account chip in the corner. The stage
    /// name stands in for the attract stage the phase would load.
    /// </summary>
    private static Node MainMenuFixture(bool signedIn, string deletionPending, bool updateFixture)
    {
        var account = new AccountView();
        var state = UiState.MainMenu;
        state.StageName.Value = "Twisted Magic";
        state.MenuVisible.Value = true;
        state.InputEnabled.Value = true;
        state.GarageOpen.Value = false;
        state.Set(signedIn ? "twisted_magic" : null, signedIn);
        MainMenuView.Reset();
        if (signedIn && deletionPending.Length > 0)
            account.Show();

        var logo = TheGraphics.G.LoadImage("data/images/logo.svg");
        var messages = new MessageWindow();
        // The game picks a stage first; the rules panel is the same.
        var freePlay = new FreePlaySetupState();

        void OfferUpdate() => messages.ShowYesNo(
            "Update available",
            "Download NFM World v1.10.0?",
            result =>
            {
                if (result == MessageWindow.MessageResult.Yes)
                    messages.ShowProgress("Downloading update", () => "Downloading… 42%", () => { });
            }
        );

        return Sx.View(
            style: () => Sx.Styles(width: 100.Percent(), height: 100.Percent()),
            children:
            [
                MainMenuView.Build(
                    new MainMenuView.Actions(
                        Play: () => freePlay.Open("fixture/stage", "Fixture stage"),
                        Garage: static () => { },
                        ModelEditor: static () => { },
                        StageEditor: static () => { },
                        TimeTrials: static () => { },
                        Unavailable: static _ => { },
                        Replays: static () => { },
                        Account: account.Show,
                        Multiplayer: static () => { },
                        MyContent: static () => { },
                        Campaign: static _ => { },
                        Community: static () => { },
                        CampaignEditor: static () => { },
                        Achievements: static () => { },
                        CheckForUpdates: updateFixture ? OfferUpdate : null
                    ),
                    new NFMWorld.DriverInterface.UI.Image
                    {
                        ImageData = logo,
                        Styles = Sx.Styles(
                            width: 100.Percent(),
                            aspectRatio: (float)logo.Width / logo.Height,
                            flexShrink: 0
                        )
                    }
                ),
                account.Build(
                    new AccountView.Actions(
                        SignIn: static (_, _) => { },
                        Register: static () => { },
                        SignOut: account.Hide,
                        Close: account.Hide,
                        ManageAccount: static () => { },
                        Discord: static () => { }
                    ),
                    () => state.IsLoggedIn.Value,
                    () => state.PlayerName.Value,
                    () => deletionPending
                ),
                MainMenuView.SettingsOverlay(),
                FreePlaySetupView.Build(freePlay, static () => { }, freePlay.Close, static () => { }),
                messages.BuildUi()
            ]
        );
    }

    private static Node GarageFixture() => GarageFixture(quickSelect: false);

    private static Node GarageFixture(bool quickSelect)
    {
        var garage = UiState.Garage;
        CarStatsViewModel Car(string name, string collection, string fileName = "")
            => new(fileName.Length > 0 ? fileName : name, name, collection, 0, 0, 0, 0, 0, 0, 0, 0, 0);

        CarStatsViewModel WithStats(CarStatsViewModel car) => car with
        {
            TopSpeed = 0.82,
            Acceleration = 0.64,
            Handling = 0.71,
            PowerSave = 0.55,
            Strength = 0.48,
            MaxHealth = 0.9,
            Stunting = 0.76,
            Hypergliding = 0.38,
            Abing = 0.6
        };

        var local = new[] { Car("Bullet", "NFMM"), Car("Monster", "NFMM"), Car("Mega", "NFMM"), Car("F1", "NFMM") };
        var user = new[] { Car("My Custom Car", "User"), Car("Prototype", "User") };
        var saved = new List<CarStatsViewModel>
        {
            Car("Sunset Racer", GarageView.SavedCategory, "archive/" + new string('a', 64)) with { Author = "maxine" },
            Car("Night Runner", GarageView.SavedCategory, "archive/" + new string('b', 64)) with { Author = "uwx" },
            Car("Rally Boss", GarageView.SavedCategory, "archive/" + new string('c', 64)) with { Author = "maxine" },
            Car(
                "A Very Long Public Car Name That Should Not Move The List Sideways",
                GarageView.SavedCategory,
                "archive/" + new string('d', 64)
            )
                with { Author = "a-rather-long-author-name" }
        };
        for (var i = 0; i < 16; i++)
            saved.Add(Car($"Saved Car {i + 1}", GarageView.SavedCategory, "archive/" + $"{i + 1:x64}") with
            {
                Author = "another-author"
            });
        garage.Categories.Value = ["NFMM", "User", GarageView.SavedCategory];
        garage.Category.Value = "NFMM";
        garage.Collections.Value = [new CarCollectionViewModel("NFMM", local)];
        garage.CurrentCar.Value = WithStats(local[0]);
        garage.OnlineSource.Value = false;
        garage.OnlineStatus.Value = "";
        garage.Page.Value = GaragePage.Home;
        garage.HomeCursor.Value = 0;
        garage.SearchQuery.Value = "";
        garage.ColorSlots.Value =
        [
            new UiState.GarageColorSlot(0, new Color3(41, 41, 41)),
            new UiState.GarageColorSlot(1, new Color3(215, 215, 215))
        ];
        garage.PaintPresets.Value = CarPaint.GetPresets("");
        garage.PaintPresetIndex.Value = -1;
        garage.NamingPaintPreset.Value = false;
        garage.Section.Value = GarageCustomizeSection.Paint;
        garage.SectionControls.Value = [];

        return quickSelect ? GarageView.BuildQuickSelect(Actions()) : GarageView.Build(Actions());

        GarageView.Actions Actions() => new(
            CarSelected: (collection, fileName) =>
            {
                IEnumerable<CarStatsViewModel> cars = collection == GarageView.SavedCategory ? saved
                        : collection == "User" ? user : local;
                if (cars.FirstOrDefault(car => car.FileName == fileName) is { } picked)
                    garage.CurrentCar.Value = WithStats(picked);
            },
            Confirm: () => { },
            Back: () => { },
            CategorySelected: category =>
            {
                garage.Category.Value = category;
                garage.Collections.Value = category == GarageView.SavedCategory
                        ? [new CarCollectionViewModel("Race cars", saved.Take(2).ToArray()),
                            new CarCollectionViewModel("Uncategorized", saved.Skip(2).ToArray())]
                        : [new CarCollectionViewModel(category, category == "User" ? user : local)];
            },
            OnlineSearch: _ => { },
            Navigate: page => garage.Page.Value = page,
            ActivateHome: index =>
            {
                if (index < 0 || index >= GarageView.HomeEntries.Count)
                    return;
                garage.HomeCursor.Value = index;
                var entry = GarageView.HomeEntries[index];

                if (!entry.Enabled)
                    return;

                switch (entry.Action)
                {
                    case GarageHomeAction.ChangeCar:
                        garage.Page.Value = GaragePage.Cars;

                        break;
                    case GarageHomeAction.CustomizeCar:
                        ShowGarageSlots();
                        garage.Page.Value = GaragePage.Colors;

                        break;
                    case GarageHomeAction.Inventory:
                        ShowGarageInventoryTab(GarageInventoryTab.All);
                        garage.Page.Value = GaragePage.Inventory;

                        break;
                    case GarageHomeAction.Shop:
                        ShowGarageInventoryTab(GarageInventoryTab.Shop);
                        garage.Page.Value = GaragePage.Inventory;

                        break;
                }
            },
            InventoryTab: tab => ShowGarageInventoryTab(tab),
            CustomizeTab: section => garage.Section.Value = section,
            SetCosmeticCursor: index =>
            {
                garage.CustomizeTabsFocused.Value = false;
                garage.ControlCursor.Value = index;
            },
            ClickTile: index => garage.ControlCursor.Value = index,
            ApplyPaintPreset: index =>
            {
                var colors = garage.PaintPresets.Value[index].Colors;
                foreach (var slot in garage.ColorSlots.Value)
                    if (slot.Slot < colors.Count && colors[slot.Slot] is { } color)
                        slot.Set(color);
                garage.PaintPresetIndex.Value = index;
            },
            SavePaintPreset: name =>
            {
                name = name.Trim();

                if (name.Length == 0
                    || garage.PaintPresets.Value.Any(
                        preset => preset.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
                    ))
                    return "Choose a new preset name.";

                var colors = new Color3?[CarPaint.SlotCount];
                foreach (var slot in garage.ColorSlots.Value)
                    colors[slot.Slot] = slot.Color;
                garage.PaintPresetIndex.Value = garage.PaintPresets.Value.Count;
                garage.PaintPresets.Value = [.. garage.PaintPresets.Value, new CarPaintPreset(name, colors)];
                garage.NamingPaintPreset.Value = false;
                garage.ControlCursor.Value = 0;
                FocusManager.ClearFocus();

                return null;
            }
        );
    }

    /// <summary>The colour slots of the fixture car; garage-inventory-live has the real ones.</summary>
    private static void ShowGarageSlots()
    {
        var garage = UiState.Garage;
        string[] labels = ["Hue", "Saturation", "Brightness"];
        var slots = garage.ColorSlots.Value;
        garage.OpenSlot.Value = "";
        garage.MainControlCount = slots.Count;
        garage.ControlCursor.Value = 0;
        garage.SectionControls.Value =
        [
            .. slots.Select((slot, index) => new GarageControl
            {
                Kind = GarageControlKind.Slot, Id = $"Paint {slot.Slot} color", Label = "Color", Header = slot.Name,
                Title = slot.Name, Selected = index == 0, Swatches = [slot]
            }),
            .. labels.Select((label, channel) => new GarageControl
            {
                Kind = GarageControlKind.Channel, Id = "Paint 0 color " + label, Label = label,
                Header = channel == 0 ? "Paint color" : null, Color = slots[0], Channel = channel,
                SetChannel = value => slots[0].SetChannel(channel, value)
            })
        ];
    }

    /// <summary>Representative tiles for each inventory tab; the game builds them from owned items.</summary>
    private static void ShowGarageInventoryTab(GarageInventoryTab tab)
    {
        var garage = UiState.Garage;
        var nextId = 0;

        (GarageInventoryTab Tab, CosmeticItem Item) Item(
            GarageInventoryTab category,
            string name,
            CosmeticKind kind,
            string value,
            ItemRarity rarity,
            params int[] colors
        ) => (category, new CosmeticItem(++nextId, name, kind, value, colors, false, rarity));

        const GarageInventoryTab paint = GarageInventoryTab.Paint;
        const GarageInventoryTab outline = GarageInventoryTab.Outline;
        const GarageInventoryTab trail = GarageInventoryTab.Trail;
        const GarageInventoryTab wreck = GarageInventoryTab.Wreck;
        var items = new[]
        {
            Item(paint, "Blue Flame Flames", CosmeticKind.Pattern, "Flames", ItemRarity.UltraRare, 0x2E7BFF),
            Item(paint, "Rose Gold Glitter", CosmeticKind.Pattern, "Glitter", ItemRarity.UltraRare, 0xE0A899),
            Item(trail, "Storm Trail", CosmeticKind.Trail, "Lightning", ItemRarity.UltraRare, 0x6FB7FF, 0xFFFFFF),
            Item(wreck, "Ascension Wreck", CosmeticKind.Wasted, "Ascend", ItemRarity.UltraRare, 0xFFE9A8),
            Item(outline, "Stonecold", CosmeticKind.Stonecold, "", ItemRarity.UltraRare),
            Item(paint, "Crimson Checker", CosmeticKind.Pattern, "Checker", ItemRarity.Rare, 0xB3122E),
            Item(paint, "Racing Gold Diagonal Stripes", CosmeticKind.Pattern, "DiagonalStripes", ItemRarity.Rare, 0xD4AF37),
            Item(paint, "Gold Stars", CosmeticKind.Pattern, "Stars", ItemRarity.Rare, 0xE8C14A),
            Item(paint, "Electric Blue Hexagons", CosmeticKind.Pattern, "Hexagons", ItemRarity.Rare, 0x1E90FF),
            Item(paint, "Titanium Carbon Fiber", CosmeticKind.Pattern, "CarbonFiber", ItemRarity.Rare, 0x8C929B),
            Item(paint, "Metal Flake", CosmeticKind.Coat, "Flake", ItemRarity.Rare),
            Item(paint, "Three-Stop Gradient", CosmeticKind.ThreeStopGradient, "", ItemRarity.Rare, 0xFF7A18, 0x6A35C2),
            Item(outline, "Custom Outline", CosmeticKind.OutlineColor, "", ItemRarity.Rare, 0xFFFFFF),
            Item(
                outline,
                "Custom Outline Gradient",
                CosmeticKind.OutlineGradient,
                "",
                ItemRarity.Rare,
                0xFF2E88,
                0x2E7BFF
            ),
            Item(trail, "Party Trail", CosmeticKind.Trail, "Confetti", ItemRarity.Rare, 0xFF4D6D, 0x3DA5FF),
            Item(trail, "Rainbow Trail", CosmeticKind.Trail, "Rainbow", ItemRarity.Rare, 0xFF0000, 0x0000FF),
            Item(trail, "Custom Dust", CosmeticKind.DustColor, "", ItemRarity.Rare, 0xC8A2FF),
            Item(trail, "Redline Rubber", CosmeticKind.SkidMarks, "", ItemRarity.Rare, 0xA3122A),
            Item(wreck, "Explosive Exit", CosmeticKind.Wasted, "Explosion", ItemRarity.Rare, 0xFF7A18),
            Item(wreck, "Short Circuit Wreck", CosmeticKind.Wasted, "ShortCircuit", ItemRarity.Rare, 0x48C8FF),
            Item(wreck, "Frozen Wreck", CosmeticKind.Wasted, "Frozen", ItemRarity.Rare, 0xBFE9FF),
            Item(trail, "Stardust Trail", CosmeticKind.Trail, "Stars", ItemRarity.Uncommon, 0xFFD45A, 0xFFF6D5),
            Item(trail, "Bubble Trail", CosmeticKind.Trail, "Bubbles", ItemRarity.Uncommon, 0x7FD4FF, 0xE8FAFF),
            Item(wreck, "Confetti Wreck", CosmeticKind.Wasted, "Confetti", ItemRarity.Uncommon, 0xFF5C8A),
            Item(wreck, "Cold Fire", CosmeticKind.Wasted, "TintedFire", ItemRarity.Uncommon, 0x40A0FF),
            Item(GarageInventoryTab.Wheels, "Gold Spokes", CosmeticKind.Wheel, "archive/gold", ItemRarity.Uncommon),
            Item(paint, "Graphite Camo", CosmeticKind.Pattern, "Camo", ItemRarity.Common, 0x1C1C20),
            Item(paint, "Graphite Dots", CosmeticKind.Pattern, "Dots", ItemRarity.Common, 0x1C1C20),
            Item(trail, "Burnt Rubber", CosmeticKind.SkidMarks, "", ItemRarity.Common, 0x1E1E1E)
        };
        List<GarageControl> controls =
        [
            .. items.Where(entry => tab is GarageInventoryTab.All or GarageInventoryTab.Shop || entry.Tab == tab)
            .OrderBy(entry => tab == GarageInventoryTab.Shop && (entry.Item.Id is 13 or 14 or 16 or 17))
            .Select(entry => new GarageControl
                    {
                        Kind = GarageControlKind.Tile, Id = $"Item {entry.Item.Id}", Label = entry.Item.Name,
                        Item = entry.Item, Selected = tab == GarageInventoryTab.Shop && entry.Item.Id is 6 or 22,
                        Locked = tab == GarageInventoryTab.Shop && (entry.Item.Id is 13 or 14 or 16 or 17),
                        Value = tab != GarageInventoryTab.Shop ? "" : entry.Item.Id is 6 or 22 ? "OWNED"
                            : entry.Item.Id is 13 or 14 or 16 or 17 ? "DONATOR" : "600 MP"
                    }
                )
        ];

        garage.MainControlCount = controls.Count;

        if (tab == GarageInventoryTab.Shop)
            controls.Add(new GarageControl
            {
                Kind = GarageControlKind.Button, Id = "Shop copy code", Label = "COPY SUPPORTER CODE"
            });

        garage.InventoryTab.Value = tab;
        garage.SupporterCode.Value = "NFMW-7K2Q9D";
        garage.MadnessPoints.Value = 340;
        garage.InventoryStatus.Value = "";
        garage.CustomizeTabsFocused.Value = false;
        garage.SectionControls.Value = controls;
        garage.ControlCursor.Value = 0;
    }

    /// <summary>
    /// The select list over the shipped stages, so the harness shows the names the game really
    /// reads out of each stage file rather than fixture labels.
    /// </summary>
    private static Node? StageSelectLocalFixture()
    {
        var ids = MenuPreferences.GetStages(VFS);

        if (ids.Length == 0)
            return null;

        var names = MenuPreferences.GetStageNames(VFS);
        var state = new StageSelectState();
        var collections = ids.Select(id => id.Contains('/') ? id[..id.IndexOf('/')] : "stages")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var collection = collections.Contains("nfm1") ? "nfm1" : collections[0];
        var stages = ids
            .Where(id => id.StartsWith(collection + "/", StringComparison.OrdinalIgnoreCase))
            .Select(id => new StageOption(
                    id,
                    names.TryGetValue(id, out var name) ? name : id[(id.LastIndexOf('/') + 1)..]
                )
            )
            .ToArray();

        StageOption[] StagesIn(string collectionId)
        {
            var search = state.Search.Value.Trim();

            return [.. ids
                .Where(id => id.StartsWith(collectionId + "/", StringComparison.OrdinalIgnoreCase))
                .Where(id => search.Length == 0
                             || id.Contains(search, StringComparison.OrdinalIgnoreCase)
                             || (names.TryGetValue(id, out var name)
                                 && name.Contains(search, StringComparison.OrdinalIgnoreCase))
                )
                .Select(id => new StageOption(
                        id,
                        names.TryGetValue(id, out var name) ? name : id[(id.LastIndexOf('/') + 1)..]
                    )
                )];
        }

        state.Collections.Value = collections;
        state.Collection.Value = collection;
        state.Stages.Value = stages;
        state.Selected.Value = stages[0].Id;
        state.ConfirmEnabled.Value = true;

        return StageSelectView.Build(
            state,
            new StageSelectView.Actions(
                CollectionSelected: id =>
                {
                    state.Collection.Value = id;
                    state.Stages.Value = StagesIn(id);
                    state.ConfirmEnabled.Value = state.Stages.Value.Count > 0;
                },
                StageSelected: id => state.Selected.Value = id,
                SearchChanged: query =>
                {
                    state.Search.Value = query;
                    state.Stages.Value = StagesIn(state.Collection.Value);
                    if (state.Stages.Value.Count > 0 && state.Stages.Value.All(stage => stage.Id != state.Selected.Value))
                        state.Selected.Value = state.Stages.Value[0].Id;
                    state.ConfirmEnabled.Value = state.Stages.Value.Count > 0;
                },
                Confirm: () => { },
                Back: () => { },
                SourceSelected: _ => { },
                OnlineSearch: _ => { }
            )
        );
    }

    /// <summary>
    /// The real lobby with its create dialog open over the 78 shipped stages, more than its list
    /// can show: the case where a selector that refuses to scroll loses the rows below the fold.
    /// </summary>
    private static Node LobbyCreateFixture()
    {
        var lobby = UiState.Lobby;
        lobby.Reset();
        lobby.Connected.Value = true;
        lobby.Status.Value = "Connected";

        static void SeedGamemodeConfig(UiState.LobbyState state)
        {
            // Mirrors LobbyPhase.OnSetGamemode: the phase publishes the schema, and the
            // defaults are what the dropdowns show.
            var fields = GamemodeCatalog.ConfigFields(
                state.SelectedGamemode.Value
            );
            state.GamemodeFields.Value = fields;

            state.GamemodeConfig.Value = GamemodeCatalog.DefaultRules(fields);
        }

        SeedGamemodeConfig(lobby);

        // Mirrors LobbyPhase.OnOpenCreate: the phase fills CreateStages, the dialog only renders it.
        var local = LobbyStageSelectionForHarness();
        lobby.SelectedStage.Value = local.FirstOrDefault()?.Id ?? "";
        LobbyStageSelection.ShowLocal(lobby.CreateStages, local, lobby.SelectedStage.Value);
        lobby.Page.Value = LobbyPage.Create;

        return LobbyView.Build(
            new LobbyView.Actions(
                Join: _ => { },
                Leave: () => { },
                StartRace: _ => { },
                SetReady: _ => { },
                Create: () => { },
                Refresh: () => { },
                SendChat: _ => { },
                Back: () => { },
                OpenCreate: () => lobby.Page.Value = LobbyPage.Create,
                CloseCreate: () => lobby.Page.Value = LobbyPage.Room,
                OpenSession: id =>
                {
                    lobby.SelectedSessionId.Value = id;
                    lobby.ViewedSessionId.Value = id;
                    lobby.Page.Value = LobbyPage.Match;
                },
                CloseSession: () =>
                {
                    lobby.ViewedSessionId.Value = null;
                    lobby.Page.Value = LobbyPage.Room;
                },
                Spectate: _ => { },
                SetStage: stage =>
                {
                    // Mirrors LobbyPhase.OnSelectStage: only an accepted stage becomes the
                    // session's, and the selector state is the one that draws the highlight.
                    if (LobbyStageSelection.Select(lobby.CreateStages, stage))
                        lobby.SelectedStage.Value = stage;
                },
                SetStageSearch: _ => { },
                // The archive is network work, so the fixture lists a fixed public set instead:
                // the point of the capture is the ONLINE layout, not the HTTP client.
                SetStageSource: online =>
                {
                    if (online)
                    {
                        var publicStages = PublicStagesForHarness();
                        LobbyStageSelection.ShowRemote(lobby.CreateStages, publicStages);
                        lobby.CreateStages.Status.Value = $"{publicStages.Count} public stage(s). Pick one to use it.";
                    }
                    else
                    {
                        LobbyStageSelection.ShowLocal(
                            lobby.CreateStages,
                            LobbyStageSelectionForHarness(),
                            lobby.SelectedStage.Value
                        );
                    }
                },
                SearchStagesOnline: _ => { },
                SetMaxPlayers: value => lobby.MaxPlayers.Value = value,
                SetBots: value => lobby.BotCount.Value = value,
                SetConfig: (name, value) => lobby.GamemodeConfig.Value =
                    new Dictionary<string, string>(lobby.GamemodeConfig.Value) { [name] = value },
                ApplyRulePreset: lobby.ApplyRulePreset,
                SaveRulePreset: (name, previous) => SaveHarnessRulePreset(lobby, name, previous),
                SetGameRule: (_, _, _) => { },
                KickGamePlayer: (_, _) => { },
                InviteGamePlayer: (_, _) => { },
                SetGamemode: id =>
                {
                    lobby.SelectedGamemode.Value = id;
                    lobby.ActiveSavedRulePreset.Value = null;
                    SeedGamemodeConfig(lobby);
                },
                ChangeCar: () => { },
                CopyCar: _ => { },
                CopyColors: _ => { },
                PreviewStage: _ => { },
                SetTeam: (_, _, _) => { },
                ChangeBotCar: (_, _) => { },
                BrowseGamemodes: () => { }
            )
        );
    }

    /// <summary>
    /// The room page: a players rail, a games table, and room chat. Fixed data because the lobby
    /// protocol is server work; this capture is about the layout and the row states.
    /// </summary>
    private static Node LobbyRoomFixture()
    {
        var lobby = SeedLobbyRoom();
        lobby.Page.Value = LobbyPage.Room;

        return LobbyView.Build(LobbyActions(lobby));
    }

    /// <summary>
    /// A created game's match lobby: slots, status, game details and the game chat, including a
    /// line forwarded out of the race.
    /// </summary>
    private static Node RaceChatFixture()
        => RaceChatView.Build(SeedRaceChat(), () => false, () => false, _ => { }, () => { });

    private static RaceChatState SeedRaceChat()
    {
        var chat = new RaceChatState();
        chat.Open.Value = true;
        chat.Receive("tiki", "gg, that was close", new Color(0, 128, 255));
        chat.Receive("DR Monstaa", "watch the flag \U0001F3F3\uFE0F\u200D\U0001F308", new Color(120, 220, 130));
        chat.Receive(
            "tiki",
            "supercalifragilisticexpialidocioussupercalifragilisticexpialidocious \U0001F600",
            new Color(0, 128, 255)
        );
        chat.Receive("maxine", "nice one \U0001F600\U0001F525 :shock: :D", new Color(255, 170, 50));
        chat.Receive("tiki", ":bounce: :lol: xd \u00AC_\u00AC", new Color(0, 128, 255));

        return chat;
    }

    private static Node LobbyMatchFixture(uint? sessionId = null, int teams = 0)
    {
        var lobby = SeedLobbyRoom();
        if (teams > 0)
            lobby.Sessions.Value =
            [
                .. lobby.Sessions.Value.Select(session => session with
                {
                    GamemodeLabel = "Team Fixture",
                    Teams = teams,
                    MinPlayers = 3,
                    Slots =
                    [
                        .. session.Slots.Select(slot => slot.IsEmpty ? slot : slot with
                        {
                            Team = slot.Slot % teams + 1,
                            PlayerId = slot.PlayerId == Guid.Empty ? Guid.NewGuid() : slot.PlayerId
                        })
                    ]
                })
            ];
        var session = sessionId is { } id
            ? lobby.Sessions.Value.First(candidate => candidate.Id == id)
            : lobby.Sessions.Value[0];
        lobby.SelectedSessionId.Value = session.Id;
        lobby.ViewedSessionId.Value = session.Id;
        lobby.Page.Value = LobbyPage.Match;
        var previewName = new Signal<string?>(null);
        var soundtrackPlaying = new Signal<bool>(false);
        var preview = new StageSelectState();
        preview.DescriptionLines.Value = ["Keep the inside line at the final hall."];

        return LobbyView.Build(
            LobbyActions(lobby) with
            {
                PreviewStage = id2 =>
            {
                soundtrackPlaying.Value = false;
                previewName.Value = lobby.Sessions.Value.FirstOrDefault(candidate => candidate.Id == id2)?.StageName;
            }
            },
            Sx.Show(
                () => previewName.Value is not null,
                () => LobbyView.StagePreviewWindow(
                    () => previewName.Value!,
                    preview,
                    () => null,
                    () => previewName.Value = null,
                    soundtrackLabel: () => soundtrackPlaying.Value ? "STOP SOUNDTRACK" : "PLAY SOUNDTRACK",
                    soundtrackLoading: () => false,
                    toggleSoundtrack: () => soundtrackPlaying.Value = !soundtrackPlaying.Value
                )
            )
        );
    }

    private static UiState.LobbyState SeedLobbyRoom()
    {
        var lobby = UiState.Lobby;
        lobby.Reset();
        lobby.Connected.Value = true;
        lobby.Status.Value = "Signed in as tiki";

        var self = Guid.NewGuid();
        var maxine = Guid.NewGuid();
        var dr = Guid.NewGuid();

        lobby.Players.Value =
        [
            new UiState.LobbyPlayer(self, "tiki", "The Awesome Radical One · Class X", new Color(0, 128, 255), true),
            new UiState.LobbyPlayer(maxine, "maxine", "NFM 2 · Class A", new Color(255, 170, 50), false),
            new UiState.LobbyPlayer(dr, "DR Monstaa", "Ancient · Class B", new Color(120, 220, 130), false)
        ];

        var open = new UiState.LobbySession(
            1,
            "tiki",
            "The 45 Degree Gun Run",
            2,
            4,
            SessionState.NotStarted,
            IsMember: true,
            IsCreator: true,
            DefaultGamemodes.PvP,
            "PvP",
            [
                new UiState.LobbySessionSetting(
                    "Race constraint",
                    "Both",
                    new GamemodeConfigField(
                        "constraint",
                        "Race constraint",
                        [new("Racing", "racing"), new("Wasting", "wasting"), new("Both", "both")]
                    ),
                    "both"
                ),
                new UiState.LobbySessionSetting("Converging walls", "Off")
            ],
            [
                new UiState.LobbySessionSlot(
                    0,
                    "tiki",
                    "The Awesome Radical One · Class X",
                    new Color(0, 128, 255),
                    [new Color(0, 128, 255)],
                    false,
                    false,
                    true
                ),
                new UiState.LobbySessionSlot(
                    1,
                    "maxine",
                    "NFM 2 · Class A",
                    new Color(255, 170, 50),
                    [new Color(255, 170, 50), new Color(30, 30, 30)],
                    false,
                    false,
                    false
                ),
                new UiState.LobbySessionSlot(2, "Empty", "Waiting for player...", default, null, false, true, false),
                new UiState.LobbySessionSlot(
                    3,
                    "Rusty",
                    "Bot · Class C",
                    new Color(190, 120, 90),
                    null,
                    true,
                    false,
                    false,
                    PlayerId: Guid.NewGuid()
                )
            ],
            [],
            [],
            0
        );

        var racing = new UiState.LobbySession(
            2,
            "maxine",
            "The Hall without a Wall",
            3,
            4,
            SessionState.Started,
            IsMember: false,
            IsCreator: false,
            DefaultGamemodes.PvP,
            "PvP",
            [
                new UiState.LobbySessionSetting("Race constraint", "Racing"),
                new UiState.LobbySessionSetting("Converging walls", "3 min")
            ],
            [
                new UiState.LobbySessionSlot(
                    0,
                    "maxine",
                    "NFM 2 · Class A",
                    new Color(255, 170, 50),
                    [new Color(255, 170, 50)],
                    false,
                    false,
                    false
                ),
                new UiState.LobbySessionSlot(
                    1,
                    "DR Monstaa",
                    "Ancient · Class B",
                    new Color(120, 220, 130),
                    [new Color(120, 220, 130)],
                    false,
                    false,
                    false
                ),
                new UiState.LobbySessionSlot(
                    2,
                    "tiki",
                    "The Awesome Radical One · Class X",
                    new Color(0, 128, 255),
                    [new Color(0, 128, 255)],
                    false,
                    false,
                    false
                ),
                new UiState.LobbySessionSlot(3, "Empty", "Waiting for player...", default, null, false, true, false)
            ],
            [
                new UiState.LobbyStanding(maxine, "maxine", 0, 1, false, false, 3, 72, 45),
                new UiState.LobbyStanding(dr, "DR Monstaa", 1, 1, false, false, 3, 33, 14),
                new UiState.LobbyStanding(self, "tiki", 2, 0, true, false, 3, 20, 100)
            ],
            [],
            0
        );

        var finished = new UiState.LobbySession(
            3,
            "DR Monstaa",
            "The Hall without a Wall",
            2,
            4,
            SessionState.Finished,
            IsMember: false,
            IsCreator: false,
            DefaultGamemodes.PvP,
            "PvP",
            [
                new UiState.LobbySessionSetting("Race constraint", "Racing"),
                new UiState.LobbySessionSetting("Converging walls", "3 min")
            ],
            [
                new UiState.LobbySessionSlot(
                    0,
                    "maxine",
                    "NFM 2 · Class A",
                    new Color(255, 170, 50),
                    [new Color(255, 170, 50)],
                    false,
                    false,
                    false
                ),
                new UiState.LobbySessionSlot(
                    1,
                    "DR Monstaa",
                    "Ancient · Class B",
                    new Color(120, 220, 130),
                    [new Color(120, 220, 130)],
                    false,
                    false,
                    false
                ),
                new UiState.LobbySessionSlot(
                    2,
                    "tiki",
                    "The Awesome Radical One · Class X",
                    new Color(0, 128, 255),
                    [new Color(0, 128, 255)],
                    false,
                    false,
                    false
                )
            ],
            [],
            [
                new UiState.LobbyStanding(maxine, "maxine", 0, 3, false, false, 3, 91, 49),
                new UiState.LobbyStanding(dr, "DR Monstaa", 1, 2, false, false, 3, 50, 95),
                new UiState.LobbyStanding(self, "tiki", 2, 1, true, true, 3, 20, 100)
            ],
            DateTimeOffset.UtcNow.AddSeconds(45).ToUnixTimeMilliseconds()
        );

        lobby.NowUnixMs.Value = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        lobby.Sessions.Value = [open, racing, finished];
        lobby.CurrentSession.Value = open;
        List<UiState.LobbyChatLine> chat =
        [
            new UiState.LobbyChatLine(1, 0, Guid.Empty, "<System>", "tiki has joined the room.", default, true),
            new UiState.LobbyChatLine(
                2,
                0,
                maxine,
                "maxine",
                "anyone up for gun run? \U0001F3C1\U0001F600",
                new Color(255, 170, 50),
                false
            ),
            new UiState.LobbyChatLine(3, 1, self, "tiki", "made one, 2 slots free", new Color(0, 128, 255), false),
            new UiState.LobbyChatLine(4, 1, maxine, "maxine", "joining", new Color(255, 170, 50), false),
            new UiState.LobbyChatLine(
                5,
                2,
                dr,
                "DR Monstaa",
                "that wall is closing fast \U0001F525",
                new Color(120, 220, 130),
                false
            )
        ];

        // Enough room lines that a chat pane which grows with its content would squeeze the
        // games list; the room capture should show a scrolling transcript instead.
        for (var i = 0; i < 30; i++)
            chat.Add(
                new UiState.LobbyChatLine(
                    100 + i,
                    0,
                    self,
                    "tiki",
                    i == 29 ? $"room message {i + 1} \U0001F600\U0001F3C1 {new string('x', 200)}" : $"room message {i + 1}",
                    new Color(0, 128, 255),
                    false
                )
            );

        lobby.Chat.Value = chat;

        return lobby;
    }

    private static string? SaveHarnessRulePreset(UiState.LobbyState lobby, string name, string? previousName)
    {
        try
        {
            lobby.SavedRulePresets.Value = PvpRulePresetConfig.WithPreset(
                lobby.SavedRulePresets.Value,
                name,
                previousName,
                lobby.GamemodeFields.Value,
                lobby.GamemodeConfig.Value
            );
            lobby.ActiveSavedRulePreset.Value = name.Trim();

            return null;
        }
        catch (ArgumentException ex)
        {
            return ex.Message;
        }
    }

    private static LobbyView.Actions LobbyActions(UiState.LobbyState lobby)
        => new(
            Join: _ => { },
            Leave: () => { },
            StartRace: _ => { },
            SetReady: ready =>
            {
                lobby.Sessions.Value = lobby.Sessions.Value.Select(session => session.Id == lobby.ViewedSessionId.Value
                    ? session with
                    {
                        Slots = session.Slots.Select(slot => slot.IsSelf ? slot with { IsReady = ready } : slot).ToArray()
                    }
                    : session).ToArray();
            },
            Create: () => { },
            Refresh: () => { },
            SendChat: message => lobby.Chat.Value =
                [.. lobby.Chat.Value, new UiState.LobbyChatLine(
                    99,
                    lobby.Page.Value == LobbyPage.Match ? lobby.ViewedSessionId.Value ?? 0 : 0,
                    Guid.Empty,
                    "tiki",
                    message,
                    new Color(0, 128, 255),
                    false
                )],
            Back: () => { },
            OpenCreate: () => lobby.Page.Value = LobbyPage.Create,
            CloseCreate: () => lobby.Page.Value = LobbyPage.Room,
            OpenSession: id =>
            {
                lobby.SelectedSessionId.Value = id;
                lobby.ViewedSessionId.Value = id;
                lobby.Page.Value = LobbyPage.Match;
            },
            CloseSession: () =>
            {
                lobby.ViewedSessionId.Value = null;
                lobby.Page.Value = LobbyPage.Room;
            },
            Spectate: _ => { },
            SetStage: _ => { },
            SetStageSearch: _ => { },
            SetStageSource: _ => { },
            SearchStagesOnline: _ => { },
            SetMaxPlayers: value => lobby.MaxPlayers.Value = value,
            SetBots: value => lobby.BotCount.Value = value,
            SetConfig: (name, value) => lobby.GamemodeConfig.Value =
                new Dictionary<string, string>(lobby.GamemodeConfig.Value) { [name] = value },
            ApplyRulePreset: lobby.ApplyRulePreset,
            SaveRulePreset: (name, previous) => SaveHarnessRulePreset(lobby, name, previous),
            SetGameRule: (id, name, value) =>
            {
                var session = lobby.Sessions.Value.First(match => match.Id == id);
                var settings = session.Settings.Select(setting =>
                    {
                        if (setting.Field is not { } field || field.Name != name)
                            return setting;
                        var choice = field.Choices.First(option => option.Value == value);

                        return setting with { RawValue = value, Value = choice.Label };
                    }
                ).ToArray();
                lobby.Sessions.Value = [.. lobby.Sessions.Value.Select(match =>
                    match.Id == id ? match with { Settings = settings } : match)];
            },
            KickGamePlayer: (id, playerId) =>
            {
                var match = lobby.Sessions.Value.First(session => session.Id == id);
                var slots = match.Slots.Select(slot => slot.PlayerId == playerId
                    ? new UiState.LobbySessionSlot(slot.Slot, "Empty", "Waiting for player...", default, null, false, true, false)
                    : slot).ToArray();
                lobby.Sessions.Value = [.. lobby.Sessions.Value.Select(session => session.Id == id
                    ? session with { Slots = slots, PlayerCount = slots.Count(slot => !slot.IsEmpty) }
                    : session)];
            },
            InviteGamePlayer: (_, _) => { },
            SetGamemode: id => lobby.SelectedGamemode.Value = id,
            ChangeCar: () => { },
            CopyCar: _ => { },
            CopyColors: _ => { },
            PreviewStage: _ => { },
            SetTeam: (id, playerId, team) => lobby.Sessions.Value =
            [
                .. lobby.Sessions.Value.Select(session => session.Id == id
                    ? session with
                    {
                        Slots = [.. session.Slots.Select(slot => slot.PlayerId == playerId ? slot with { Team = team } : slot)]
                    }
                    : session)
            ],
            ChangeBotCar: (id, botId) => lobby.Sessions.Value =
            [
                .. lobby.Sessions.Value.Select(session => session.Id == id
                    ? session with
                    {
                        Slots = [.. session.Slots.Select(slot => slot.PlayerId == botId ? slot with { Car = "Changed car" } : slot)]
                    }
                    : session)
            ],
            BrowseGamemodes: () => { }
        );

    /// <summary>
    /// The local stage list exactly as the lobby builds it. The archive search is network work, so
    /// a fixture only ever shows LOCAL; the compact fixture covers an online-shaped list.
    /// </summary>
    private static IReadOnlyList<StageOption> LobbyStageSelectionForHarness()
        => LobbyStageSelection.LocalStages(
            GameSparker.GetAvailableStages(),
            GameSparker.GetAvailableStageNames()
        );

    /// <summary>Stand-in archive results, so the fixture can capture the ONLINE list offline.</summary>
    private static IReadOnlyList<StageOption> PublicStagesForHarness()
        => Enumerable.Range(1, 22)
            .Select(i => new StageOption(
                // Each id has to be distinct: Sx.For keys rows by value, so a repeated id would
                // collapse two rows into one and make a click target ambiguous.
                    "archive/" + i.ToString("x2") + new string('a', 62),
                    $"Public Stage {i}",
                    i % 4 == 0 ? "a-rather-long-author-name" : "another-author"
                )
            )
            .ToArray();

    /// <summary>
    /// The compact selector in a plain dialog, with more rows than fit: a standalone layout
    /// stress for the selector itself. <c>lobby-create</c> covers the real dialog.
    /// </summary>
    private static Node StageSelectCompactFixture()
    {
        var state = new StageSelectState();
        var stages = Enumerable.Range(1, 18)
            .Select(i => new StageOption($"nfm1/{i}_stage", $"Stage {i}", i % 5 == 0 ? "another-author" : null))
            .ToArray();
        state.Collections.Value = ["nfm1"];
        state.Collection.Value = "nfm1";
        state.Stages.Value = stages;
        state.Selected.Value = stages[1].Id;
        state.ConfirmEnabled.Value = false;
        state.Restriction.Value = "Local stages have to be published before they can be raced online.";

        return Sx.View(
            style: () => Sx.Styles(
                width: 100.Percent(),
                height: 100.Percent(),
                alignItems: Align.Center,
                justifyContent: Justify.Center,
                backgroundColor: Theme.Overlay
            ),
            children: Sx.View(
                name: () => "Create dialog",
                // Bounded and scrolling exactly as the lobby's dialog is: only the stage list
                // gives up space, or a long list would push the panel off-screen.
                style: () => Sx.Styles(
                    width: 460,
                    maxHeight: 90.Percent(),
                    minHeight: 0,
                    flexDirection: FlexDirection.Column,
                    overflow: Overflow.Scroll,
                    paddingTop: 18,
                    paddingBottom: 16,
                    paddingLeft: 20,
                    paddingRight: 28,
                    gapRow: 10,
                    borderRadius: 10,
                    borderTop: 1,
                    borderBottom: 1,
                    borderLeft: 1,
                    borderRight: 1,
                    borderColor: Theme.MenuBorder,
                    backgroundColor: Theme.MenuPanel
                ),
                children:
                [
                    Sx.Text(
                        style: () => Sx.TextStyles(
                            fontSize: 20,
                            fontFamily: FontFamily.Adventure,
                            fontStyle: FontStyle.Bold,
                            foregroundColor: Theme.MenuBlue
                        ),
                        layout: () => Sx.Styles(flexShrink: 0),
                        text: () => "CREATE GAME"
                    ),
                    Sx.Text(
                        style: () => Sx.TextStyles(fontSize: 11, foregroundColor: Theme.MenuDim),
                        layout: () => Sx.Styles(flexShrink: 0),
                        text: () => "Stage"
                    ),
                    StageSelectView.Compact(
                        state,
                        new StageSelectView.Actions(
                            CollectionSelected: _ => { },
                            StageSelected: id => state.Selected.Value = id,
                            SearchChanged: _ => { },
                            Confirm: () => { },
                            Back: () => { }
                        )
                    ),
                    Sx.Text(
                        style: () => Sx.TextStyles(fontSize: 11, foregroundColor: Theme.MenuDim),
                        layout: () => Sx.Styles(flexShrink: 0),
                        text: () => "Max players: 4"
                    )
                ]
            )
        );
    }

    private static Node StageSelectFixture()
    {
        var state = new StageSelectState();
        var local = new[]
        {
            new StageOption("nfmm/stage1", "Stage 1"),
            new StageOption("nfmm/stage2", "Stage 2"),
            new StageOption("nfmm/stage3", "Stage 3"),
            new StageOption("nfmm/stage4", "Stage 4"),
            new StageOption("nfmm/stage5", "Stage 5"),
            new StageOption("nfmm/stage6", "Stage 6")
        };
        var online = new[]
        {
            new StageOption("archive/" + new string('a', 64), "Sunset Loop", "maxine"),
            new StageOption("archive/" + new string('b', 64), "Night Run", "uwx"),
            new StageOption("archive/" + new string('c', 64), "Harbour Sprint", "maxine"),
            new StageOption(
                "archive/" + new string('d', 64),
                "A Very Long Public Stage Name That Should Not Move The List Sideways",
                "a-rather-long-author-name"
            )
        }.Concat(
            Enumerable.Range(1, 18).Select(i => new StageOption(
                    "archive/" + new string((char)('e' + i % 10), 64),
                    $"Public Stage {i}",
                    "another-author"
                )
        )
        ).ToArray();

        state.Collections.Value = ["nfmm", "user"];
        state.Collection.Value = "nfmm";
        state.Stages.Value = local;
        state.Selected.Value = local[0].Id;
        state.ConfirmEnabled.Value = true;

        return StageSelectView.Build(
            state,
            new StageSelectView.Actions(
                CollectionSelected: collection =>
                {
                    state.Collection.Value = collection;
                    state.Stages.Value = local
                        .Where(stage => stage.Id.StartsWith(collection + "/", StringComparison.Ordinal))
                        .ToArray();
                },
                StageSelected: id => state.Selected.Value = id,
                SearchChanged: query =>
                {
                    if (state.OnlineSource.Value)
                        return;

                    var search = query.Trim();
                    state.Stages.Value = local
                        .Where(stage => search.Length == 0 || stage.Label.Contains(search, StringComparison.OrdinalIgnoreCase))
                        .ToArray();
                },
                Confirm: () => { },
                Back: () => { },
                SourceSelected: isOnline =>
                {
                    state.OnlineSource.Value = isOnline;
                    state.Stages.Value = isOnline ? online : local;
                    state.Selected.Value = "";
                    state.Status.Value = isOnline ? "3 public stage(s). Pick one to preview it." : "";
                    state.Busy.Value = false;
                },
                OnlineSearch: _ => state.Status.Value =
                    "Could not search the archive: Connection refused (localhost:5288) while requesting assets/search?type=Stage"
            )
        );
    }

    private static Node RaceResultsFixture()
    {
        var finish = new RaceFinishState();
        finish.Won.Value = true;
        finish.StageName.Value = "The Introductory Stage";
        finish.Description.Value = "You finished first in 2:14.503.";

        return RaceFinishView.Summary(finish, () => { });
    }

    private static Node FreePlayFixture()
    {
        var state = new FreePlaySetupState();
        state.Open("nfm1/1", "The Introductory Stage");

        return FreePlaySetupView.Build(state, () => { }, () => { }, () => { });
    }

    private static Node QuickSelectFixture()
    {
        var quick = GarageFixture(quickSelect: true);
        UiState.Garage.Page.Value = GaragePage.Cars;

        return quick;
    }

    private static Node TimeTrialFixture()
    {
        var state = new TimeTrialState();
        state.StageName.Value = "The Introductory Stage";
        state.StageAuthor.Value = "omar";
        state.Laps.Value = 3;
        state.StageReady.Value = true;
        state.CarName.Value = "Tornado Shark";
        state.WorldRecord.Value = 5120;
        state.Ghosts.Value =
        [
            new TimeTrialGhostRow(0, "Your best", 5412, true, Local: true),
            .. Enumerable.Range(1, 8).Select(rank =>
                new TimeTrialGhostRow(rank, "driver_" + rank, 5000 + 120 * rank, rank == 2, Rank: rank))
        ];
        state.SelectedGhosts.Value = 2;

        return TimeTrialView.Build(
            state,
            new TimeTrialView.Actions(
                new StageSelectView.Actions(_ => { }, _ => { }, _ => { }, () => { }, () => { }),
                ChangeCar: () => { },
                ToggleGhost: _ => { },
                WatchGhost: _ => { },
                Play: () => { },
                Back: () => { }
            )
        );
    }

    /// <summary>
    /// The live stage-select overlay (the phase's view) with a phy <c>desc()</c> briefing over the
    /// preview, so the floating text's placement and legibility can be captured.
    /// </summary>
    private static Node StageSelectPreviewFixture()
    {
        var state = new StageSelectState
        {
            BrowserOpen = { Value = true },
            Collections = { Value = ["nfmm", "user"] },
            Collection = { Value = "nfmm" },
            Selected = { Value = "nfmm/stage1" },
            ConfirmEnabled = { Value = true }
        };
        state.Stages.Value =
        [
            new StageOption("nfmm/stage1", "Stage 1"),
            new StageOption("nfmm/stage2", "Stage 2"),
            new StageOption("nfmm/stage3", "Stage 3")
        ];
        state.DescriptionLines.Value =
        [
            "In a forgotten metropolitan civilisation lies an abandoned race track.",
            "Time is not your ally here, only the fastest will survive.",
            "",
            "P.S. Enjoy the scenery :D"
        ];

        return StageSelectView.Preview(
            state,
            new StageSelectView.Actions(
                CollectionSelected: _ => { },
                StageSelected: _ => { },
                SearchChanged: _ => { },
                Confirm: () => { },
                Back: () => { }
            )
        );
    }

    /// <summary>
    /// A dialog with a text field and its right-click menu, for captures of the editing
    /// shortcuts and the context menu. The field is near the bottom so the menu's placement
    /// clamp is exercised by the same fixture.
    /// </summary>
    private static Node TextInputFixture()
    {
        var text = new Signal<string>("hello world");

        return Sx.View(
            style: () => Sx.Styles(
                width: 100.Percent(),
                height: 100.Percent(),
                alignItems: Align.Center,
                justifyContent: Justify.Center,
                backgroundColor: Theme.Overlay
            ),
            children: Sx.View(
                name: () => "Text dialog",
                style: () => Sx.Styles(
                    width: 420,
                    flexDirection: FlexDirection.Column,
                    gapRow: 12,
                    paddingTop: 18,
                    paddingBottom: 18,
                    paddingLeft: 20,
                    paddingRight: 20,
                    borderRadius: 10,
                    borderTop: 1,
                    borderBottom: 1,
                    borderLeft: 1,
                    borderRight: 1,
                    borderColor: Theme.MenuBorder,
                    backgroundColor: Theme.MenuPanel
                ),
                children:
                [
                    Sx.Text(
                        style: () => Sx.TextStyles(
                            fontSize: 20,
                            fontFamily: FontFamily.Adventure,
                            fontStyle: FontStyle.Bold,
                            foregroundColor: Theme.MenuBlue
                        ),
                        layout: () => Sx.Styles(flexShrink: 0),
                        text: () => "TEXT FIELD"
                    ),
                    Sx.View(
                        name: () => "Field",
                        style: () => Sx.Styles(flexShrink: 0),
                        children: Sx.TextInput(
                            style: () => Sx.Styles(
                                width: 100.Percent(),
                                minHeight: 32,
                                paddingTop: 7,
                                paddingBottom: 7,
                                paddingLeft: 10,
                                paddingRight: 10,
                                backgroundColor: new Color(255, 255, 255, 16),
                                borderTop: 1,
                                borderBottom: 1,
                                borderLeft: 1,
                                borderRight: 1,
                                borderColor: new Color(128, 170, 255, 90),
                                borderRadius: 6
                            ),
                            text: () => text.Value,
                            onchange: value => text.Value = value
                        )
                    )
                ]
            )
        );
    }

    /// <summary>
    /// A code editor with a document longer than its viewport, for the multiline editor's
    /// right-click menu. The menu must stay put when the document scrolls.
    /// </summary>
    private static Node TextAreaFixture()
    {
        var source = string.Join(
            "\n",
            Enumerable.Range(0, 60).Select(i => $"line {i}: the quick brown fox jumps over the lazy dog")
        );

        return Sx.View(
            style: () => Sx.Styles(
                width: 100.Percent(),
                height: 100.Percent(),
                paddingTop: 16,
                paddingBottom: 16,
                paddingLeft: 16,
                paddingRight: 16,
                backgroundColor: new Color(12, 18, 30)
            ),
            children: Sx.View(
                name: () => "Code panel",
                style: () => Sx.Styles(flexDirection: FlexDirection.Column, flexGrow: 1, minHeight: 0),
                children: Sx.TextArea(
                    style: () => Sx.Styles(flexGrow: 1, minHeight: 0),
                    textStyle: () => Sx.TextStyles(
                        fontFamily: FontFamily.NotoSans,
                        fontSize: 12,
                        foregroundColor: new Color(220, 232, 255)
                    ),
                    text: () => source,
                    onchange: _ => { }
                )
            )
        );
    }

    /// <summary>The stage or .rad code editor over a shipped file, as the game's editors build it.</summary>
    private static Node CodeEditorFixture(string language)
    {
        var rad = language == "rad";
        var source = VFS.ReadAllText(rad ? "data/models/nfmm/cars/2000tornados.rad" : "data/stages/nfm2/10_ghosts.txt")
            .ReplaceLineEndings("\n");
        GameCodeLanguages.Register(static () => ["nfmm/road", "nfmm/froad", "nfmm/twister", "nfmm/start"]);
        var catalog = rad ? RadLanguage.Catalog : StageLanguage.Catalog;
        var editor = CodeEditorSx.CodeEditor(
            style: () => Sx.Styles(flexGrow: 1, minHeight: 0),
            text: () => source,
            language: rad ? RadLanguage.Id : StageLanguage.Id,
            theme: () => CodeEditorTheme.Nfmw
        );
        editor.Name = "Code editor";
        editor.Analyzer = rope => DirectiveDiagnostics.Analyze(rope, catalog);

        return Sx.View(
            style: () => Sx.Styles(
                width: 100.Percent(),
                height: 100.Percent(),
                flexDirection: FlexDirection.Column,
                paddingTop: 16,
                paddingBottom: 16,
                paddingLeft: 16,
                paddingRight: 16,
                backgroundColor: new Color(12, 18, 30)
            ),
            children: editor
        );
    }

    private static ReplayBrowserPhase ReplayBrowserLocalFixture(string? runId = null)
    {
        NFMWorldLibrary.Content.ContentCache.MountAt(Path.Combine(VFS.WriteRoot!, "archive-cache"));
        using (var cached = VFS.OpenWrite("archive-cache/" + new string('a', 64)))
            cached.Write([1, 2, 3]);

        using (var file = VFS.OpenWrite("data/tts/harness-unreadable.timetrial"))
        using (var compressed = new System.IO.Compression.DeflateStream(file, System.IO.Compression.CompressionLevel.Fastest))
            compressed.Write([1]);

        var recording = new NFMWorldLibrary.Files.SavedTimeTrial(
            "harness/car",
            "harness/stage",
            new StageLoader(),
            new NFMWorldLibrary.Rad.Rad3d([], false, "harness/car")
        ) { RunId = runId };
        using (var file = VFS.OpenWrite("data/tts/harness-valid.timetrial"))
            file.Write(recording.ToBytes());
        using (var file = VFS.OpenWrite("data/tts/pending/harness-duplicate.timetrial"))
            file.Write(recording.ToBytes());

        return new ReplayBrowserPhase();
    }

    private static ReplayBrowserPhase ReplayBrowserUploadFixture()
    {
        var phase = ReplayBrowserLocalFixture("harness-run");
        var recording = VFS.ReadAllBytes("data/tts/harness-valid.timetrial");
        NFMWorldLibrary.Content.TimeTrialSubmissions.Record(
            new NFMWorldLibrary.Backend.TimeTrialCompletion(
                "harness/stage",
                "harness/car",
                0,
                NFMWorldLibrary.Files.SavedTimeTrial.CURRENT_VERSION,
                recording
            ),
            "harness"
        );

        var http = new HttpClient(new ReplayUploadHandler());
        const System.Reflection.BindingFlags fields = System.Reflection.BindingFlags.Instance
                                                      | System.Reflection.BindingFlags
            .NonPublic;
        var account = new AccountManager();
        typeof(AccountManager).GetField("_http", fields)!.SetValue(account, http);
        typeof(AccountManager).GetProperty("ActiveAccount")!
            .SetValue(account, new Account("harness-token", "harness"));
        GameSparker.AccountManager = account;

        return phase;
    }

    private sealed class ReplayUploadHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            // A server that does not verify clients answers without a nonce.
            if (request.RequestUri!.AbsolutePath == "/anticheat/challenge")
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json")
                });
            if (request.RequestUri.AbsolutePath == "/tt/upload")
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest)
                {
                    Content = new StringContent(
                        "{\"error\":\"Replay validation refused (harness).\"}",
                        System.Text.Encoding.UTF8,
                        "application/json"
                    )
                });

            throw new InvalidOperationException("Unexpected harness request: " + request.RequestUri.AbsolutePath);
        }
    }

    /// <summary>
    /// MY CONTENT over a fixed row set: the archive is network work and the harness has none.
    /// </summary>
    private static Node MyContentFixture()
    {
        OwnedAsset Owned(string name, string type, char hash, bool isPublic, bool takedown = false) => new(
            100 + (hash - '0'),
            name,
            type,
            new string(hash, 64),
            54 * 1024,
            hash - '0',
            "Published from the stage editor.",
            new DateTimeOffset(2026, 11, 1 + (hash - '0'), 12, 0, 0, TimeSpan.Zero),
            Eligible: true,
            isPublic,
            takedown
        );

        var state = UiState.MyContent;
        var rows = new[]
        {
            Owned("Dryland Sprint", "Stage", '1', isPublic: true),
            Owned("Sunset Racer", "Car", '2', isPublic: true),
            Owned("Prototype shell", "Car", '3', isPublic: false),
            Owned("Removed texture", "Texture", '4', isPublic: false, takedown: true)
        };
        state.Reset();
        state.Items.Value = rows;

        return MyContentView.Build(
            new MyContentView.Actions(
                Back: static () => { },
                Refresh: () => state.Status.Value = $"{rows.Length} upload(s).",
                Edit: asset =>
                {
                    state.Editing.Value = asset;
                    state.EditName.Value = asset.Name;
                    state.EditDescription.Value = asset.Description ?? "";
                    state.EditPublic.Value = asset.IsPublic;
                },
                ToggleVisibility: asset =>
                {
                    var items = state.Items.Value.ToArray();
                    items[state.Cursor.Value] = asset with { IsPublic = !asset.IsPublic };
                    state.Items.Value = items;
                },
                Delete: asset => state.Status.Value = $"Delete {asset.Name}?",
                Save: () => state.Editing.Value = null,
                CancelEdit: () => state.Editing.Value = null
            )
        );
    }

    private static CampaignEditorPhase CampaignEditorFixture()
    {
        // Loading content installs the headless backend; put the drawing one back.
        var backend = IBackend.Backend;
        BackendGameSparker.Load();
        IBackend.Backend = backend;
        var phase = new CampaignEditorPhase();
        typeof(CampaignEditorPhase)
            .GetMethod("OpenCopy", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(phase, ["nfm1"]);

        return phase;
    }

    private static Node CommunityFixture()
    {
        var state = new CommunityState();
        state.Rows.Value =
        [
            .. Enumerable.Range(1, 12).Select(i => new CommunityCampaignRow(
                    "row" + i,
                    "Campaign " + i,
                    $"{i} stage(s)  ·  campaign_{i}.txt"
                )
            )
        ];

        return CommunityCampaignsView.Build(
            state,
            new CommunityCampaignsView.Actions(
                Back: static () => { },
                SelectTab: tab => state.Tab.Value = tab,
                Search: static () => { },
                LoadMore: static () => { },
                Play: row => state.Status.Value = "Playing " + row.Name
            )
        );
    }

    private static Node ReplayBrowserFixture()
    {
        var state = new ReplayBrowserState();
        var local = new[]
        {
            new ReplayBrowserEntry("data/tts/a.timetrial", "nfmm/stage1", "nfmm/radicalone", "1:24.512", "Uploaded", true, false),
            new ReplayBrowserEntry(
                "data/tts/b.timetrial",
                "nfmm/stage2",
                "nfmm/drifter",
                "0:58.003",
                "Upload pending",
                true,
                true
            ),
            new ReplayBrowserEntry(
                "data/tts/c.timetrial",
                "nfmm/stage3",
                "nfmm/king",
                "2:10.777",
                "Publish required",
                true,
                true
            ),
            new ReplayBrowserEntry(
                "data/tts/d.timetrial",
                "nfmm/stage1",
                "nfmm/2000tornados",
                "1:02.140",
                "Local only",
                true,
                false,
                Outdated: true
            ),
            new ReplayBrowserEntry(
                "data/tts/e.timetrial",
                "a/very/long/custom/stage/name/that/should/not/scroll/sideways",
                "a/very/long/custom/car/name/that/should/also/not/scroll/sideways",
                "3:44.001",
                "Upload refused because the archive rejected the recording version",
                false,
                false
            )
        }.Concat(
            Enumerable.Range(1, 14).Select(i => new ReplayBrowserEntry(
                    $"data/tts/generated{i}.timetrial",
                    $"nfmm/stage{i % 6 + 1}",
                    "nfmm/radicalone",
                    $"{1 + i / 60}:{i % 60:00}.{i * 7 % 1000:000}",
                    "Local only",
                    true,
                    false
                )
            )
        ).ToArray();

        var online = new[]
        {
            new ReplayBrowserEntry(
                "archive:101",
                "nfmm/stage1",
                "nfmm/radicalone",
                "1:19.884",
                "maxine  ·  replay #101",
                true,
                false
            ),
            new ReplayBrowserEntry("archive:99", "nfmm/stage2", "nfmm/drifter", "0:55.210", "uwx  ·  replay #99", true, false),
            new ReplayBrowserEntry(
                "archive:87",
                "nfmm/stage3",
                "nfmm/king",
                "2:04.663",
                "someone-with-a-long-driver-name  ·  replay #87",
                true,
                false,
                Outdated: true
            )
        }.Concat(
            Enumerable.Range(1, 12).Select(i => new ReplayBrowserEntry(
                    $"archive:{50 - i}",
                    $"nfmm/stage{i % 6 + 1}",
                    "nfmm/radicalone",
                    $"{1 + i / 60}:{i % 60:00}.{i * 13 % 1000:000}",
                    $"driver{i}  ·  replay #{50 - i}",
                    true,
                    false
                )
            )
        ).ToArray();

        local = [.. local.Select((entry, index) => entry with
        {
            SavedAt = new DateTimeOffset(2026, 11, 12, 10, 30, 0, TimeSpan.Zero).AddHours(-index)
        })];
        state.Entries.Value = local;

        return ReplayBrowserView.Build(
            state,
            new ReplayBrowserView.Actions(
                Open: id => state.Status.Value = "Playing " + id,
                Upload: id => state.Status.Value = "Uploading " + id,
                UploadAll: () => state.Status.Value = "Uploading 2 recordings...",
                SourceSelected: isOnline =>
                {
                    state.Online.Value = isOnline;
                    state.SelectedId.Value = null;
                    state.Entries.Value = isOnline ? online : local;
                    state.HasMore.Value = isOnline;
                    state.Status.Value = isOnline ? $"{online.Length} published replay(s). Pick one to watch it." : "";
                    state.Busy.Value = false;
                },
                LoadMore: () => state.Status.Value =
                    "Could not reach the archive: Connection refused (localhost:5288) while requesting tt/replays",
                Search: query =>
                {
                    if (!state.Online.Value)
                    {
                        state.Entries.Value = local
                            .Where(e => query.Length == 0
                                        || e.Stage.Contains(query, StringComparison.OrdinalIgnoreCase)
                                        || e.Car.Contains(query, StringComparison.OrdinalIgnoreCase)
                            )
                            .ToArray();

                        return;
                    }

                    state.Entries.Value = online
                        .Where(e => query.Length == 0 || e.Detail.Contains(query, StringComparison.OrdinalIgnoreCase))
                        .ToArray();
                    state.HasMore.Value = false;
                    state.Status.Value = state.Entries.Value.Count == 0
                        ? "No public replays matched."
                        : $"{state.Entries.Value.Count} published replay(s). Pick one to watch it.";
                },
                Back: () => { },
                Delete: id =>
                {
                    local = [.. local.Where(entry => entry.Id != id)];
                    state.Entries.Value = local;
                    state.SelectedId.Value = null;
                    state.Status.Value = "Replay deleted from this device.";
                }
            )
        );
    }

    /// <summary>
    /// Records frames with known camera headings, saves and reloads them the way a replay is, and
    /// drives the race cameras from them. The viewer's own path is ApplyToCar then
    /// RaceCameraDirector.Update, so a camera that ignored the recorded headings lands in the same
    /// place for every frame.
    /// </summary>
    private static Node ReplayCameraFixture()
    {
        var rad = new NFMWorldLibrary.Rad.Rad3d(
            [],
            CarStats.Default,
            new NFMWorldLibrary.Rad.Rad3dWheelDef[4],
            null,
            [],
            [],
            false,
            [],
            "fixture/car"
        );

        var recording = new NFMWorldLibrary.Files.SavedTimeTrial("fixture/car", "fixture/stage", new StageLoader(), rad);
        var source = new NFMWorldLibrary.Backend.BackendCar(rad, 0, 0, 0, true);

        foreach (var heading in new[] { 0, 90, 180, 270 })
        {
            source.CarPhysics.Cxz = (fix64)heading;
            source.CarPhysics.StaticCameraXz = (fix64)heading;
            recording.RecordTick(source);
        }

        var replay = NFMWorldLibrary.Files.SavedTimeTrial.Load(recording.ToBytes())!;
        var car = new NFMWorldLibrary.Backend.BackendCar(rad, 0, 0, 0, true);
        var lines = new List<string> { $"version {replay.Version}" };

        for (var i = 0; i < replay.DemoData.Ticks.Count; i++)
        {
            replay.DemoData.Ticks[i].ApplyToCar(car);

            // A fresh director per frame: the cameras carry smoothing state, so reusing one would
            // report the previous tick's easing rather than this frame's heading.
            var camera = new PerspectiveCamera();
            new RaceCameraDirector().Update(camera, car);
            var follow = $"follow ({camera.Position.X:0}, {camera.Position.Z:0})";

            var staticDirector = new RaceCameraDirector();
            staticDirector.CycleViewMode();
            var staticCamera = new PerspectiveCamera();
            staticDirector.Update(staticCamera, car);
            lines.Add(
                $"frame {i} cxz {car.CarPhysics.Cxz:0} -> {follow}, static ({staticCamera.Position.X:0}, {staticCamera.Position.Z:0})"
            );
        }

        return Sx.View(
            style: () => Sx.Styles(
                flexDirection: FlexDirection.Column,
                paddingTop: 20,
                paddingLeft: 20,
                backgroundColor: Theme.MenuPanel
            ),
            children: lines.Select(line => (Node)Sx.Text(style: () => Sx.TextStyles(fontSize: 16), text: () => line)).ToList()
        );
    }

    /// <summary>A free-play race of a gamemode with six bots. Needs <c>"scene": true</c>.</summary>
    private static RacePhase LocalRaceFixture(
        string gamemode,
        Dictionary<string, object> options,
        string car,
        string? skin,
        int opponents
    )
    {
        var backend = IBackend.Backend;
        IBackend.Backend = new DummyBackend();
        NFMWorld.Sfx.SfxLibrary.LoadSounds();
        IBackend.Backend = backend;

        var stage = GamemodeCatalog.Info(gamemode)?.Arena ?? "nfm1/1_introductory";
        var players = FreePlayRoster.Create(car, opponentCount: opponents);
        if (skin is not null)
            players[0].Cosmetics!.Skin = skin;
        var factory = GamemodeFactory.Create(gamemode, options);

        return new RacePhase(
            stage,
            factory,
            players,
            NFMWorldLibrary.Gamemodes.RaceHost.LocalRaceHost.CreateDeferred(
                stage,
                factory,
                new ClientGamemodeParameters { Players = players }
            )
        );
    }

    /// <summary>
    /// An online race with one other player and a bot, against a game master that repeats the bot's state as the
    /// other player's. Leaving it opens the replay browser. Needs <c>"scene": true</c>.
    /// </summary>
    private static RacePhase OnlineRaceFixture(bool lagPrediction)
    {
        // Cars play sounds; these make none.
        var backend = IBackend.Backend;
        IBackend.Backend = new DummyBackend();
        NFMWorld.Sfx.SfxLibrary.LoadSounds();
        IBackend.Backend = backend;
        SettingsMenu.ApplySetting("recordOnlineRaces", true);

        var (me, other, bot) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var session = new MatchGameplayInfo
        {
            StageName = "nfm1/1_introductory",
            Gamemode = DefaultGamemodes.PvP,
            Players = new Dictionary<byte, ServerSidePlayerInfo>
            {
                [0] = new() { Id = me, PlayerName = "Me", CarName = "nfmm/2000tornados", Color = default },
                [1] = new() { Id = other, PlayerName = "Other player", CarName = "nfmm/drmonster", Color = default },
                [2] = new()
                {
                    Id = bot, PlayerName = "Bot", CarName = "nfmm/radicalone", Color = default, IsBot = true, OwnerId = me
                }
            },
            Parameters = new()
            {
                [LagPredictionRule.RuleName] = lagPrediction ? LagPredictionRule.EnabledValue : LagPredictionRule.DisabledValue
            }
        };
        var players = session.InSlotOrder().Select(player =>
                new ClientSidePlayerInfo
                {
                    PlayerName = player.PlayerName, CarName = player.CarName, Color = player.Color, IsBot = player.IsBot,
                    IsClientPlayer = player.Id == me, Id = player.Id, OwnerId = player.OwnerId
                }
            )
            .ToArray();
        var race = new RacePhase(
            session.StageName,
            GamemodeFactory.Create(session.Gamemode, session.Parameters),
            players,
            new NFMWorld.Gameplay.RaceHost.NetworkRaceHost(new EchoTransport(bot, other), session, Guid.NewGuid())
        );
        race.Exited += (_, _) => GameSparker.Phases.SetRoot(new ReplayBrowserPhase());

        return race;
    }

    private sealed class EchoTransport(Guid source, Guid target) : IMultiplayerClientTransport
    {
        private readonly List<IPacketServerToClient> _packets = [];

        public ClientState State => ClientState.Connected;

        public IPacketServerToClient[] GetNewPackets()
        {
            var packets = _packets.ToArray();
            _packets.Clear();

            return packets;
        }

        public void SendPacketToServer<T>(T packet, bool reliable = true) where T : IPacketClientToServer<T>
        {
            switch (packet)
            {
                case C2S_RaceLoaded:
                    _packets.Add(new S2C_RaceCanStart());

                    break;
                case C2S_PlayerState state when state.PlayerId == source:
                    var shifted = state.State;
                    shifted.CarFrame.CarPosition.X += 400;
                    _packets.Add(
                        new S2C_PlayerState
                        {
                            PlayerId = target, State = shifted, StreamGeneration = 1,
                            SenderStreamGeneration = state.SenderStreamGeneration,
                            SenderCaptureMonotonicMs = state.SenderCaptureMonotonicMs,
                            SenderResetSequence = state.SenderResetSequence
                        }
                    );

                    break;
            }
        }

        public void Stop()
        {
        }
    }

    private static Node ReplayViewerFixture()
    {
        var state = new ReplayViewState
        {
            TotalFrames = { Value = 4321 },
            Frame = { Value = 1200 },
            TimeText = { Value = "0:19.047" }
        };
        state.Playing.Value = true;
        state.Outdated.Value = true;

        return ReplayView.Build(
            state,
            new ReplayView.Actions(
                TogglePlay: () => state.Playing.Value = !state.Playing.Value,
                Restart: () => state.Frame.Value = 0,
                Step: delta => state.Frame.Value = Math.Clamp(state.Frame.Value + delta, 0, state.TotalFrames.Value - 1),
                Seek: frame => state.Frame.Value = (int)frame,
                SetSpeed: speed => state.Speed.Value = speed,
                CycleCamera: () => { },
                Back: () => { }
            )
        );
    }

    /// <summary>
    /// The race HUD over fixture data, so every built-in skin can be captured headlessly. The
    /// `skin` config key selects the skin; the defaults exercise the full gadget set: a moving
    /// needle, laps, an arrow target, opponents and a track outline.
    /// </summary>
    private static Node RaceHudFixture(JsonElement config)
    {
        var race = UiState.Race;
        var skin = config.TryGetProperty("skin", out var s) ? s.GetString() : "classic";
        race.Skin.Value = HudSkinId.Normalize(skin);
        HudSkinRegistry.Refresh();

        if (config.TryGetProperty("worldMeters", out var meters))
            SettingsMenu.ApplySetting("worldMeters", Enum.Parse<WorldMeterStyle>(meters.GetString()!));

        race.IsPreview = !config.TryGetProperty("preview", out var preview) || preview.GetBoolean();
        race.TimeTrial = config.TryGetProperty("timeTrial", out var tt) && tt.GetBoolean();
        race.Speed.Value = 3401f;
        race.Power.Value = 0.78f * 0.98f;
        race.Damage.Value = 0.42f;
        race.Lap.Value = 2;
        race.TotalLaps.Value = 5;
        race.LapTimeMs.Value = 63_457;
        race.Position.Value = 2;
        race.TotalRacers.Value = 6;
        race.Wasted = 1;
        race.Opponents = 5;
        race.ArrowAngle = -45f;
        race.ArrowTarget = "Tornado";
        race.ArrowAtCars = config.TryGetProperty("arrace", out var arrace) && arrace.GetBoolean();
        race.ArrowDistanceMeters = 2340;
        race.SpeedFraction = 0.72f;
        race.TopSpeed = 5000;
        race.MusicTrack = "The Game";
        race.LapSplits.Clear();
        race.LapSplits.AddRange([61_234, 58_913, 63_457]);
        var solo = config.TryGetProperty("solo", out var so) && so.GetBoolean();
        race.Racers.Clear();

        if (solo)
        {
            race.Opponents = 0;
            race.Wasted = 0;
        }
        else
            race.Racers.AddRange(
                [
                    new HudRacer(1, "DragShot", 0.31f, false, false, 1),
                    new HudRacer(2, "You", 0.42f, true, false, 0),
                    new HudRacer(3, "Tornado", 0.66f, false, false, 2),
                    new HudRacer(4, "Mega", 0.91f, false, true, 3),
                    new HudRacer(5, "Drumstick", 0.12f, false, false, 4),
                    new HudRacer(6, "LaFerrari", 0.55f, false, true, 5)
                ]
            );

        if (config.TryGetProperty("teams", out _))
            for (var i = 0; i < race.Racers.Count; i++)
                race.Racers[i] = race.Racers[i] with
                {
                    Team = GamemodeTeams.Hud(i % 4 + 1)
                };

        race.ClientHeading = 0.35f;
        race.Markers.Clear();

        for (var i = 0; i < race.Racers.Count; i++)
        {
            var racer = race.Racers[i];
            var angle = i * MathF.Tau / race.Racers.Count;
            var first = racer.IsClient
                ? new Color3(235, 235, 235)
                : new Color3((short)(60 + i * 30), (short)(170 - i * 15), (short)(210 - i * 20));
            race.Markers.Add(
                new HudRacerMarker(
                    racer.Name,
                    MathF.Sin(angle) * 2500,
                    0,
                    MathF.Cos(angle) * 2500,
                    racer.Position,
                    racer.IsClient,
                    racer.Wasted,
                    racer.IsClient ? race.ClientHeading : angle,
                    first,
                    new Color3(20, 20, 20),
                    racer.Team
                )
            );
        }

        race.ClientPosition = (0, 0, 0);
        race.TrackCenter = (0, 0);
        race.TargetCheckpoint = (4000, 0);
        race.Checkpoints.Clear();

        for (var i = 0; i < 8; i++)
        {
            var angle = i * MathF.Tau / 8;
            race.Checkpoints.Add((MathF.Sin(angle) * 6000, MathF.Cos(angle) * 6000));
        }

        race.MapPolygons =
        [
            new MinimapPolygon([new Vector2(-5000, -1500), new Vector2(5000, -1500), new Vector2(5000, 1500)], 110, 110, 110),
            new MinimapPolygon([new Vector2(-5000, -1500), new Vector2(5000, 1500), new Vector2(-5000, 1500)], 110, 110, 110),
            new MinimapPolygon([new Vector2(-1500, -5000), new Vector2(1500, -5000), new Vector2(1500, 5000)], 145, 145, 145),
            new MinimapPolygon([new Vector2(-1500, -5000), new Vector2(1500, 5000), new Vector2(-1500, 5000)], 145, 145, 145)
        ];
        var node = RaceHudView.Build(
            new RaceHudView.Actions(
                Resume: () => { },
                Restart: () => { },
                Quit: () => { },
                Chat: config.TryGetProperty("chat", out _) ? SeedRaceChat() : null,
                SendChat: _ => { },
                CloseChat: () => { },
                Finish: null,
                ContinueFinish: null
            )
        );
        // BuildHud resets the skin from the saved setting; the fixture picks one after mount.
        race.Skin.Value = HudSkinId.Normalize(skin);
        race.Paused.Value = config.TryGetProperty("paused", out _);

        return node;
    }
}
