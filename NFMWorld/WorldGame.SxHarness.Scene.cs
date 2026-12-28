using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Text.Json;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Graphics;
using NFMWorld.Reactor;
using NFMWorld.UI;
using NFMWorldLibrary;
using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.Util;

namespace NFMWorld;

public partial class WorldGame
{
    /// <summary>
    /// Puts <paramref name="frame"/> where the window's back buffer would be, so a phase that draws thumbnails first
    /// and then returns to the screen still lands in the captured image.
    /// </summary>
    private sealed class HarnessCommandBuffer(ICommandBuffer inner, IRenderTarget frame) : ICommandBuffer
    {
        public void SetRenderTarget(IRenderTarget? target) => inner.SetRenderTarget(target ?? frame);
        public void SetPipeline(IPipelineState pipeline) => inner.SetPipeline(pipeline);
        public void SetVertexBuffer(int slot, IBuffer buffer, int strideBytes, int offsetBytes = 0)
            => inner.SetVertexBuffer(slot, buffer, strideBytes, offsetBytes);

        public void SetIndexBuffer(IBuffer buffer, int offsetBytes = 0) => inner.SetIndexBuffer(buffer, offsetBytes);
        public void SetShaderResource(int slot, ITexture texture, ISampler sampler)
            => inner.SetShaderResource(slot, texture, sampler);

        public void SetUniform(int slot, ReadOnlySpan<byte> value) => inner.SetUniform(slot, value);
        public void SetViewport(Viewport viewport) => inner.SetViewport(viewport);
        public void SetScissorRect(ScissorRect rect) => inner.SetScissorRect(rect);
        public void UpdateBuffer(IBuffer buffer, ReadOnlySpan<byte> data, int offsetBytes = 0)
            => inner.UpdateBuffer(buffer, data, offsetBytes);

        public void UpdateTexture(ITexture texture, int x, int y, int width, int height, ReadOnlySpan<byte> data)
            => inner.UpdateTexture(texture, x, y, width, height, data);

        public void Clear(ClearOptions options, ColorRgba color, float depth = 1f, int stencil = 0)
            => inner.Clear(options, color, depth, stencil);

        public void Draw(int startVertex, int primitiveCount) => inner.Draw(startVertex, primitiveCount);
        public void DrawIndexed(int baseVertex, int startIndex, int primitiveCount)
            => inner.DrawIndexed(baseVertex, startIndex, primitiveCount);

        public void DrawIndexedInstanced(int baseVertex, int startIndex, int primitiveCount, int instanceCount)
            => inner.DrawIndexedInstanced(baseVertex, startIndex, primitiveCount, instanceCount);
    }

    /// <summary>In a git worktree <c>.git</c> is a file naming the real directory, which is where captures go then.</summary>
    private static string ResolveHarnessOutput(string output)
    {
        var parts = output.Split(Path.DirectorySeparatorChar);
        var index = Array.IndexOf(parts, ".git");

        if (index < 0)
            return output;
        var git = string.Join(Path.DirectorySeparatorChar, parts[..(index + 1)]);

        if (!File.Exists(git))
            return output;
        var directory = File.ReadAllText(git).Trim()["gitdir:".Length..].Trim();

        return Path.GetFullPath(
            Path.Combine([directory, .. parts[(index + 1)..]]),
            Path.GetDirectoryName(git)!
        );
    }

    /// <summary>Loads what a phase needs to run for real. Relative file access stays inside the sandbox.</summary>
    private void PrepareHarnessScene(int width, int height, string sandbox)
    {
        if (Window.Width != width || Window.Height != height)
            throw new InvalidOperationException(
                $"A scene script must use the window's size, {Window.Width}x{Window.Height}."
            );

        Directory.CreateDirectory(sandbox);
        Directory.SetCurrentDirectory(sandbox);
        _ignoreFocus = true;

        // Loading content installs the headless backend; put the drawing one back.
        var backend = IBackend.Backend;
        BackendGameSparker.Load();
        IBackend.Backend = backend;
        GameSparker.RebuildCascades();
        GameSparker.error_mesh = new Mesh(BackendGameSparker.error_mesh);
        GameSparker.SettingsMenu = new SettingsMenu();
        IRadicalMusic.CurrentVolume = 0;
    }

