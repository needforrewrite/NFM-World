using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Maxine.Extensions.Mathematics;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.DriverInterface.UI;
using NFMWorld.Discord;
using NFMWorld.Graphics;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI;
using NFMWorld.Util;
using NFMWorldLibrary;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Files;
using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Radpack;
using NFMWorldLibrary.Util;
using SignalsDotnet;
#if !NFMW_PREVIEW
using NFMWorld.UI.Components;
#endif

namespace NFMWorld.Gameplay;

/// <summary>
/// One archive radpack, shown on its own: a track under the stage-select flyover, or a model
/// spinning under an orbit camera. The browser's preview page boots this instead of the game.
/// </summary>
/// <remarks>
/// The radpack is fetched once here and loaded from those bytes, rather than through
/// <see cref="ContentCache"/>: the cache's prepare path is bound to the baked archive endpoint,
/// and a preview page may name another host. A stage therefore goes in with an explicit
/// <see cref="StageLoader"/> instead of being re-read from the content mount.
/// </remarks>
public sealed partial class ArchivePreviewPhase : BaseStageRenderingPhase
{
    private const float SpinDegreesPerSecond = 22f;
    private const float OrbitSensitivity = 0.3f;
    private const float ZoomSpeed = 0.25f;
    private const float MinDistance = 100f;
    private const float MaxDistance = 10000f;

    private readonly ArchivePreviewRequest _request;
    private readonly bool _thumbnailEditor;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly AroundStageCamera _stageCamera = new();

#if NFMW_PREVIEW
    /// <summary>
    /// How the asset's bytes arrive. The preview head fetches through the page, which can start the
    /// request before the runtime exists, so it carries no <c>HttpClient</c> and supplies the
    /// download. The phase still checks the hash.
    /// </summary>
    /// <remarks>Arguments: the asset hash and the archive host the request named, if any.</remarks>
    public static Func<string, string?, CancellationToken, Task<byte[]>> Downloader { get; set; } =
        static (_, _, _) => throw new NotSupportedException("This build has no downloader.");
#else
    /// <summary>Only for an explicit archive host; the baked endpoint's client is shared.</summary>
    private readonly ArchiveContentClient? _ownClient;
    private readonly string? _reviewName;
    private readonly Action? _returnToReview;
    private bool _previousDebugDisplay;
#endif

    private Scene? _scene;
    private EditorObject? _model;
    private readonly Signal<ITexture?> _texture = new(null);
    private Vector3 _focus;
    private float _distance = 800f;
    private float _yaw;
    private float _pitch = 10f;
    private float _spin;
    private bool _orbiting;
    private int _dragX;
    private int _dragY;
    private float _dragYaw;
    private float _dragPitch;
    private bool _disposed;
    private bool _failed;
    private int _thumbnailFrames;

    public bool ThumbnailReady => _thumbnailFrames >= 4;

    public override DiscordPresence? Presence
        => DiscordPresenceBuilder.Simple("archive-preview", "Archive", "Previewing an upload");

    public bool ThumbnailFailed { get; private set; }

    /// <summary>Whether the current asset failed to load.</summary>
    public bool Failed => _failed;

    public ArchivePreviewPhase(ArchivePreviewRequest request) : this(request, null, null)
    {
    }

    internal ArchivePreviewPhase(
        ArchivePreviewRequest request,
        string? reviewName,
        Func<CancellationToken, Task<byte[]>>? download,
        Action? returnToReview = null
    )
    {
        _thumbnailEditor = request.ThumbnailEditor;
        _request = request with { Source = null };
        _cosmeticItem = request.Item;

#if !NFMW_PREVIEW
        _reviewName = reviewName;
        _returnToReview = returnToReview;
        _ownClient = request.Source is null && download is null && request.ArchiveUrl is { } url
            ? new ArchiveContentClient(url)
            : null;
#endif

        _ = LoadAsync(request.Source, download);
    }

#if !NFMW_PREVIEW
    private ArchiveContentClient Client => _ownClient ?? GarageController.ContentClient;

    private Node? ReviewHeader() => _reviewName is null ? null : Sx.View(
        style: () => Sx.Styles(position: Position.Absolute, top: 16, left: 16, alignItems: Align.Center, gapColumn: 14),
        children:
        [
            MenuButton.Create(() => "BACK", CloseReview, size: ButtonSize.Sm),
            Sx.Text(text: () => _reviewName, style: () => Sx.TextStyles(foregroundColor: Theme.TextPrimary, fontSize: 18))
        ]
    );

