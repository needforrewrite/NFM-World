using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Maxine.Extensions;
using NFMWorld.Accounts;
using NFMWorld.Platform.SDL3;
using NFMWorld.Sentry;
using NFMWorld.Util;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.LegacyAssets;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.UI;

public partial class StageEditorPhase
{
    private void CreateEmptyStage(string stageName, string? startPartName = null)
    {
        // Create a new tab with empty stage
        var tab = new StageEditorTab();
        tab.TabName = Path.GetFileName(stageName);
        tab.StageFileName = ConvertStageNameToFilename(stageName);
        tab.Stage = new EditorStage();

        // Set default values for properties in the tab
        tab.SkyColor = new Color3(135, 206, 235);
        tab.FogColor = new Color3(135, 206, 235);
        tab.GroundColor = new Color3(100, 200, 100);
        tab.PolysColor = new Color3(90, 190, 90);
        tab.PolysEnabled = false;
        tab.CloudsEnabled = false;
        tab.CloudsColor = new Color3(210, 210, 210);
        tab.CloudsParam4 = 1;
        tab.CloudsHeight = -1000;
        tab.CloudCoverage = 1.0f;
        tab.MountainsEnabled = false;
        tab.MountainsSeed = 0;
        tab.SnapA = 0;
        tab.SnapB = 0;
        tab.SnapC = 0;
        tab.FadeFrom = 10000;

        // Also update World for immediate effect
        World.Sky = tab.SkyColor;
        World.Fog = tab.FogColor;
        World.GroundColor = tab.GroundColor;
        World.FadeFrom = tab.FadeFrom;
        World.HasPolys = false;
        World.DrawPolys = false;
        World.HasClouds = false;
        World.DrawClouds = false;
        World.DrawMountains = false;
        World.Snap = new Color3(0, 0, 0);

        _tabs.Add(tab);
        _activeTabIndex = _tabs.Count - 1;

        // Place start piece at origin if specified

        if (!string.IsNullOrEmpty(startPartName))
        {
            var partData = BackendGameSparker.GetStagePart(startPartName);

            if (partData.Rad != null)
            {
                var startPos = new f64Vector3((fix64)0, (fix64)250, (fix64)0);
                var startMesh = StageObject.CreateDefaultObject(partData.Rad, startPos, f64Euler.Identity);
                int partId = tab.GetNextPieceId();
                var instance = new StagePieceInstance(startMesh, partId);
                instance.Position = startPos;
                instance.Rotation = f64Euler.Identity;
                tab.ScenePieces.Add(instance);
                tab.Stage.Pieces.Add(startMesh);
                Logging.Info($"Placed start piece '{startPartName}' at origin.");
            }
            else
            {
                Logging.Warning($"Start piece '{startPartName}' could not be loaded (GetStagePart returned null Rad).");
            }
        }

        RebuildClientRenderer();
        SaveStage(); // Automatically save the new stage

        Logging.Info($"Created new stage: {stageName} (filename: {tab.StageFileName})");
    }

    private string ConvertStageNameToFilename(string stageName)
    {
        // Convert to lowercase and replace spaces with underscores
        return stageName.Replace('\\', '/').ToLower().Replace(' ', '_');
    }