    private static async Task OpenHarnessStage(StageEditorPhase phase, string source)
    {
        VFS.WriteAllBytesAtomic("data/stages/user/harness.txt", System.Text.Encoding.UTF8.GetBytes(source));
        var load = typeof(StageEditorPhase).GetMethod("LoadStageAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        await (Task)load.Invoke(phase, ["harness", null, null, null, null, null])!;
    }

    /// <summary>
    /// Reads fields, properties and items such as <c>ActiveTab.ScenePieces[0].Position.X</c>, private ones included.
    /// <c>[^1]</c> is the last item.
    /// </summary>
    private static object? ReadHarnessState(object root, string path)
    {
        const BindingFlags members = BindingFlags.Instance
                                     | BindingFlags.Static
                                     | BindingFlags.Public
                                     | BindingFlags.NonPublic
                                     | BindingFlags.DeclaredOnly;
        object? value = root;

        foreach (var segment in path.Replace("[", ".[", StringComparison.Ordinal).Split(
            '.',
            StringSplitOptions.RemoveEmptyEntries
        ))
        {
            if (value is null)
                return null;

            if (segment[0] == '[')
            {
                var items = ((IEnumerable)value).Cast<object?>().ToArray();
                var index = segment[1] == '^'
                    ? items.Length - int.Parse(segment[2..^1], CultureInfo.InvariantCulture)
                    : int.Parse(segment[1..^1], CultureInfo.InvariantCulture);

                if (index < 0 || index >= items.Length)
                    throw new InvalidOperationException($"{path}: {segment} is outside a list of {items.Length}.");
                value = items[index];

                continue;
            }

            var found = false;

            for (var type = value.GetType(); type is not null && !found; type = type.BaseType)
            {
                if (type.GetField(segment, members) is { } field)
                    (value, found) = (field.GetValue(value), true);
                else if (type.GetProperty(segment, members) is { } property)
                    (value, found) = (property.GetValue(value), true);

                if (found)
                    break;
            }

            if (!found)
                throw new InvalidOperationException($"{path}: {value!.GetType().Name} has no {segment}.");
        }

        return value;
    }

    private static string DescribeHarnessState(object? value) => value switch
    {
        null => "null",
        string text => text,
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        IEnumerable items => "[" + string.Join(", ", items.Cast<object?>().Select(DescribeHarnessState)) + "]",
        _ => value.ToString() ?? ""
    };

    /// <summary>Checks a value against a step's <c>value</c>, <c>not</c>, <c>contains</c>, <c>min</c> and <c>max</c>.</summary>
    private static bool MatchesHarnessState(object? value, JsonElement step)
    {
        var text = DescribeHarnessState(value);

        double Number() => value is Enum
            ? throw new InvalidOperationException($"Not a number: {step}")
            : double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

        bool Same(JsonElement expected) => expected.ValueKind switch
        {
            JsonValueKind.Number => value is not null
                                    && Math.Abs(Number() - expected.GetDouble())
                                    <= (step.TryGetProperty("tolerance", out var t) ? t.GetDouble() : 0.001),
            JsonValueKind.True or JsonValueKind.False => value is bool flag && flag == expected.GetBoolean(),
            JsonValueKind.Null => value is null,
            _ => text == expected.GetString()
        };

        return (!step.TryGetProperty("value", out var equal) || Same(equal))
               && (!step.TryGetProperty("not", out var different) || !Same(different))
               && (!step.TryGetProperty("contains", out var part) || text.Contains(part.GetString()!, StringComparison.Ordinal))
               && (!step.TryGetProperty("min", out var min) || (value is not null && Number() >= min.GetDouble()))
               && (!step.TryGetProperty("max", out var max) || (value is not null && Number() <= max.GetDouble()));
    }

    /// <summary>The window position of a point in the 3D view: a stage piece, a model polygon or a world position.</summary>
    private static Vector2? HarnessScenePoint(object phase, JsonElement step)
    {
        Vector3 world;

        if (step.TryGetProperty("piece", out var clicked) && !step.TryGetProperty("offset", out _))
            return ClickablePiecePoint((StageEditorPhase)phase, clicked.GetInt32());

        if (step.TryGetProperty("piece", out var piece))
        {
            var pieces = (IEnumerable)ReadHarnessState(phase, "ActiveTab.ScenePieces")!;
            world = (Vector3)pieces.Cast<StagePieceInstance>().Single(item => item.Id == piece.GetInt32()).Position;
        }
        else if (step.TryGetProperty("polygon", out var polygon))
        {
            var model = ((ModelEditorPhase)phase).ActiveTab!.Object!;
            var points = model.Mesh.Polys[polygon.GetInt32()].Points;
            world = Vector3.Transform(
                points.Aggregate(Vector3.Zero, (sum, point) => sum + point) / points.Length,
                model.MatrixWorld
            );
        }
        else if (step.TryGetProperty("world", out var position))
            world = Read(position);
        else
            return null;

        if (step.TryGetProperty("offset", out var offset))
            world += Read(offset);

        var camera = (Camera)ReadHarnessState(phase, phase is ModelEditorPhase ? "camera" : "activeCamera")!;

        return Debug.WorldToScreen(world, out var screen, camera)
            ? screen
            : throw new InvalidOperationException($"The point is behind the camera: {step}");

        static Vector3 Read(JsonElement value)
            => new(value[0].GetSingle(), value[1].GetSingle(), value[2].GetSingle());
    }

    /// <summary>A spot where a click picks the piece. Its origin is often empty, as under a checkpoint's arch.</summary>
    private static Vector2 ClickablePiecePoint(StageEditorPhase phase, int id)
    {
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        var pick = typeof(StageEditorPhase).GetMethod("PerformRayPicking", members)!;
        var usable = typeof(StageEditorPhase).GetMethod("CanUseViewport", members)!;
        var pieces = (IEnumerable)ReadHarnessState(phase, "ActiveTab.ScenePieces")!;
        var placement = pieces.Cast<StagePieceInstance>().Single(item => item.Id == id).PiecePlacement;
        var matrix = Matrix4x4.CreateScale(placement.Scale)
                     * Matrix4x4.CreateFromEuler((Euler)placement.Rotation)
                     * Matrix4x4.CreateTranslation((Vector3)placement.Position);
        var camera = (Camera)ReadHarnessState(phase, "activeCamera")!;

        foreach (var poly in placement.Object.Polys)
        {
            var middle = poly.Points.Aggregate(Vector3.Zero, (sum, point) => sum + point) / poly.Points.Length;

            if (Debug.WorldToScreen(Vector3.Transform(middle, matrix), out var screen, camera)
                && (bool)usable.Invoke(phase, [(int)screen.X, (int)screen.Y, false])!
                && (int)pick.Invoke(phase, [(int)screen.X, (int)screen.Y])! == id)
                return screen;
        }

        throw new InvalidOperationException($"Piece {id} cannot be clicked from here.");
    }
}