    public override void KeyPressed(Key key, bool imguiWantsKeyboard, in Keys keys)
    {
        if (_reviewName is not null && key == Key.Escape && !imguiWantsKeyboard)
            CloseReview();
    }

    private void CloseReview()
    {
        GameSparker.PopPhase();
        _returnToReview?.Invoke();
    }

    public override void Exit()
    {
        base.Exit();
        if (_reviewName is not null)
            DebugDisplay = _previousDebugDisplay;
    }
#endif

    public override Node? BuildUi() => Sx.View(
        style: () => Sx.Styles(width: 100.Percent(), height: 100.Percent()),
        children:
        [
            Sx.Show(() => _texture.Value is not null, () => new TexturePreview
            {
                ImageData = new TextureImage(_texture.Value!),
                Styles = Sx.Styles(
                    position: Position.Absolute,
                    top: 60,
                    left: 16,
                    right: 16,
                    bottom: 16,
                    pointerEvents: false
                )
            }),
#if !NFMW_PREVIEW
            ReviewHeader()
#endif
        ]
    );

    private sealed class TexturePreview : Image
    {
        protected override void RenderContent(Vector2 position, Vector2 size)
        {
            if (ImageData is not { } image || size.X <= 0 || size.Y <= 0)
                return;
            var scale = Math.Min(size.X / image.Width, size.Y / image.Height);
            var fit = new Vector2(image.Width, image.Height) * scale;
            var origin = position + (size - fit) * 0.5f;
            base.RenderContent(origin, fit);
        }
    }

    public override void Enter()
    {
#if !NFMW_PREVIEW
        _previousDebugDisplay = DebugDisplay;
#endif
        DebugDisplay = false;
        base.Enter();
    }