    /// <summary>
    /// The live document as stage lines, with no file or dirty-state side effects. Saving and
    /// publishing both serialize this same snapshot, so a publication cannot differ from a save.
    /// </summary>
    private string? BuildStageText()
    {
        if (ActiveTab == null || ActiveTab.Stage == null || string.IsNullOrWhiteSpace(ActiveTab.StageFileName))
        {
            Logging.Info("Cannot save: no stage loaded");

            return null;
        }

        using var writer = new StringWriter();
        var stageLoader = ActiveTab.Stage.StageLoader;
        var placementWriter = new StagePlacementWriter(writer, stageLoader.SwapYAndRotation, stageLoader.ReverseCheckpointY);

        // Write stage parameters from active tab's stored values
        writer.WriteLine($"name({ActiveTab.TabName.Replace(',', '|')})");
        writer.WriteLine($"nlaps({ActiveTab.Stage.Nlaps})");
        WriteDescription(writer);
        StageCode.WriteStarts(writer, ActiveTab.Starts);
        if (ActiveTab.Pulse is { } pulse)
            writer.WriteLine($"pulsegrnd({Fmt(pulse.A)},{Fmt(pulse.B)},{Fmt(pulse.C)})");

        if (ActiveTab.FlameColors is { } flames)
        {
            writer.WriteLine($"flameColor1({flames.Outer.R},{flames.Outer.G},{flames.Outer.B})");
            writer.WriteLine($"flameColor2({flames.Inner.R},{flames.Inner.G},{flames.Inner.B})");
            writer.WriteLine($"flameColor3({flames.Ember.R},{flames.Ember.G},{flames.Ember.B})");
            writer.WriteLine(
                $"flameSnapDiv({Fmt(flames.SnapDivX)},{Fmt(flames.SnapDivY)},{Fmt(flames.SnapDivZ)})"
            );
        }

        writer.WriteLine($"sky({(int)ActiveTab.SkyColor.R},{(int)ActiveTab.SkyColor.G},{(int)ActiveTab.SkyColor.B})");
        writer.WriteLine($"fog({(int)ActiveTab.FogColor.R},{(int)ActiveTab.FogColor.G},{(int)ActiveTab.FogColor.B})");
        writer.WriteLine(
            $"ground({(int)ActiveTab.GroundColor.R},{(int)ActiveTab.GroundColor.G},{(int)ActiveTab.GroundColor.B})"
        );

        if (ActiveTab.Texture is { Length: 4 } texture)
            writer.WriteLine($"texture({texture[0]},{texture[1]},{texture[2]},{texture[3]})");

        // Write polys parameter

        if (ActiveTab.PolysEnabled)
        {
            writer.WriteLine(
                $"polys({(int)ActiveTab.PolysColor.R},{(int)ActiveTab.PolysColor.G},{(int)ActiveTab.PolysColor.B})"
            );
        }
        else
        {
            writer.WriteLine("polys(false)");
        }

        // Write snap parameter
        writer.WriteLine($"snap({ActiveTab.SnapA},{ActiveTab.SnapB},{ActiveTab.SnapC})");

        // Write clouds parameter

        if (ActiveTab.CloudsEnabled)
        {
            writer.WriteLine(
                $"clouds({(int)ActiveTab.CloudsColor.R},{(int)ActiveTab.CloudsColor.G},{(int)ActiveTab.CloudsColor.B},{ActiveTab.CloudsParam4},{ActiveTab.CloudsHeight})"
            );
            writer.WriteLine($"cloudcoverage({Fmt(ActiveTab.CloudCoverage)})");
        }
        else
        {
            writer.WriteLine("clouds(false)");
        }

        // Write mountains parameter

        if (ActiveTab.MountainsEnabled)
        {
            writer.WriteLine($"mountains({ActiveTab.MountainsSeed})");
            if (ActiveTab.MountainCoverage is { } mountainCoverage)
                writer.WriteLine($"mountaincoverage({Fmt(mountainCoverage)})");
        }
        else
        {
            writer.WriteLine("mountains(false)");
        }

        writer.WriteLine($"fadefrom({ActiveTab.FadeFrom})");

        if (ActiveTab.FogDensity is { } fogDensity)
            writer.WriteLine($"density({fogDensity})");

        if (ActiveTab.StarsEnabled)
            writer.WriteLine("stars()");

        StageCode.WriteWeather(
            writer,
            ActiveTab.RainEnabled ? ActiveTab.RainColor : null,
            ActiveTab.SnowEnabled ? ActiveTab.SnowColor : null
        );

        foreach (var (name, prefab) in ActiveTab.Prefabs.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            writer.WriteLine($"#editor_prefab({Uri.EscapeDataString(name)},{Uri.EscapeDataString(prefab.Model)},{prefab.Paint})");

        if (ActiveTab.SpeedColors)
            writer.WriteLine("speedcolors()");

        if (ActiveTab.LightsOn)
        {
            writer.WriteLine("lightson()");
            writer.WriteLine(
                $"lightdir({Fmt(ActiveTab.LightDirection.X)},{Fmt(ActiveTab.LightDirection.Y)},{Fmt(ActiveTab.LightDirection.Z)})"
            );
        }

        stageLoader.WriteTerrain(writer);
        if (ActiveTab.Aerial)
            writer.WriteLine("aerial()");

        WriteSoundtrack(writer, "soundtrack", ActiveTab.MusicPath);
        WriteSoundtrack(writer, "soundtrackremaster", ActiveTab.RemasteredMusicPath);
        if (ActiveTab.MusicFreqMul != 1.0d)
            writer.WriteLine($"soundtrackfreqmul({Fmt(ActiveTab.MusicFreqMul)})");
        if (ActiveTab.MusicTempoMul != 1.0d)
            writer.WriteLine($"soundtracktempomul({Fmt(ActiveTab.MusicTempoMul)})");
        if (ActiveTab.MusicLoop is { } loop)
            writer.WriteLine($"soundtrackloop({Fmt(loop.Start)},{Fmt(loop.End)})");

        WriteStagePhysics(writer, ActiveTab.Physics);
        StageCode.WriteDeathZones(writer, ActiveTab.DeathZones.Select(zone => zone.ToDeathZone()));
        StageCode.WriteCampSpots(writer, ActiveTab.CampSpots.Select(camp => camp.Spot));

        // Write unknown parameters

        foreach (var param in ActiveTab.UnknownParameters)
        {
            if (!string.IsNullOrWhiteSpace(param))
                writer.WriteLine(param);
        }

        // Write known-but-unsupported directives exactly as loaded.

        foreach (var directive in ActiveTab.PreservedDirectives)
        {
            writer.WriteLine(directive);
        }

        placementWriter.SetModelOffset(stageLoader.indexOffset);
        if (stageLoader.SwapYAndRotation)
            writer.WriteLine("swapRotY()");
        if (stageLoader.ReverseCheckpointY)
            writer.WriteLine("reverseChkY()");
        writer.WriteLine();

        foreach (var (group, pieces) in PieceGroupsInSaveOrder(ActiveTab))
        {
            if (group is null)
                writer.WriteLine("#editor_ungrouped");
            else
                writer.WriteLine($"#editor_group({group.Name})");
            foreach (var piece in pieces)
                placementWriter.Write(piece.PiecePlacement);
            writer.WriteLine();
        }

        placementWriter.SetModelOffset(stageLoader.indexOffset);

        // ── Stage walls ─────────────────────────────────────────────────────────

        if (stageLoader.BorderModel is { } border)
            writer.WriteLine($"wallmodel({border.FileName})");

        if (ActiveTab.StageWalls.Count > 0)
        {
            foreach (var wall in ActiveTab.StageWalls)
            {
                string command = wall.Direction switch
                    {
                        WallDirection.Right => "maxr",
                        WallDirection.Left => "maxl",
                        WallDirection.Top => "maxt",
                        WallDirection.Bottom => "maxb",
                        _ => "maxr"
                    };
                writer.WriteLine($"{command}({wall.Count},{wall.Position},{wall.Offset})");
            }

            writer.WriteLine();
        }

        // ── Editor metadata (non-default ungrouped order) ────────────────────────
        if (ActiveTab.UngroupedOrderIndex >= 0)
            writer.WriteLine($"#editor_ungrouped_order({ActiveTab.UngroupedOrderIndex})");

        return writer.ToString();
    }

    private static IEnumerable<(HierarchyGroup? Group, IEnumerable<StagePieceInstance> Pieces)> PieceGroupsInSaveOrder(
        StageEditorTab tab
    )
    {
        var groups = tab.HierarchyGroups;
        var groupedIds = groups.SelectMany(group => group.PieceIds).ToHashSet();
        var ungrouped = tab.ScenePieces.Where(piece => !piece.PiecePlacement.IsWall && !groupedIds.Contains(piece.Id));
        int ungroupedSlot = tab.UngroupedOrderIndex < 0 ? groups.Count : Math.Min(tab.UngroupedOrderIndex, groups.Count);

        for (var slot = 0; slot <= groups.Count; slot++)
        {
            if (slot == ungroupedSlot && ungrouped.Any())

                yield return (null, ungrouped);

            if (slot < groups.Count)
            {
                var group = groups.ByIndex(slot);

                yield return (group, group.PieceIds.Select(id => tab.ScenePieces.GetValueOrDefault(id))
                    .OfType<StagePieceInstance>().Where(piece => !piece.PiecePlacement.IsWall));
            }
        }
    }

    private static string? GetLocalStageFile(StageEditorTab? tab)
    {
        if (tab?.StageFileName is not { Length: > 0 } name)
            return null;

        var relative = name.Replace('\\', '/');

        if (Path.IsPathRooted(relative)
            || relative.Contains(':')
            || relative.Split('/').Any(part => part.TrimEnd(' ') is "" or "." or ".."
                                               || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            ))
            return null;

        return $"data/stages/user/{relative}.txt";
    }

    private void RenameLocalStage()
    {
        if (_renameStageTab is not { Stage: { } stage } tab || tab != ActiveTab || GetLocalStageFile(tab) is not { } source)
            return;

        var name = _renameStagePath.Trim().Replace('\\', '/');
        if (name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
            name = name[..^4];

        if (!EditorAssetPath.IsValid(name))
        {
            GameSparker.MessageWindow.ShowMessage("Invalid stage path", "Enter a relative path such as rar1/dragrace.");

            return;
        }

        var destination = $"data/stages/user/{name}.txt";

        if (destination != source)
        {
            try
            {
                if (VFS.FileExists(destination)
                    || _tabs.Any(other => other != tab
                                          && string.Equals(other.StageFileName, name, StringComparison.OrdinalIgnoreCase)
                    ))
                {
                    GameSparker.MessageWindow.ShowMessage("Stage already exists", "Choose another folder or filename.");

                    return;
                }

                VFS.MoveWriteFile(source, destination);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                GameSparker.MessageWindow.ShowMessage("Could not rename stage", ex.Message);

                return;
            }

            tab.StageFileName = name;
            stage.StageLoader.Path = $"user/{name}";
            RefreshAvailableStages();
        }

        _renameStageTab = null;
        Touch();
    }

    private void DeleteLocalStage(StageEditorTab tab, string path)
    {
        var index = _tabs.IndexOf(tab);

        if (!_isOpen || index < 0 || GetLocalStageFile(tab) != path)
            return;

        try
        {
            if (!VFS.DeleteWriteFile(path))
            {
                GameSparker.MessageWindow.ShowMessage(
                    "Could not delete stage",
                    "The stage file was not found in your local user files."
                );

                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            GameSparker.MessageWindow.ShowMessage("Could not delete stage", ex.Message);

            return;
        }

        PerformCloseTab(index);
        RefreshAvailableStages();
        Touch();
    }

    private void SaveStage()
    {
        if (ActiveTab is not { } tab)
            return;

        if (tab.CodeDraft is not null)
        {
            OpenStageCode();
            SaveStageCode(preview: false);

            return;
        }

        SaveVisualStage(tab);
    }

    private bool SaveVisualStage(StageEditorTab tab)
    {
        try
        {
            if (BuildStageText() is not { } serialized)
                return false;

            var text = GetStageSource(tab, serialized);
            WriteStageSource(tab, text);
            tab.SourceText = text;
            tab.SourceBaseline = serialized;
            tab.HasUnsavedChanges = false;
            Touch();

            return true;
        }
        catch (Exception ex)
        {
            SentrySdk.CaptureException(ex);
            Logging.Error($"Error saving stage: {ex.Message}");
            GameSparker.MessageWindow.ShowMessage("Could not save stage", ex.Message);

            return false;
        }
    }

    private static string GetStageSource(StageEditorTab tab, string serialized)
        => tab.SourceBaseline is { } baseline && tab.SourceText is { } source
            ? StageSourceMerge.Apply(source, baseline, serialized)
            : serialized;

    private static void WriteStageSource(StageEditorTab tab, string text)
    {
        var path = GetLocalStageFile(tab) ?? throw new IOException("The stage has no valid local file path.");
        VFS.WriteAllBytesAtomic(path, Encoding.UTF8.GetBytes(text));
        Logging.Info($"Stage saved to: {path}");
    }

    /// <summary>
    /// Renders the stage top-down into an off-screen target, keys the background out on the CPU and
    /// writes a PNG next to the stage file. Takes the caller's command buffer because binding a
    /// render target is a command-buffer operation - it is invoked from the frame's own render pass
    /// (see <c>_exportRequested</c> in StageEditorPhase), never from a callback where no
    /// buffer is live.
    /// </summary>
    private void ExportTopDownImage(NFMWorld.Graphics.ICommandBuffer cb)
    {
        if (ActiveTab?.Stage == null || ActiveTab.StageRenderer == null || ActiveTab.Scene == null)
        {
            _exportResultMessage = "No stage loaded.";

            return;
        }

        // Checked before the target is created and the scene drawn: the read below is the export's
        // only output, and it throws on a backend with no readback.

        if (!_graphicsDevice.SupportsTextureReadback)
        {
            _exportResultMessage = "Top-down export needs texture readback, which this backend does not support.";

            return;
        }

        // Calculate bounding box from all pieces
        float minX = float.MaxValue, maxX = float.MinValue;
        float minZ = float.MaxValue, maxZ = float.MinValue;

        foreach (var piece in ActiveTab.ScenePieces)
        {
            float x = (float)piece.Position.X;
            float z = (float)piece.Position.Z;
            float r = piece.Rad.MaxRadius > 0 ? (float)piece.Rad.MaxRadius : 500f;
            minX = Math.Min(minX, x - r);
            maxX = Math.Max(maxX, x + r);
            minZ = Math.Min(minZ, z - r);
            maxZ = Math.Max(maxZ, z + r);
        }

        if (minX > maxX)
        {
            minX = -1000;
            maxX = 1000;
            minZ = -1000;
            maxZ = 1000;
        }

        minX -= _exportPadding;
        maxX += _exportPadding;
        minZ -= _exportPadding;
        maxZ += _exportPadding;

        float stageWidth = maxX - minX;
        float stageDepth = maxZ - minZ;
        float centerX = (minX + maxX) * 0.5f;
        float centerZ = (minZ + maxZ) * 0.5f;

        // Create export render target
        var rt = _graphicsDevice.CreateRenderTarget(
            new NFMWorld.Graphics.RenderTargetDesc(_exportWidth, _exportHeight, NFMWorld.Graphics.TextureFormat.Rgba8)
        );

        try
        {
            cb.SetRenderTarget(rt);
            cb.SetViewport(new NFMWorld.Graphics.Viewport(0, 0, _exportWidth, _exportHeight));
            cb.SetScissorRect(new NFMWorld.Graphics.ScissorRect(0, 0, _exportWidth, _exportHeight));
            // Colour + depth: a freshly created target's depth is undefined, and the transparent
            // clear matches what the pre-migration export did before Scene.Render's own clear.
            cb.Clear(
                NFMWorld.Graphics.ClearOptions.Color | NFMWorld.Graphics.ClearOptions.Depth,
                new NFMWorld.Graphics.ColorRgba(0f, 0f, 0f, 0f)
            );

            // Build a dedicated ortho camera sized to cover the whole stage
            var exportCam = new OrthoCamera
            {
                Width = _exportWidth,
                Height = _exportHeight
            };
            // OrthoScale = world units per pixel — choose the larger axis so nothing is clipped
            exportCam.OrthoScale = Math.Max(stageWidth / _exportWidth, stageDepth / _exportHeight);
            exportCam.PositionWithoutInterpolation = new Vector3(centerX, -50000f, centerZ);
            exportCam.LookAtWithoutInterpolation = new Vector3(centerX, 0f, centerZ);
            exportCam.UpWithoutInterpolation = Vector3.UnitZ;
            exportCam.OnBeforeRender(1f);

            // Swap the scene's active camera
            var prevCamera = activeCamera;
            activeCamera = exportCam;
            ActiveTab.Scene.ActiveCamera = exportCam;

            // Suppress environment and fog for a clean top-down render
            var prevFadeFrom = World.FadeFrom;
            var prevGround = ActiveTab.StageRenderer.ground;
            var prevSky = ActiveTab.StageRenderer.sky;
            var prevPolys = ActiveTab.StageRenderer.polys;
            var prevClouds = ActiveTab.StageRenderer.clouds;
            var prevMountains = ActiveTab.StageRenderer.mountains;

            World.FadeFrom = 9999999;
            ActiveTab.StageRenderer.ground = null!;
            ActiveTab.StageRenderer.sky = null!;
            ActiveTab.StageRenderer.polys = null;
            ActiveTab.StageRenderer.clouds = null;
            ActiveTab.StageRenderer.mountains = null;
            // Use pure magenta as a chroma-key background — it can't appear in stage geometry
            var prevSkyWorld = World.Sky;
            World.Sky = new Color3(255, 0, 255);

            try
            {
                // Matches the pre-migration call: clearRenderBuffer stays at its default (true), so
                // Scene.Render's own clear paints over the transparent one above and the sky (set to
                // magenta just before) becomes the matte the flood-fill below keys out.
                ActiveTab.Scene.Render(cb, 1f, false);
            }
            finally
            {
                ActiveTab.StageRenderer.ground = prevGround;
                ActiveTab.StageRenderer.sky = prevSky;
                ActiveTab.StageRenderer.polys = prevPolys;
                ActiveTab.StageRenderer.clouds = prevClouds;
                ActiveTab.StageRenderer.mountains = prevMountains;
                World.FadeFrom = prevFadeFrom;
                World.Sky = prevSkyWorld;
                activeCamera = prevCamera;
                ActiveTab.Scene.ActiveCamera = prevCamera;
            }
        }
        finally
        {
            cb.SetRenderTarget(null);
            cb.SetViewport(new NFMWorld.Graphics.Viewport(0, 0, GameSparker.Game.Window.Width, GameSparker.Game.Window.Height));
            GameSparker.Game.SetFullScreenScissor(cb);
        }

        // Remove background by sampling the dominant border color and flood-filling
        // connected pixels. This is robust even if Scene.Render clears to its own color.
        var pixels = new Color[_exportWidth * _exportHeight];
        // Memory layout: FNA's/our Color packs R,G,B,A bytes on little-endian, so the tightly packed
        // Rgba8 bytes read back here can be reinterpreted in place as the Color[] the flood-fill
        // below operates on. The target is already unbound (see the finally above).
        _graphicsDevice.ReadTexture(rt.ColorTexture, 0, 0, _exportWidth, _exportHeight, MemoryMarshal.AsBytes(pixels.AsSpan()));

        int QuantizeColor(Color c)
        {
            int r = c.R >> 3;
            int g = c.G >> 3;
            int b = c.B >> 3;

            return (r << 10) | (g << 5) | b;
        }

        bool IsNearMatte(Color c, Color matte, int tolerance)
        {
            return Math.Abs(c.R - matte.R) <= tolerance
                   && Math.Abs(c.G - matte.G) <= tolerance
                   && Math.Abs(c.B - matte.B) <= tolerance;
        }

        var borderCounts = new Dictionary<int, int>();
        var borderSamples = new Dictionary<int, (int SumR, int SumG, int SumB, int Count)>();

        void AddBorderSample(Color c)
        {
            int key = QuantizeColor(c);
            if (!borderCounts.TryGetValue(key, out var currentCount))
                currentCount = 0;
            borderCounts[key] = currentCount + 1;

            if (!borderSamples.TryGetValue(key, out var sample))
                sample = (0, 0, 0, 0);
            borderSamples[key] = (sample.SumR + c.R, sample.SumG + c.G, sample.SumB + c.B, sample.Count + 1);
        }

        int width = _exportWidth;
        int height = _exportHeight;

        for (int x = 0; x < width; x++)
        {
            AddBorderSample(pixels[x]);
            AddBorderSample(pixels[(height - 1) * width + x]);
        }

        for (int y = 0; y < height; y++)
        {
            AddBorderSample(pixels[y * width]);
            AddBorderSample(pixels[y * width + (width - 1)]);
        }

        int matteKey = 0;
        int matteCount = -1;

        foreach (var kvp in borderCounts)
        {
            if (kvp.Value > matteCount)
            {
                matteKey = kvp.Key;
                matteCount = kvp.Value;
            }
        }

        var matteSample = borderSamples[matteKey];
        var matteColor = new Color(
            (byte)(matteSample.SumR / Math.Max(1, matteSample.Count)),
            (byte)(matteSample.SumG / Math.Max(1, matteSample.Count)),
            (byte)(matteSample.SumB / Math.Max(1, matteSample.Count)),
            255
        );

        const int matteTolerance = 40;
        var visited = new bool[pixels.Length];
        var queue = new Queue<int>();

        void EnqueueIfBackground(int index)
        {
            if (visited[index])
                return;

            var c = pixels[index];

            if (!IsNearMatte(c, matteColor, matteTolerance))
                return;

            visited[index] = true;
            queue.Enqueue(index);
        }

        for (int x = 0; x < width; x++)
        {
            EnqueueIfBackground(x);
            EnqueueIfBackground((height - 1) * width + x);
        }

        for (int y = 0; y < height; y++)
        {
            EnqueueIfBackground(y * width);
            EnqueueIfBackground(y * width + (width - 1));
        }

        int transparentCount = 0;

        while (queue.Count > 0)
        {
            int idx = queue.Dequeue();
            pixels[idx] = Color.Transparent;
            transparentCount++;

            int px = idx % width;
            int py = idx / width;

            if (px > 0)
                EnqueueIfBackground(idx - 1);
            if (px < width - 1)
                EnqueueIfBackground(idx + 1);
            if (py > 0)
                EnqueueIfBackground(idx - width);
            if (py < height - 1)
                EnqueueIfBackground(idx + width);
        }

        // Second pass: remove enclosed matte-colored islands that are not connected
        // to the border flood fill (e.g. pockets fully surrounded by track meshes).
        int enclosedTransparentCount = 0;

        for (int i = 0; i < pixels.Length; i++)
        {
            if (pixels[i].A > 0 && IsNearMatte(pixels[i], matteColor, matteTolerance))
            {
                pixels[i] = Color.Transparent;
                enclosedTransparentCount++;
            }
        }

        Logging.Info(
            $"Top-down export matte key: R={matteColor.R},G={matteColor.G},B={matteColor.B}, edgeRemoved={transparentCount}, enclosedRemoved={enclosedTransparentCount}"
        );


        // Save PNG next to the stage file, through the VFS so the browser's MEMFS gets it too.
        var filePath = $"data/stages/user/{ActiveTab.StageFileName}_topdown.png";

        try
        {
            using var fs = VFS.OpenWrite(filePath);
            PngCodec.Encode(fs, MemoryMarshal.AsBytes(pixels.AsSpan()), _exportWidth, _exportHeight);
            _exportResultMessage = $"Saved: {filePath}";
            Logging.Info($"Exported top-down image: {filePath}");
        }
        catch (Exception ex)
        {
            SentrySdk.CaptureException(ex);
            _exportResultMessage = $"Error: {ex.Message}";
            Logging.Error($"Export failed: {ex.Message}");
        }
        finally
        {
            rt.Dispose();
        }
    }

    /// <summary>
    /// Downloads the public stage parts a stage places, so its loader can resolve them. A part is
    /// looked up while the stage is parsed, and that is synchronous.
    /// </summary>
    private async Task PrepareStageArchivePartsAsync(IEnumerable<string> references, CancellationToken token, bool strict)
    {
        foreach (var reference in references)
        {
            var result = await NFMWorldLibrary.Content.ContentCache.PrepareAsync(
                NFMWorld.Gameplay.GarageController.ContentClient,
                reference,
                AssetKind.StagePiece,
                token
            );

            if (!result.Ok)
            {
                if (strict)
                    throw new IOException($"Could not load stage part '{reference}': {result.Error}");
                Logging.Warning($"Could not prepare stage part '{reference}': {result.Error}");

                continue;
            }

            // Keep the part in the library so it can be placed again while the stage is open.

            if (RadpackReader.TryReadModel(
                reference,
                RadpackType.TrackPiece,
                out _
            ) is { } part)
            {
                part.FileName = reference;
                _availableParts.TryAdd(part);
            }
        }
    }

    private void RefreshAvailableStages()
    {
        const string directory = "data/stages/user/";
        _availableStages.Value = VFS.EnumerateFiles(directory, "*.txt", SearchOption.AllDirectories)
            .Select(file => file[directory.Length..].Replace('\\', '/'))
            .Where(file => Path.GetFileNameWithoutExtension(file).Length > 0)
            .Select(file => Path.ChangeExtension(file, null))
            .Distinct()
            .ToArray();
    }

    private int FindOpenStageTab(string file) => _tabs.FindIndex(tab => tab.StageFileName == file);

    private readonly HashSet<string> _openingStages = new(StringComparer.OrdinalIgnoreCase);

    private bool IsNewStageSession(int session) => !_editorDisposed && _showNewStageDialog && _newStageSession == session;

    private void OpenStageFilePicker()
    {
        if (OperatingSystem.IsBrowser() || _importingStageFile)
            return;

        var session = _newStageSession;

        try
        {
            SdlFileDialog.OpenFile(
                GameSparker.Game.Window.Handle,
                [("Stage text files", "txt")],
                null,
                files =>
                {
                    if (files.Count > 0 && IsNewStageSession(session))
                        _ = ImportStageFileAsync(files[0]);
                }
            );
        }
        catch (InvalidOperationException ex)
        {
            _stageFileImportError = ex.Message;
            Touch();
        }
    }

    private async Task ImportStageFileAsync(string sourcePath)
    {
        var session = ++_newStageSession;
        bool IsCurrent() => IsNewStageSession(session);

        _importingStageFile = true;
        _stageFileImportError = "";
        Touch();
        using var loading = LoadingWork.Begin("Importing stage file...");

        try
        {
            if (!string.Equals(Path.GetExtension(sourcePath), ".txt", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Choose a .txt stage file.");

            var name = _newStageName.Trim();
            if (name.Length == 0)
                name = Path.GetFileNameWithoutExtension(sourcePath).Trim();

            if (!EditorAssetPath.IsValid(name.Replace('\\', '/')))
                throw new IOException("Enter a valid local stage name.");

            var source = await File.ReadAllTextAsync(sourcePath, _editorLoading.Token);
            await LoadingWork.NextFrame;

            if (!IsCurrent())
                return;

            if (string.IsNullOrWhiteSpace(source))
                throw new IOException("The stage file is empty.");

            await LoadStageAsync(ConvertStageNameToFilename(name), importIsCurrent: IsCurrent, importedSource: source);

            if (IsCurrent())
            {
                RefreshAvailableStages();
                CloseNewStageDialog();
            }
        }
        catch (Exception ex)
        {
            await LoadingWork.NextFrame;
            if (IsCurrent() && ex is not OperationCanceledException)
                _stageFileImportError = ex.Message;
        }
        finally
        {
            await LoadingWork.NextFrame;

            if (_newStageSession == session && !_editorDisposed)
            {
                _importingStageFile = false;
                Touch();
            }
        }
    }

    private async Task ImportOwnedStageAsync(OwnedAsset asset, byte[] bytes, string name, Func<bool> isCurrent)
    {
        var fileName = ConvertStageNameToFilename(name);
        var loader = await Task.Run(() => ((RadpackStage)RadpackReader.Read(
            bytes,
            asset.Name,
            RadpackType.Track,
            RadpackLimits.MaxCompressedBytes,
            RadpackLimits.MaxDecompressedBytes
        )).Stage
        );
        await LoadingWork.NextFrame;

        if (!isCurrent())
            return;
        await LoadStageAsync(fileName, loader, isCurrent);
        await LoadingWork.NextFrame;
        RefreshAvailableStages();
    }

    private sealed record StageSourceEdit(StageEditorTab Document, string Text);

    private sealed record StageTabReplacement(StageEditorTab Document, string? VisualSource, string? Draft);

    private async Task LoadStageAsync(
        string stageFileName,
        StageLoader? importedStage = null,
        Func<bool>? importIsCurrent = null,
        StageSourceEdit? sourceEdit = null,
        StageTabReplacement? replacement = null,
        string? importedSource = null,
        bool unsavedDraft = false
    )
    {
        var path = $"data/stages/user/{stageFileName}.txt";
        var opensCopy = importedStage is not null || importedSource is not null;

        if (opensCopy
            && (VFS.FileExists(path)
                || _openingStages.Contains(stageFileName)
                || _tabs.Any(
                    tab => string.Equals(
                        tab.StageFileName,
                        stageFileName,
                        StringComparison.OrdinalIgnoreCase
                    )
                )))
            throw new IOException(
                $"A local stage named '{stageFileName}' already exists."
                + (unsavedDraft ? "" : " Enter another stage name to import a copy.")
            );

        var existingIndex = FindOpenStageTab(stageFileName);

        if (sourceEdit is null && existingIndex >= 0)
        {
            SelectTab(existingIndex);

            return;
        }

        if (!_openingStages.Add(stageFileName))
        {
            if (sourceEdit is not null)
                throw new InvalidOperationException("This stage is already loading.");

            return;
        }

        using var loading = LoadingWork.Begin("Loading stage in editor...");
        StageEditorTab? pendingTab = null;
        StageEditorTab? previousEnvironment = null;

        try
        {
            // Create a new tab
            var tab = new StageEditorTab();
            pendingTab = tab;
            tab.StageFileName = stageFileName;

            // Load the stage using the Stage class (it expects filename without extension)
            var token = _editorLoading.Token;
            var source = sourceEdit?.Text ?? importedSource;

            if (importedStage is null)
            {
                if (source is null && VFS.FileExists(path))
                    source = VFS.ReadAllText(path);

                if (source is not null)
                {
                    var lines = source.Split('\n');
                    LoadPreservedDirectives(tab, lines);
                    var archiveParts = StageLoader.ReferencedArchiveModels(lines)
                        .Union(tab.Prefabs.Values.Select(p => p.Model).Where(model => RadpackReader.IsArchiveId(model)));
                    await PrepareStageArchivePartsAsync(archiveParts, token, strict: opensCopy || sourceEdit is not null);
                }
            }
            else
            {
                var stockParts = BackendGameSparker.stage_parts.Concat(BackendGameSparker.vendor_stage_parts)
                    .OfType<Rad3d>().Select(part => part.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var directives = await Task.Run(() => EmbedImportedParts(importedStage, stockParts), token);
                await LoadingWork.NextFrame;
                tab.PreservedDirectives.AddRange(directives);
            }

            tab.Stage = await Task.Run(
                () =>
                {
                    var id = $"user/{stageFileName}";
                    var loader = importedStage ?? (source is null ? null : StageLoader.FromLines(id, source.Split('\n')));

                    return new BackendStage(id, loader, throwOnError: true);
                },
                token
            );
            await LoadingWork.NextFrame;
            token.ThrowIfCancellationRequested();
            tab.TabName = tab.Stage.Name;

            // Remove all wall pieces from the stage BEFORE creating the ClientStageRenderer
            // so it never includes them as children
            int removedCount = 0;

            for (int i = tab.Stage.Pieces.Count - 1; i >= 0; i--)
            {
                var piece = tab.Stage.Pieces[i];

                if (piece is StageObject { OriginalPlacement.IsWall: true })
                {
                    tab.Stage.Pieces.RemoveAt(i);
                    removedCount++;
                }
            }

            Logging.Info($"Removed {removedCount} wall pieces from stage");

            tab.StageRenderer = await ClientStageRenderer.CreateAsync(tab.Stage, token, resolveSurfaceOverlaps: false);
            await LoadingWork.NextFrame;
            token.ThrowIfCancellationRequested();

            while (!ReferenceEquals(GameSparker.CurrentPhase, this)
                   || (sourceEdit is null && _stageCode.Value is not null))
            {
                await LoadingWork.NextFrame;
                token.ThrowIfCancellationRequested();
            }

            if (importIsCurrent?.Invoke() == false)
            {
                tab.StageRenderer.Dispose();

                return;
            }

            if (sourceEdit is { } edit && !ReferenceEquals(ActiveTab, edit.Document))
                throw new InvalidOperationException("The stage changed while the code was loading.");

            if (replacement is { } target
                && (!ReferenceEquals(ActiveTab, target.Document)
                    || target.Document.CodeDraft != target.Draft
                    || (target.VisualSource is null ? target.Document.IsDirty : BuildStageText() != target.VisualSource)))
            {
                DisposeStageTab(tab);
                GameSparker.MessageWindow.ShowMessage(
                    "Could not replace tab",
                    "The current stage changed while the new stage was loading."
                );

                return;
            }

            previousEnvironment = ActiveTab;
            tab.StageRenderer.Activate();

            var stageLoader = tab.Stage.StageLoader;

            tab.UngroupedOrderIndex = stageLoader.UngroupedOrderIndex;
            tab.UnknownParameters.AddRange(
                stageLoader.unknownParameters
                    .Where(line => !line.TrimStart().StartsWith("#editor_prefab(", StringComparison.Ordinal))
            );

            foreach (var wallDef in stageLoader.wallDefs)
            {
                tab.StageWalls.Add(
                    new EditorStageWall(wallDef.Direction, wallDef.Count, wallDef.Position, wallDef.Offset, tab.GetNextPieceId())
                );
            }

            // Populate editor pieces from loaded stage

            foreach (var piece in tab.Stage.Pieces)
            {
                if (piece is not StageObject collisionObject)
                    continue;

                // Skip wall pieces - they're handled as EditorStageWalls

                if (collisionObject.OriginalPlacement.IsWall)
                    continue;

                var instance = new StagePieceInstance(collisionObject, tab.GetNextPieceId());

                tab.ScenePieces.Add(instance);
            }

            // ── Resolve group membership ────────────────────────────────────────────
            var legacyGroups = stageLoader.groups.Any(group => group.CoordinateKeys.Count > 0);
            var pieceCursor = 0;

            foreach (var group in stageLoader.groups)
            {
                var hierarchyGroup = new HierarchyGroup { Id = tab.GetNextGroupId(), Name = group.Name };
                tab.HierarchyGroups.Add(hierarchyGroup);

                if (!legacyGroups)
                {
                    // #editor_group(Name) carries no keys: ScenePieces is in the same file order as
                    // group.Pieces, so walk one cursor. Matching by value would collapse duplicates
                    // (every identical piece resolving to the first one).

                    foreach (var placement in group.Pieces)
                    {
                        while (pieceCursor < tab.ScenePieces.Count)
                        {
                            var candidate = tab.ScenePieces.ByIndex(pieceCursor++);

                            if (candidate.PiecePlacement != placement)
                                continue;

                            hierarchyGroup.PieceIds.Add(candidate.Id);

                            break;
                        }
                    }

                    continue;
                }

                // Old format group: #editor_group(Name,x:z,...)
                var resolved = new List<int>();

                foreach (var key in group.CoordinateKeys)
                {
                    if (key.Contains(':'))
                    {
                        var kparts = key.Split(':');

                        if (kparts.Length == 2 && int.TryParse(kparts[0], out int kx) && int.TryParse(kparts[1], out int kz))
                        {
                            var match = tab.ScenePieces.FirstOrDefault(p =>
                                Math.Abs((int)p.Position.X - kx) <= 1 && Math.Abs((int)p.Position.Z - kz) <= 1
                            );
                            if (match != null && !resolved.Contains(match.Id))
                                resolved.Add(match.Id);
                        }
                    }
                    else if (int.TryParse(key, out int legacyIdx) && legacyIdx >= 0 && legacyIdx < tab.ScenePieces.Count)
                    {
                        var legacyPiece = tab.ScenePieces.ByIndex(legacyIdx);
                        resolved.Add(legacyPiece.Id);
                    }
                }

                hierarchyGroup.PieceIds.AddRange(resolved);
            }

            // A piece belongs to one group at most, and only while it exists.
            var claimedIds = new HashSet<int>();

            foreach (var group in tab.HierarchyGroups)
            {
                group.PieceIds.RemoveAll(id =>
                    tab.ScenePieces.GetValueOrDefault(id) is null || !claimedIds.Add(id)
                );
            }

            // Store properties in the tab from World (set by Stage constructor)
            tab.TabName = tab.Stage.Name;
            tab.SkyColor = World.Sky;
            tab.FogColor = World.Fog;
            tab.GroundColor = World.GroundColor;
            tab.PolysEnabled = stageLoader.DrawPolys;
            tab.PolysColor = World.GroundPolysColor;
            var clouds = World.Clouds;
            tab.CloudsEnabled = stageLoader.DrawClouds;
            tab.CloudsColor = new Color3((short)clouds[0], (short)clouds[1], (short)clouds[2]);
            tab.CloudsParam4 = clouds[3];
            tab.CloudsHeight = clouds[4];
            tab.CloudCoverage = World.CloudCoverage;

            tab.MountainsEnabled = World.DrawMountains;
            tab.MountainsSeed = World.MountainSeed;
            tab.SnapA = World.Snap.R;
            tab.SnapB = World.Snap.G;
            tab.SnapC = World.Snap.B;
            tab.FadeFrom = World.FadeFrom;

            // Everything else the file format carries, straight off the loader.
            tab.Aerial = stageLoader.Aerial;
            tab.MusicPath = stageLoader.musicPath;
            tab.RemasteredMusicPath = stageLoader.remasteredMusicPath;
            tab.MusicFreqMul = stageLoader.musicFreqMul;
            tab.MusicTempoMul = stageLoader.musicTempoMul;
            tab.MusicLoopStart = stageLoader.musicLoop?.Start ?? 0;
            tab.MusicLoopEnd = stageLoader.musicLoop?.End ?? 0;
            tab.FogDensity = stageLoader.FogDensity is { } fogDensity ? Math.Max(0, (fogDensity - 1) / 2) : null;
            tab.LightsOn = stageLoader.LightsOn;
            tab.SpeedColors = stageLoader.SpeedColors;
            tab.StarsEnabled = stageLoader.DrawStars;
            tab.RainEnabled = stageLoader.RainEnabled;
            tab.RainColor = stageLoader.RainColor ?? StageLoader.DefaultRainColor;
            tab.SnowEnabled = stageLoader.SnowColor.HasValue;
            tab.SnowColor = stageLoader.SnowColor ?? StageLoader.DefaultSnowColor;
            tab.LightDirection = stageLoader.LightDirection ?? new Vector3(0, 1, 0);
            tab.MountainCoverage = stageLoader.MountainCoverage;
            tab.Texture = stageLoader.EnvironmentInstructions
                .OfType<TextureInstruction>()
                .LastOrDefault()?.Texture?.ToArray();
            tab.Physics = stageLoader.Physics;
            tab.Starts.Clear();
            tab.Starts.AddRange(stageLoader.Starts);
            tab.DescriptionLines.Clear();
            tab.DescriptionLines.AddRange(stageLoader.Description);
            tab.Pulse = stageLoader.Pulse;
            tab.FlameColors = stageLoader.FlameColors;
            tab.DeathZones.Clear();
            foreach (var zone in stageLoader.DeathZones)
                tab.DeathZones.Add(new EditorDeathZone(zone) { Id = tab.GetNextDeathZoneId() });
            tab.CampSpots = [.. stageLoader.CampSpots.Select(spot => new EditorCampSpot(spot))];
            tab.ActiveDeathZoneId = -1;

            // Add tab and activate it
            var previousTabIndex = _activeTabIndex;
            var replaced = sourceEdit?.Document ?? replacement?.Document;

            if (replaced is not null)
            {
                if (sourceEdit is not null)
                    CopyStageView(replaced, tab);
                _tabs[_activeTabIndex] = tab;
            }
            else
            {
                _tabs.Add(tab);
                _activeTabIndex = _tabs.Count - 1;
            }

            try
            {
                RecreateScene();
                RebuildAllWalls();

                if (importedStage is not null)
                {
                    tab.MusicPath = SaveImportedMusic(importedStage, tab.MusicPath);
                    tab.RemasteredMusicPath = SaveImportedMusic(importedStage, tab.RemasteredMusicPath);
                    source = BuildStageText()!;
                }

                if (source is not null)
                {
                    tab.SourceText = source;
                    tab.SourceBaseline = importedStage is not null ? source : BuildStageText();
                }

                if (unsavedDraft)
                    tab.HasUnsavedChanges = true;
                else if (opensCopy)
                    VFS.WriteAllBytesAtomic(path, Encoding.UTF8.GetBytes(source!), overwrite: false);

                if (sourceEdit is not null)
                    WriteStageSource(tab, sourceEdit.Text);
            }
            catch
            {
                if (replaced is not null)
                    _tabs[_activeTabIndex] = replaced;
                else
                    _tabs.RemoveAt(_activeTabIndex);
                _activeTabIndex = previousTabIndex;

                throw;
            }

            tab.StageRenderer.Adopt();
            pendingTab = null;
            previousEnvironment = null;

            if (replaced is not null)
            {
                if (_rendererRequests.Remove(replaced, out var request))
                    request.Cancel();
                DisposeStageTab(replaced);
                _editorHistories.Remove(replaced);
                StopMusicPreview(notify: false);
                CancelPlacement();
                UpdateCameraPosition();
            }

            Logging.Info($"Loaded stage: {tab.Stage.Name}");
            Touch();
        }
        catch (Exception ex)
        {
            await LoadingWork.NextFrame;
            if (pendingTab is not null)
                DisposeStageTab(pendingTab);
            if (previousEnvironment is not null && ReferenceEquals(ActiveTab, previousEnvironment))
                ApplyTabWorldValuesToWorld();

            if (opensCopy || sourceEdit is not null)
                throw;

            if (_editorDisposed || ex is OperationCanceledException)
                return;
            SentrySdk.CaptureException(ex);
            Logging.Error($"Error loading stage: {ex.Message}");
            GameSparker.MessageWindow.ShowMessage("Could not open stage", ex.Message);
        }
        finally
        {
            await LoadingWork.NextFrame;
            _openingStages.Remove(stageFileName);
        }
    }

    private static void CopyStageView(StageEditorTab from, StageEditorTab to)
    {
        to.CameraPosition = from.CameraPosition;
        to.CameraYaw = from.CameraYaw;
        to.CameraPitch = from.CameraPitch;
        to.CameraDistance = from.CameraDistance;
        to.ViewMode = from.ViewMode;
        to.TopDownHeight = from.TopDownHeight;
        to.TopDownOrtho = from.TopDownOrtho;
        to.TopDownPanPosition = from.TopDownPanPosition;
        to.ActiveDeathZoneId = -1;
    }

    private static List<string> EmbedImportedParts(StageLoader stage, HashSet<string> stockParts)
    {
        var directives = new List<string>();
        var embedded = new HashSet<Rad3d>(ReferenceEqualityComparer.Instance);

        foreach (var placement in stage.pieces)
        {
            var part = placement.Object;

            if (placement.Type == PiecePlacementType.Pile
                || placement.IsWall
                || stockParts.Contains(part.FileName)
                || !embedded.Add(part))
                continue;

            part.FileName = $"imported-part-{directives.Count + 1}";
            var model = LegacyAssetImporter.EncodeEmbeddedRad(RadModelSource.Write(part, isCar: false));
            directives.Add($"amodel({part.FileName},{model})");
        }

        return directives;
    }

    private static string SaveImportedMusic(StageLoader stage, string path)
    {
        if (stage.EmbeddedMusic?.TryGetValue(path, out var bytes) != true)
            return path;
        var extension = Path.GetExtension(path);

        if (extension.Length is < 2 or > 12 || !extension.Skip(1).All(char.IsAsciiLetterOrDigit))
            throw new InvalidDataException("The embedded soundtrack has an invalid file extension.");
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
        var local = $"custom/archive-{hash}{extension.ToLowerInvariant()}";
        var file = $"data/music/{local}";
        if (!VFS.FileExists(file))
            VFS.WriteAllBytesAtomic(file, bytes, overwrite: false);

        return local;
    }

    private static bool ShouldPreserveDirective(string line)
    {
        foreach (var prefix in _preservedDirectivePrefixes)
        {
            if (line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static void LoadPreservedDirectives(StageEditorTab tab, IEnumerable<string> lines)
    {
        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            const string prefix = "#editor_prefab(";

            if (line.StartsWith(prefix, StringComparison.Ordinal) && line.EndsWith(')'))
            {
                var fields = line[prefix.Length..^1].Split(',');

                if (fields.Length != 3 || fields.Any(string.IsNullOrWhiteSpace))
                    throw new FormatException("Expected a prefab name, model and paint.");
                Rad3d.DecodePaint(fields[2]);
                tab.Prefabs[Uri.UnescapeDataString(fields[0])] = (Uri.UnescapeDataString(fields[1]), fields[2]);
            }
            else if (ShouldPreserveDirective(line))
                tab.PreservedDirectives.Add(line);
        }
    }

    private static string Fmt(float value) => value.ToString("R", CultureInfo.InvariantCulture);

    /// <summary>
    /// Writes the briefing as one <c>desc()</c> line, escaping the breaks the reader turns back
    /// into lines. phy reads the whole briefing from a single physical line.
    /// </summary>
    private void WriteDescription(TextWriter writer)
    {
        if (ActiveTab!.DescriptionLines.Count == 0)
            return;

        var lines = ActiveTab.DescriptionLines.Select(line => line.Replace("\r", " ").Replace("\n", " "));
        writer.WriteLine($"desc({string.Join("\\n", lines)})");
    }

    private static string Fmt(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    /// <summary>Writes <c>directive(folder,file)</c>; the loader rejects a path without both.</summary>
    private static void WriteSoundtrack(TextWriter writer, string directive, string path)
    {
        var slash = path.LastIndexOf('/');

        if (slash <= 0 || slash == path.Length - 1)
            return;

        writer.WriteLine($"{directive}({path[..slash]},{path[(slash + 1)..]})");
    }

    /// <summary>phy-addons stage properties; defaults are left out so they stay absent.</summary>
    private static void WriteStagePhysics(TextWriter writer, StagePhysics physics)
    {
        if (physics.RechargedStats)
            writer.WriteLine("stats()");
        if (physics.Gravity != 1f)
            writer.WriteLine($"gravity({Fmt(physics.Gravity)})");
        if (physics.Grip != 1f)
            writer.WriteLine($"grip({Fmt(physics.Grip)})");
        if (physics.Powerloss != 1f)
            writer.WriteLine($"powerloss({Fmt(physics.Powerloss)})");
        if (physics.Damage != 1f)
            writer.WriteLine($"dam({Fmt(physics.Damage)})");
        if (physics.Lava != 0f)
            writer.WriteLine($"lava({Fmt(physics.Lava)})");
        // The directive is a multiplier on the stock 300 clamp.
        if (physics.MaxHit != 300f)
            writer.WriteLine($"maxhit({Fmt(physics.MaxHit / 300f)})");
        if (physics.Recoil != 1f)
            writer.WriteLine($"recoil({Fmt(physics.Recoil)})");
        if (physics.Rage != 1f)
            writer.WriteLine($"rage({Fmt(physics.Rage)})");
        if (physics.NoArrow)
            writer.WriteLine("noarrow()");
    }
}