    private async Task LoadAsync(byte[]? source, Func<CancellationToken, Task<byte[]>>? download)
    {
        using var operation = LoadingWork.Begin("Loading the asset…");

        try
        {
            if (_request.Mode == ArchivePreviewMode.TimeTrial)
            {
                const string ttTitle = "Could not preview the time trial";

                if (!(_request.ReplayId > 0))
                {
                    await FailAsync(ttTitle, "That is not a replay id.");

                    return;
                }

                try
                {
                    operation.Report("Downloading the replay…");
                    byte[] ttBytes;
                    if (source is not null)
                        ttBytes = source;
                    else if (download is not null)
                        ttBytes = await download(_cancellation.Token);
#if NFMW_PREVIEW
                    else
                        ttBytes = await Downloader($"tt/replay/{_request.ReplayId}", _request.ArchiveUrl, _cancellation.Token);
#else
                    else
                    {
                        using var replayClient = new ArchiveReplayClient(_request.ArchiveUrl ?? ArchiveEndpoint.Url);
                        ttBytes = await replayClient.DownloadAsync(
                            _request.ReplayId,
                            RadpackLimits.MaxTimeTrialBytes,
                            _cancellation.Token
                        );
                    }
#endif

                    if (ttBytes.Length > RadpackLimits.MaxTimeTrialBytes)
                        throw new InvalidDataException($"Replay is larger than {RadpackLimits.MaxTimeTrialBytes} bytes.");

                    await LoadingWork.NextFrame;

                    if (_cancellation.IsCancellationRequested)
                        return;

                    SavedTimeTrial replay;

                    try
                    {
                        replay = SavedTimeTrial.Load(ttBytes)
                                 ?? throw new InvalidDataException("The download is not a readable recording.");
                    }
                    catch (Exception ex) when (ex is not InvalidDataException and not OperationCanceledException)
                    {
                        throw new InvalidDataException("The download is not a readable recording.", ex);
                    }

                    if (!SavedTimeTrial.IsPlayable(replay.Version ?? 0))
                        throw new InvalidDataException(
                            $"This recording was made by another game version (v{replay.Version ?? 0}) and cannot be played here."
                        );

                    if (replay.TickCount == 0)
                        throw new InvalidDataException("This recording has no frames.");

                    if (_cancellation.IsCancellationRequested)
                        return;

                    await PreloadReplaySkinAsync(replay.Cosmetics);

                    if (_cancellation.IsCancellationRequested)
                        return;

                    // The viewer is the root here:
                    // it has no phase to pop back to, so BACK restarts it.
                    Action? back = null;
                    back = () => GameSparker.Phases.SetRoot(new ReplayViewerPhase(replay, back));
                    GameSparker.Phases.SetRoot(new ReplayViewerPhase(replay, back));
                }
                catch (OperationCanceledException) when (_cancellation.IsCancellationRequested)
                {
                }

#if NFMW_PREVIEW
                catch (Exception ex) when(ex is TaskCanceledException or InvalidDataException
                                               or IOException or UnauthorizedAccessException)
#else
                catch (Exception ex) when(ex is HttpRequestException or TaskCanceledException or InvalidDataException
                                               or IOException or UnauthorizedAccessException)
#endif
                {
                    await FailAsync(ttTitle, DescribeFailure(ex));
                }

                catch (Exception ex)
                {
                    await FailAsync(ttTitle, $"{ex.GetType().Name}: {ex.Message}");
                }

                return;
            }

            if (!ContentHashes.TryResolve(_request.Hash, out var hash))
            {
                await FailAsync("Could not preview the asset", "That is not a content hash.");

                return;
            }

            operation.Report("Downloading the asset…");
            var bytes = source
                        ?? (download is not null
                            ? await download(_cancellation.Token)
#if !NFMW_PREVIEW
                : await Client.DownloadAsync(
                    hash,
                    RadpackLimits.MaxCompressedBytes,
                    _cancellation.Token,
                    _request.Thumbnail
                ));
#else
            : await Downloader(
                _request.Thumbnail ? $"assets/{hash}/thumbnail-source" : $"assets/{hash}",
                _request.ArchiveUrl,
                _cancellation.Token
            ));
#endif
            bytes = RadpackCipher.Plain(bytes);

#if !NFMW_PREVIEW

            if (source is not null || download is not null)
#endif
            {
                if (bytes.Length > RadpackLimits.MaxCompressedBytes)
                    throw new InvalidDataException($"Asset is larger than {RadpackLimits.MaxCompressedBytes} bytes.");
                if (ContentHashes.OfAsset(bytes) != hash)
                    throw new InvalidDataException("The downloaded asset's hash does not match the requested one.");
            }

            await LoadingWork.NextFrame;

            if (_cancellation.IsCancellationRequested)
                return;

            if (_request.Mode == ArchivePreviewMode.Model && !bytes.AsSpan().StartsWith("RAD"u8))
            {
                BuildModel(RadParser.ParseRad(Encoding.UTF8.GetString(bytes), hash));

                return;
            }

            var kind = HeaderKind(bytes);

            if (_request.Mode == ArchivePreviewMode.Texture)
            {
                operation.Report("Loading the texture…");
                var textureAsset = RadpackReader.Read(
                    bytes,
                    RadpackReader.ArchivePrefix + hash,
                    RadpackType.Texture,
                    RadpackLimits.MaxCompressedBytes,
                    RadpackLimits.MaxDecompressedBytes
                );

                if (textureAsset is not RadpackTexture texture)
                    throw new InvalidDataException("The radpack carries no texture.");

                await LoadingWork.NextFrame;
                if (!_cancellation.IsCancellationRequested)
                    BuildTexture(texture);

                return;
            }

            var mode = ResolveMode(kind);
            var reference = RadpackReader.ArchivePrefix + hash;

            if (mode == ArchivePreviewMode.Stage)
            {
                operation.Report("Building the stage…");
                var stage = RadpackReader.Read(
                    bytes,
                    reference,
                    RadpackType.Track,
                    RadpackLimits.MaxCompressedBytes,
                    RadpackLimits.MaxDecompressedBytes
                );

                if (stage is not RadpackStage track)
                    throw new InvalidDataException("The radpack carries no stage.");

                await LoadingWork.NextFrame;

                if (_cancellation.IsCancellationRequested)
                    return;
                BeginStageLoad(reference, loadMusic: false, stageData: track.Stage);

                return;
            }

            operation.Report("Building the model…");
            var asset = RadpackReader.Read(
                bytes,
                reference,
                kind,
                RadpackLimits.MaxCompressedBytes,
                RadpackLimits.MaxDecompressedBytes
            );

            if (asset is not RadpackRad3d model)
                throw new InvalidDataException("The radpack carries no model.");

            await LoadingWork.NextFrame;

            if (_cancellation.IsCancellationRequested)
                return;

            if (_request.Mode == ArchivePreviewMode.Cosmetic)
            {
                _cosmeticBody = model.Rad;
                await WearAsync(_cosmeticItem);
            }
            else
                BuildModel(model.Rad);
        }

        catch (OperationCanceledException)when(_cancellation.IsCancellationRequested)
        {
            // Our own token: the phase is going away, so there is nobody to tell.
        }

#if NFMW_PREVIEW
        catch (Exception ex) when(ex is TaskCanceledException or InvalidDataException
                                       or IOException or UnauthorizedAccessException)
#else
        catch (Exception ex) when(ex is HttpRequestException or TaskCanceledException or InvalidDataException
                                       or IOException or UnauthorizedAccessException)
#endif
        {
            await FailAsync("Could not preview the asset", DescribeFailure(ex));
        }

        catch (Exception ex)
        {
            await FailAsync("Could not preview the asset", $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// A message a player can act on. The browser build runs without ICU, so a framework
    /// exception's own <see cref="Exception.Message"/> is its resource key
    /// (<c>net_http_message_not_success_statuscode_reason</c>) rather than a sentence.
    /// </summary>
    private static string DescribeFailure(Exception ex)
        => ex switch
        {
#if !NFMW_PREVIEW
            HttpRequestException { StatusCode: { } status } => $"The archive answered {(int)status} {status}.",
            HttpRequestException => "Could not reach the archive.",
#endif
            TaskCanceledException => "The archive did not answer in time.",
            _ when ex.InnerException is { } inner => $"{ex.Message} ({inner.GetType().Name}: {inner.Message})",
            _ => ex.Message
        };

    private async Task FailAsync(string title, string message)
    {
        Logging.Error($"[Preview] {title}: {message}");
        await LoadingWork.NextFrame;

        if (_disposed || _cancellation.IsCancellationRequested)
            return;
        _failed = true;
        if (_request.Thumbnail)
            ThumbnailFailed = true;
        else
            GameSparker.MessageWindow.ShowMessage(title, message);
    }

    /// <summary>The radpack header's declared kind; the whole format starts with it.</summary>
    private static RadpackType HeaderKind(ReadOnlySpan<byte> bytes)
    {
        if (!RadpackSerializer.TryReadType(bytes, out var type))
            throw new InvalidDataException("The download is not a radpack.");

        return type;
    }

    /// <summary>Which of the two views the header kind allows and the request asked for.</summary>
    private ArchivePreviewMode ResolveMode(RadpackType kind)
    {
        var isModel = kind is RadpackType.Car or RadpackType.TrackPiece or RadpackType.Wheel or RadpackType.Skin;

        if (isModel && _request.Mode != ArchivePreviewMode.Stage)
            return ArchivePreviewMode.Model;

        if (kind == RadpackType.Track && _request.Mode != ArchivePreviewMode.Model)
            return ArchivePreviewMode.Stage;

        if (_request.Mode == ArchivePreviewMode.Auto)
            throw new InvalidDataException($"A {kind} radpack has nothing to show.");

        throw new InvalidDataException(
            $"This upload is a {kind}, not a {(_request.Mode == ArchivePreviewMode.Stage ? "stage" : "model")}."
        );
    }

    private void BuildModel(Rad3d rad)
    {
        // What the editors do before they draw a model: the polygons read World's environment
        // values, which no stage has set here.
        World.ResetValues();

        _model = new EditorObject(rad, showCollision: false);
        _scene = new Scene(GameSparker.GraphicsDevice, [_model], Camera, []);
        _distance = Math.Clamp(rad.MaxRadius * 2.5f, MinDistance, MaxDistance);

        if (_request.Thumbnail)
        {
            Camera.Fov = 34;
            Camera.PositionWithoutInterpolation = Vector3.Normalize(new Vector3(0.85f, -0.24f, 0.46f))
                                                  * Math.Max(_distance, rad.MaxRadius * 3);
            Camera.LookAtWithoutInterpolation = Vector3.Zero;

            return;
        }

        UpdateModelCamera();
    }

    private void BuildTexture(RadpackTexture texture)
    {
        var bytes = texture.RawData.AsSpan();
        var dds = texture.TextureFormat == RadTextureFormat.Dds;

        if (bytes.Length < 24
            || (dds ? !bytes.StartsWith("DDS "u8)
                : !bytes.StartsWith<byte>([137, 80, 78, 71, 13, 10, 26, 10])
                  || !bytes[12..16].SequenceEqual("IHDR"u8)))
            throw new InvalidDataException("The radpack contains an invalid texture.");

        var width = dds ? BinaryPrimitives.ReadInt32LittleEndian(bytes[16..])
            : BinaryPrimitives.ReadInt32BigEndian(bytes[16..]);
        var height = dds ? BinaryPrimitives.ReadInt32LittleEndian(bytes[12..])
            : BinaryPrimitives.ReadInt32BigEndian(bytes[20..]);

        if (width is <= 0 or > 8192 || height is <= 0 or > 8192)
            throw new InvalidDataException("The decoded texture exceeds the preview size limit.");

        using var stream = new MemoryStream(texture.RawData, writable: false);
        _texture.Value = dds
            ? DdsReader.LoadFromStream(GameSparker.GraphicsDevice, stream)
            : TextureLoader.LoadFromStream(GameSparker.GraphicsDevice, stream);
    }

    protected override void OnStageLoaded()
    {
        if (_request.Thumbnail)
        {
            PositionStageThumbnailCamera();

            return;
        }

        CurrentStage!.FadeFromOverride = 9999999;
        _stageCamera.Reset();
        _stageCamera.AroundStage(Camera, CurrentStage.Backend);
    }

    public override void GameTick()
    {
        if (_request.Thumbnail)
        {
            base.GameTick();

            return;
        }

        if (_cosmeticCar is not null)
        {
            TickCosmetic();

            return;
        }

        if (_model is { } model)
        {
            // Snapshot the previous transform, then advance: the render interpolates between them.
            model.GameTick();
            _spin = (_spin + SpinDegreesPerSecond / Physics.TargetTps) % 360f;
            model.Rotation = new f64Euler(
                f64AngleSingle.FromDegrees((fix64)_spin),
                f64AngleSingle.ZeroAngle,
                f64AngleSingle.ZeroAngle
            );
            UpdateModelCamera();

            return;
        }

        base.GameTick();
        if (CurrentStage != null)
            _stageCamera.AroundStage(Camera, CurrentStage.Backend);
    }

    public override void Render(ICommandBuffer cb, float alpha)
    {
        var thickness = World.OutlineThickness;
        var pixelOutlines = World.PixelOutlines;

        try
        {
            World.OutlineThickness = thickness * Math.Clamp(Camera.Height / 720f, 0f, 1f);
            World.PixelOutlines = false;
            if (_scene is null)
                base.Render(cb, alpha);
            else
                _scene.Render(cb, alpha, useShadowMapping: false);
            if (_request.Thumbnail && (_scene is not null || CurrentStage is not null))
                _thumbnailFrames++;
        }
        finally
        {
            World.OutlineThickness = thickness;
            World.PixelOutlines = pixelOutlines;
        }
    }

    protected override void OnStageLoadFailed(Exception ex)
    {
        if (_request.Thumbnail)
            ThumbnailFailed = true;
        else
            base.OnStageLoadFailed(ex);
    }

    private void PositionStageThumbnailCamera()
    {
        var seed = int.Parse(_request.Hash.AsSpan(0, 8), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var (eye, target) = StageThumbnailCamera.Choose(CurrentStage!.Backend.StageLoader, seed);
        Camera.Fov = 49;
        Camera.PositionWithoutInterpolation = eye;
        Camera.LookAtWithoutInterpolation = target;
    }

    public void MoveThumbnailCamera(float forward, float strafe, float rise, float dx, float dy, float elapsed, bool boost)
    {
        if (!_thumbnailEditor || CurrentStage is null)
            return;

        var direction = Vector3.Normalize(Camera.LookAt - Camera.Position);
        var yaw = MathF.Atan2(direction.X, direction.Z) + dx * 0.003f;
        var pitch = Math.Clamp(MathF.Asin(Math.Clamp(-direction.Y, -1f, 1f)) - dy * 0.003f, -1.55f, 1.55f);
        var (sinYaw, cosYaw) = MathF.SinCos(yaw);
        var (sinPitch, cosPitch) = MathF.SinCos(pitch);
        direction = new Vector3(sinYaw * cosPitch, -sinPitch, cosYaw * cosPitch);
        var right = new Vector3(cosYaw, 0, -sinYaw);
        var move = direction * forward + right * strafe - Vector3.UnitY * rise;
        if (move.LengthSquared() > 1)
            move = Vector3.Normalize(move);

        var eye = Camera.Position + move * Math.Clamp(elapsed, 0, 0.05f) * (boost ? 9600 : 2400);
        Camera.PositionWithoutInterpolation = eye;
        Camera.LookAtWithoutInterpolation = eye + direction * 1000f;
    }

    public void ResetThumbnailCamera()
    {
        if (_thumbnailEditor && CurrentStage is not null)
            PositionStageThumbnailCamera();
    }

    public string ThumbnailLayout()
    {
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer);
        writer.WriteStartArray();

        if (CurrentStage is { } stage)
        {
            foreach (var polygon in StageMinimap.Extract(stage.Backend, includeWalls: false))
            {
                var vertices = polygon.Vertices;

                if (!float.IsFinite(vertices[0].X)
                    || !float.IsFinite(vertices[0].Y)
                    || !float.IsFinite(vertices[1].X)
                    || !float.IsFinite(vertices[1].Y)
                    || !float.IsFinite(vertices[2].X)
                    || !float.IsFinite(vertices[2].Y))
                    continue;

                writer.WriteStartArray();
                writer.WriteNumberValue(polygon.R << 16 | polygon.G << 8 | polygon.B);

                for (var i = 0; i < 3; i++)
                {
                    writer.WriteNumberValue(vertices[i].X);
                    writer.WriteNumberValue(-vertices[i].Y);
                }

                writer.WriteEndArray();
            }
        }

        writer.WriteEndArray();
        writer.Flush();

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private void UpdateModelCamera()
    {
        var yawRad = MathUtil.DegreesToRadians(_yaw);
        var pitchRad = MathUtil.DegreesToRadians(_pitch);
        var x = _distance * (float)(Math.Cos(pitchRad) * Math.Sin(yawRad));
        var y = -_distance * (float)Math.Sin(pitchRad);
        var z = _distance * (float)(Math.Cos(pitchRad) * Math.Cos(yawRad));

        // -z, so yaw 0 looks at the model's nose side the way the model editor does.
        Camera.PositionWithoutInterpolation = _focus + new Vector3(x, y, -z);
        Camera.LookAtWithoutInterpolation = _focus;
    }

    public override void MousePressed(
        int x,
        int y,
        bool imguiWantsMouse,
        MouseButton button,
        MouseButtons buttons,
        bool ctrlKey,
        bool shiftKey,
        bool altKey
    )
    {
        base.MousePressed(x, y, imguiWantsMouse, button, buttons, ctrlKey, shiftKey, altKey);

        if (!CanOrbit || imguiWantsMouse || button != MouseButton.Primary)
            return;

        _orbiting = true;
        _dragX = x;
        _dragY = y;
        _dragYaw = _yaw;
        _dragPitch = _pitch;
    }

    public override void MouseMoved(
        int x,
        int y,
        bool imguiWantsMouse,
        MouseButtons buttons,
        bool ctrlKey,
        bool shiftKey,
        bool altKey
    )
    {
        base.MouseMoved(x, y, imguiWantsMouse, buttons, ctrlKey, shiftKey, altKey);

        if (!_orbiting || !CanOrbit)
            return;

        _yaw = _dragYaw + (x - _dragX) * OrbitSensitivity;
        _pitch = Math.Clamp(_dragPitch - (y - _dragY) * OrbitSensitivity, _cosmeticCar is null ? -89f : 2f, 89f);
        UpdateModelCamera();
    }

    public override void MouseReleased(
        int x,
        int y,
        bool imguiWantsMouse,
        MouseButton button,
        MouseButtons buttons,
        bool ctrlKey,
        bool shiftKey,
        bool altKey
    )
    {
        base.MouseReleased(x, y, imguiWantsMouse, button, buttons, ctrlKey, shiftKey, altKey);
        if (button == MouseButton.Primary)
            _orbiting = false;
    }

    public override void MouseScrolled(
        int x,
        int y,
        int delta,
        bool imguiWantsMouse,
        MouseButtons buttons,
        bool ctrlKey,
        bool shiftKey,
        bool altKey
    )
    {
        base.MouseScrolled(x, y, delta, imguiWantsMouse, buttons, ctrlKey, shiftKey, altKey);

        if (!CanOrbit || imguiWantsMouse || delta == 0)
            return;

        _zoomed = true;
        _distance = Math.Clamp(_distance - delta * ZoomSpeed, MinDistance, MaxDistance);
        UpdateModelCamera();
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        if (!disposing || _disposed)
            return;
        _disposed = true;

        _cancellation.Cancel();
        _cancellation.Dispose();
#if !NFMW_PREVIEW
        _ownClient?.Dispose();
#endif
        _scene?.Dispose();
        _scene = null;
        _model?.Dispose();
        _model = null;
        DisposeCosmetic();
        _texture.Value?.Dispose();
        _texture.Value = null;
    }
}
