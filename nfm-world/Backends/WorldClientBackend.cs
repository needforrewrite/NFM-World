using System.Collections.Concurrent;
using System.Numerics;
using Apos.Shapes;
using CommunityToolkit.HighPerformance;
using NFMWorld.Audio;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Graphics;
using NFMWorld.Util;
using NFMWorldLibrary.Util;
using TextHorizontalAlignment = NFMWorld.DriverInterface.DriverInterface.TextHorizontalAlignment;

namespace NFMWorld;

/// <summary>
/// Owns the <see cref="AbstractionNvgRenderer"/> (NanoVG's <c>INvgRenderer</c> against
/// <see cref="IGraphicsDevice"/>) and the <c>NvgContext</c> built from it. Replaces the old
/// <c>NvgContext(GraphicsDevice, ...)</c> XNA constructor.
/// </summary>
public class AposRenderer : IDisposable
{
    private readonly ShapeBatch _sb;
    private readonly ImmediateBatch3D _batch3D;
    private readonly WorldClientBackend.AposGraphics _graphics;

    public AposRenderer(IGraphicsDevice graphicsDevice)
    {
        _sb = new ShapeBatch(graphicsDevice);
        _batch3D = new ImmediateBatch3D(graphicsDevice);
        IBackend.Backend = new WorldClientBackend(_sb, _batch3D, graphicsDevice);
        _graphics = (WorldClientBackend.AposGraphics)IBackend.Backend.Graphics;
    }

    /// <summary>Must be called with the frame's live command buffer before any drawing is done
    /// through <see cref="IBackend.Backend"/>'s <see cref="IGraphics"/> this frame.</summary>
    public void BeginFrame(ICommandBuffer cb)
    {
        _batch3D.Reset();
        _graphics.PrepareSvgImages(_sb, cb);
        _sb.Begin(cb);
    }

    public void Render()
    {
        _sb.End();
    }

    public void Dispose()
    {
        _sb.Dispose();
        _graphics.ReleaseSvgImages();
        _batch3D.Dispose();
    }
}

internal sealed class WorldClientBackend(ShapeBatch sb, ImmediateBatch3D batch3D, IGraphicsDevice graphicsDevice) : IBackend
{
    public IGraphics3D Graphics3D => batch3D;

#if NFMW_PREVIEW
    public IRadicalMusic LoadMusic(string file, double tempomul) => NullMusic.Instance;

    public void StopAllSounds()
    {
    }

    public ISoundClip GetSound(string filePath) => NullSoundClip.Instance;
#else
    // FAudio has no wasm build, so the browser plays the same decoded PCM through Web Audio.
    // Music is the exception the interface cannot express: it lives in a separate archive and has
    // to be fetched, so the browser's music loading is driven by the phase (see
    // BaseStageRenderingPhase.LoadStageMusic) and this only answers for the desktop path.
    public IRadicalMusic LoadMusic(string file, double tempomul) =>
        new FaudioMusic(file, tempomul);

    public void StopAllSounds()
    {
        if (OperatingSystem.IsBrowser())
            WebAudioBackend.StopAllSounds();
        else
            FaudioSoundClip.StopAll();
    }

    public ISoundClip GetSound(string filePath) =>
        OperatingSystem.IsBrowser()
            ? new WebAudioSoundClip(filePath)
            : new FaudioSoundClip(filePath);
#endif

    public IGraphics Graphics { get; } = new AposGraphics(sb, graphicsDevice);

    public sealed class AposGraphics : IGraphics
    {
        private readonly IGraphicsDevice _graphicsDevice;
        private ITexture? _svgCacheGuard;
        private readonly ConcurrentDictionary<string, AposShapeSvg> _adjustedSvgImages = new();

        internal void PrepareSvgImages(ShapeBatch batch, ICommandBuffer cb)
        {
            var images = _imageCache.Values.OfType<AposShapeSvg>()
                .Concat(_adjustedSvgImages.Values)
                .Where(image => image.NeedsCache(_graphicsDevice)).ToArray();

            if (images.Length == 0)
                return;

            // Replace the batch's retained texture before rebuilding a cache it may reference.
            _svgCacheGuard ??= _graphicsDevice.CreateTexture(
                new TextureDesc(1, 1, TextureFormat.Rgba8),
                [255, 255, 255, 255]
            );
            batch.Begin(cb);
            batch.Draw(_svgCacheGuard, new RectangleF(-2, -2, 1, 1));
            batch.End();
            foreach (var image in images)
                image.Prepare(_graphicsDevice, batch, cb);
        }

        internal void ReleaseSvgImages()
        {
            foreach (var image in _imageCache.Values.OfType<AposShapeSvg>().Concat(_adjustedSvgImages.Values))
                image.ReleaseCache();
            _svgCacheGuard?.Dispose();
            _svgCacheGuard = null;
        }

        public Vector2 Viewport => new(_graphicsDevice.Swapchain.Width, _graphicsDevice.Swapchain.Height);

        public float Scale { get; set; } = 1;

        private Color _alpha = new(1f, 1f, 1f, 1f);

        public float Alpha
        {
            set
            {
                _alpha = new Color(1f, 1f, 1f, value);

                if (_colorOrig.Colors != null)
                {
                    _color = new Gradient(
                        _colorOrig.AXY,
                        _colorOrig.BXY,
                        new ColorRamp(
                            _colorOrig.Colors.Colors.Zip(_colorOrig.Colors.Positions).Select(c => (c.Second, c.First * _alpha))
                                .ToArray()
                        ),
                        _color.S,
                        _color.RS,
                        _color.AOffset,
                        _color.BOffset,
                        _color.IsLocal
                    );
                }
                else
                {
                    _color = new Gradient(
                        _colorOrig.AXY,
                        _colorOrig.AC * _alpha,
                        _colorOrig.BXY,
                        _color.BC * _alpha,
                        _color.S,
                        _color.RS,
                        _color.AOffset,
                        _color.BOffset,
                        _color.IsLocal
                    );
                }
            }
        }

        private readonly ShapeBatch _sb;

        // Everything the per-frame counters and the debug overlay draw: digits, the punctuation
        // between them, and the labels' own letters. Baked at font load so no frame pays for a
        // cold glyph the first time a counter ticks over to it.
        private const string PerFrameChars =
            "0123456789.-+%,:()/ " + "FpsElapsedTimTickGTCFrme(CPU)UsUpdatLua callsTabstr-inshoicnrswzdm";

        private readonly Dictionary<FontFamily, ShapeFont> _fonts = new();

        // Fonts that hold only symbols, stood behind every text font so an arrow or a triangle
        // draws instead of the missing glyph box. Loaded once and shared by all of them, so
        // they are deliberately left out of _fonts and out of the disposal pass.
        private readonly List<ShapeFont> _symbols = [];
        private readonly ConcurrentDictionary<string, IImage> _imageCache = new();

        private Gradient _colorOrig;
        private Gradient _color;
        private Font _font;

        private float _strokeWidth = 0.5f;
        private float _aaSize = 1.5f;
        private PathCap _cap = PathCap.Round;
        private PathJoin _join = PathJoin.Round;

        // Canvas tracks whether a point is current for you; this interface doesn't hand one back,
        // so the path builder keeps its own for the Arc overload to join to.
        private bool _hasCurrentPoint;
        private RectangleF? _clipRect;
        private float _clipRounding;

        // Everything a nested draw can change and a caller expects back. A HUD that sets a 3px
        // outline and restores must not leave every later node drawing 3px outlines.
        private readonly Stack<(RectangleF? Clip, float Rounding, float Stroke, float Aa, PathCap Cap, PathJoin Join,
            AAStyle Style)> _savedStates = [];

        public AposGraphics(ShapeBatch sb, IGraphicsDevice graphicsDevice)
        {
            _graphicsDevice = graphicsDevice;
            _sb = sb;

#if NFMW_PREVIEW
            // One text font stands in for every family; the preview's data pack carries no others.
            var text = LoadFont("./data/fonts/NotoSans-Regular.ttf");

            foreach (var family in Enum.GetValues<FontFamily>())
                _fonts[family] = text;
#else
            LoadSymbolFonts();

            _fonts[FontFamily.DroidSans] = LoadFont("./data/fonts/DroidSans.ttf");
            _fonts[FontFamily.AdventureHollow] = LoadFont("./data/fonts/AdventureHollow.otf");
            _fonts[FontFamily.Adventure] = LoadFont("./data/fonts/Adventure.otf");
            _fonts[FontFamily.RobotoMono] = LoadFont("./data/fonts/RobotoMono-Regular.ttf");
            _fonts[FontFamily.NotoSans] = LoadFont("./data/fonts/NotoSans-Regular.ttf");
            _fonts[FontFamily.Digital7] = LoadFont("./data/fonts/Digital7.ttf");
            _fonts[FontFamily.Yukari] = LoadFont("./data/fonts/Yukari.ttf");
#endif
        }

        private ShapeFont LoadFont(string fontFile)
        {
            ShapeFont font = new ShapeFont(VFS.ReadAllBytes(fontFile));

            // Order matters: this first, so it covers the arrows, then the second for the
            // geometric shapes and dingbats it has nothing for.

            foreach (ShapeFont symbols in _symbols)
            {
                font.AddFallback(symbols);
            }

            // The build bakes ASCII and Latin-1 into <font>.msdf; loading that is what keeps this
            // from spending seconds here, which on the browser was most of the launch. Taken before
            // any Prewarm call, since the file is only consulted for glyphs not baked yet.
            //
            // Absent or stale is not an error: a font whose bytes changed misses, and everything it
            // did not cover still bakes on first draw. That is a slow launch, not a broken one.
            string cacheFile = Path.ChangeExtension(fontFile, ".msdf");

            if (VFS.FileExists(cacheFile))
            {
                font.LoadPrewarmed(VFS.ReadAllBytes(cacheFile));
            }

            // Whatever the cache left out is baked here: anything outside ASCII/Latin-1 that the
            // counters and debug overlay draw, so no frame pays for a cold glyph on first tick.
            font.Prewarm(PerFrameChars);

            return font;
        }

        // Tolerated if absent: text falls back to the missing glyph box, which is where it
        // started, rather than the whole UI failing to load over a decorative character.
        private void LoadSymbolFonts()
        {
            foreach (string file in (ReadOnlySpan<string>)
                     [
                         "./data/fonts/NotoSansSymbols-Regular.ttf",
                         "./data/fonts/NotoSansSymbols2-Regular.ttf"
                     ])
            {
                if (VFS.FileExists(file))
                {
                    _symbols.Add(new ShapeFont(VFS.ReadAllBytes(file)));
                }
            }
        }

        public IImage LoadImage(string file)
        {
            return _imageCache.GetOrAdd(file, _ => LoadImageInternal());

            IImage LoadImageInternal()
            {
                using var stream = VFS.OpenRead(file);

                if (Path.GetExtension(file) == ".svg")
                {
                    return new AposShapeSvg(stream);
                }

                if (Path.GetExtension(file) == ".dds")
                {
                    return new TextureImage(DdsReader.LoadFromStream(_graphicsDevice, stream));
                }

                return new TextureImage(TextureLoader.LoadFromStream(_graphicsDevice, stream));
            }
        }

        public IImage LoadSvgImage(string file, Vector3 rgbMultiplier, byte maximumChannel = 255)
        {
            var image = _adjustedSvgImages.GetOrAdd(
                file,
                path =>
                {
                    using var stream = VFS.OpenRead(path);

                    return new AposShapeSvg(stream, rgbMultiplier, maximumChannel);
                }
            );
            image.SetColorAdjustment(rgbMultiplier, maximumChannel);

            return image;
        }

        public IImage LoadImage(ReadOnlyMemory<byte> file)
        {
            if (file.Span is [(byte)'D', (byte)'D', (byte)'S', (byte)' ', ..])
            {
                return new TextureImage(DdsReader.LoadFromStream(_graphicsDevice, file.AsStream()));
            }

            return new TextureImage(TextureLoader.LoadFromStream(_graphicsDevice, file.AsStream()));
        }

        public IImage? WrapTexture(object texture)
            => texture is ITexture owned ? new TextureImage(owned) : null;

        public void SetLinearGradient(int x, int y, int width, int height, Color[] colors, float[]? colorPos)
        {
            if (colors.Length != 2)
            {
                if (colorPos == null)
                {
                    _colorOrig = new Gradient(new Vector2(x, y), colors[0], new Vector2(x + width, y + height), colors[1]);
                    _color = new Gradient(
                        new Vector2(x, y),
                        colors[0] * _alpha,
                        new Vector2(x + width, y + height),
                        colors[1] * _alpha
                    );
                }
                else
                {
                    _colorOrig = new Gradient(
                        new Vector2(x, y),
                        new Vector2(x + width, y + height),
                        new ColorRamp(
                            [
                                (colorPos[0], colors[0]),
                                (colorPos[1], colors[2]),
                            ]
                        )
                    );
                    _color = new Gradient(
                        new Vector2(x, y),
                        new Vector2(x + width, y + height),
                        new ColorRamp(
                            [
                                (colorPos[0], colors[0] * _alpha),
                                (colorPos[1], colors[2] * _alpha),
                            ]
                        )
                    );
                }
            }
            else
            {
                _colorOrig = new Gradient(
                    new Vector2(x, y),
                    new Vector2(x + width, y + height),
                    new ColorRamp(colors.Select((c, i) => (colorPos?[i] ?? (float)i / (colors.Length - 1), c)).ToArray())
                    );
                _color = new Gradient(
                    new Vector2(x, y),
                    new Vector2(x + width, y + height),
                    new ColorRamp(colors.Select((c, i) => (colorPos?[i] ?? (float)i / (colors.Length - 1), c * _alpha)).ToArray())
                    );
            }
        }

        public void SetColor(Color c)
        {
            _colorOrig = c;
            _color = c * _alpha;
        }

        public void DrawImage(IImage image, int x, int y)
        {
            if (image is TextureImage img)
            {
                _sb.Draw(img.Texture, new RectangleF(x, y, img.Width, img.Height));
            }
            else if (image is AposShape shape)
            {
                shape.Draw(_sb, x, y, shape.Width, shape.Height, _alpha);
            }
        }

        public void SetFont(Font font)
        {
            _font = font;
        }

        public IFontMetrics GetFontMetrics()
        {
            return new AposFontMetrics(_fonts[_font.FontFamily], _font.Size);
        }

        public IFontMetrics GetFontMetrics(Font font)
        {
            return new AposFontMetrics(_fonts[font.FontFamily], font.Size);
        }

        public void DrawString(ReadOnlySpan<char> text, int x, int y)
        {
            var f = _fonts[_font.FontFamily];
            _sb.DrawString(f, text, new Vector2(x, y - (f.LineHeight * _font.Size)), _font.Size, _color);
        }

        public void DrawStringAligned(
            ReadOnlySpan<char> text,
            int x,
            int y,
            int areaWidth,
            int areaHeight,
            TextHorizontalAlignment hAlign = TextHorizontalAlignment.Left,
            TextVerticalAlignment vAlign = TextVerticalAlignment.Top
        )
        {
            float xFloat = x;
            float yFloat = y;
            AlignText(text, areaWidth, areaHeight, hAlign, vAlign, ref xFloat, ref yFloat);

            var f = _fonts[_font.FontFamily];
            _sb.DrawString(f, text, new Vector2(xFloat, yFloat - (f.LineHeight * _font.Size)), _font.Size, _color);
        }

        public void DrawStringOutlined(ReadOnlySpan<char> text, int x, int y, Color outline, float outlineWidth)
        {
            var f = _fonts[_font.FontFamily];
            _sb.DrawString(
                f,
                text,
                new Vector2(x, y - (f.LineHeight * _font.Size)),
                _font.Size,
                _color,
                outline * _alpha,
                FittedOutline(outlineWidth)
            );
        }

        /// <summary>
        /// The baked glyph fields reach a sixth of an em past the outline. A wider stroke, with its soft edge,
        /// would fill the glyph's whole quad.
        /// </summary>
        private float FittedOutline(float width) => Math.Clamp(width, 0, MathF.Max(0, _font.Size / 6 - 0.75f));

        public void DrawStringOutlinedAligned(
            ReadOnlySpan<char> text,
            int x,
            int y,
            int areaWidth,
            int areaHeight,
            Color outline,
            float outlineWidth,
            TextHorizontalAlignment hAlign = TextHorizontalAlignment.Left,
            TextVerticalAlignment vAlign = TextVerticalAlignment.Top
        )
        {
            float xFloat = x;
            float yFloat = y;
            AlignText(text, areaWidth, areaHeight, hAlign, vAlign, ref xFloat, ref yFloat);

            var f = _fonts[_font.FontFamily];
            _sb.DrawString(
                f,
                text,
                new Vector2(xFloat, yFloat - (f.LineHeight * _font.Size)),
                _font.Size,
                _color,
                outline * _alpha,
                FittedOutline(outlineWidth)
            );
        }

        private void AlignText(
            ReadOnlySpan<char> text,
            int areaWidth,
            int areaHeight,
            TextHorizontalAlignment hAlign,
            TextVerticalAlignment vAlign,
            ref float x,
            ref float y
        )
        {
            var font = _fonts[_font.FontFamily];

            if (hAlign != TextHorizontalAlignment.Left)
            {
                var sz = font.MeasureString(text, _font.Size);

                if (hAlign == TextHorizontalAlignment.Center)
                {
                    x += areaWidth / 2f;
                    x -= sz.X / 2f;
                }
                else if (hAlign == TextHorizontalAlignment.Right)
                {
                    x += areaWidth;
                    x -= sz.X;
                }
            }

            if (vAlign == TextVerticalAlignment.Center)
            {
                y += areaHeight / 2f;
                y -= (font.LineHeight * _font.Size) / 2.0f;
            }
            else if (vAlign == TextVerticalAlignment.Bottom)
            {
                y += areaHeight;
                y -= (font.LineHeight * _font.Size);
            }
        }

        public void DrawImage(IImage image, int x, int y, int width, int height)
        {
            if (image is TextureImage img)
            {
                _sb.Draw(img.Texture, new RectangleF(x, y, width, height));
            }
            else if (image is AposShape shape)
            {
                shape.Draw(_sb, x, y, width, height, _alpha);
            }
        }

        public void DrawImageTransformed(IImage image, Vector2 origin, Vector2 axisX, Vector2 axisY, Color tint)
        {
            if (image is not TextureImage img)
                return;

            // The caller works in upright image space. Where the backend's textures start at the
            // bottom row (GL), the quad has to be flipped to keep the image that way: V runs the
            // other direction and the quad's corner moves to the far edge.
            var flip = _graphicsDevice.HasBottomLeftFramebufferOrigin;
            var start = flip ? origin + axisY : origin;
            var vAxis = flip ? -axisY : axisY;

            // Maps the unit square's (u, v) to start + u*axisX + v*vAxis: the quad is placed
            // first and translated after, matching the batch's row-vector convention.
            var quad = new Matrix3x2(axisX.X, axisX.Y, vAxis.X, vAxis.Y, 0f, 0f)
                       * Matrix3x2.CreateTranslation(start);
            _sb.Draw(img.Texture, quad, mask: tint * (_alpha.A / 255f));
        }

        public void BeginPath()
        {
            _sb.BeginShapePath();
            _hasCurrentPoint = false;
        }

        public void MoveTo(float x, float y)
        {
            _sb.ShapeMoveTo(new Vector2(x, y));
            _hasCurrentPoint = true;
        }

        public void LineTo(float x, float y)
        {
            _sb.ShapeLineTo(new Vector2(x, y));
            _hasCurrentPoint = true;
        }

        public void BezierTo(float c1x, float c1y, float c2x, float c2y, float x, float y)
        {
            _sb.ShapeCubicTo(new Vector2(c1x, c1y), new Vector2(c2x, c2y), new Vector2(x, y));
            _hasCurrentPoint = true;
        }

        public void ClosePath()
        {
            _sb.ShapeClose();
        }

        public void MarkHole()
        {
            _sb.ShapeMarkHole();
        }

        public void Stroke()
        {
            // The width is already a radius here, and the batch takes a radius too, so this does
            // not go through the halving the shape painter's width overload does.
            _sb.StrokeShapeRadius(_sb.EndShapePath(), _color, _strokeWidth, _join, _cap, aaSize: _aaSize);
            _hasCurrentPoint = false;
        }

        public void Fill()
        {
            _sb.FillShape(_sb.EndShapePath(), _color, _aaSize);
            _hasCurrentPoint = false;
        }

        // Canvas semantics: an arc joins the current point if there is one, otherwise it starts
        // there. IGraphics keeps no current point of its own, so this tracks one, the same way
        // callers of the Ellipse overload that takes a `ref` are expected to.
        public void Arc(float cx, float cy, float arcRadius, float startAngleDeg, float endAngleDeg, bool clockWise)
        {
            if (!_sb.HasOpenShapePath)
                BeginPath();
            float a0 = startAngleDeg * (MathF.PI / 180f);
            float a1 = endAngleDeg * (MathF.PI / 180f);
            var start = new Vector2(cx + arcRadius * MathF.Cos(a0), cy + arcRadius * MathF.Sin(a0));

            // Angles run the way the interface's own corner arcs run them: clockwise is increasing
            // angle, which is the sense a y-down space gives it. Going the other way means going
            // round by the long way.
            float da = a1 - a0;

            if (clockWise)
            {
                while (da < 0f)
                    da += 2f * MathF.PI;
            }
            else
            {
                while (da > 0f)
                    da -= 2f * MathF.PI;
            }

            if (_hasCurrentPoint)
                LineTo(start.X, start.Y);
            else
                MoveTo(start.X, start.Y);

            // Sweep matches the flag directly: positive angles are clockwise in a y-down space,
            // which is SVG's positive sweep. A full turn cannot be told from a zero one by its
            // endpoints alone, so it is split into two half turns, which the endpoint
            // parameterization can express. Each piece gets its own flags, or the half-turn halves
            // would each be handed back the full turn's answer.
            int pieces = MathF.Abs(da) > MathF.Tau - 1e-4f ? 2 : 1;
            float step = da / pieces;

            for (int i = 1; i <= pieces; i++)
            {
                float a = a0 + step * i;
                _sb.ShapeArcTo(
                    new Vector2(cx + arcRadius * MathF.Cos(a), cy + arcRadius * MathF.Sin(a)),
                    arcRadius,
                    arcRadius,
                    0f,
                    MathF.Abs(step) > MathF.PI,
                    clockWise
                );
            }
        }

        public void LineCapButt()
        {
        }

        public void SaveState()
        {
            _savedStates.Push((_clipRect, _clipRounding, _strokeWidth, _aaSize, _cap, _join, _sb.AAStyle));
        }

        public void RestoreState()
        {
            var state = _savedStates.Pop();
            (_clipRect, _clipRounding) = (state.Clip, state.Rounding);
            _strokeWidth = state.Stroke;
            _aaSize = state.Aa;
            _cap = state.Cap;
            _join = state.Join;
            _sb.AAStyle = state.Style;
            _sb.SetClipRect(_clipRect, _clipRounding);
        }

        public void Scissor(float x, float y, float w, float h)
        {
            _clipRect = new RectangleF(x, y, w, h);
            _clipRounding = 0f;
        }

        public void IntersectScissor(float x, float y, float w, float h, float cornerRadius = 0f)
        {
            var requested = new RectangleF(x, y, w, h);
            // Rounding describes the rectangle just asked for. If an outer clip narrows it, the
            // result is that outer rectangle and the radius no longer describes its corners.
            var narrowed = _clipRect is { } outer
                           && (requested.X < outer.X
                               || requested.Y < outer.Y
                               || requested.Right > outer.Right
                               || requested.Bottom > outer.Bottom);
            _clipRect = RectangleF.Intersect(_clipRect ?? new RectangleF(0, 0, float.MaxValue, float.MaxValue), requested);
            _clipRounding = narrowed ? 0f : cornerRadius;
            _sb.SetClipRect(_clipRect, _clipRounding);
        }

        public void ResetScissor()
        {
            _clipRect = null;
            _clipRounding = 0f;
            _sb.SetClipRect(_clipRect);
        }

        public void SetStrokeWidth(float width = 1)
        {
            _strokeWidth = width * 0.5f;
        }

        public void SetExactCoverage(bool exact)
        {
            _sb.AAStyle = exact ? AAStyle.Centered : AAStyle.Outside;
            _aaSize = exact ? 1f : 1.5f;
            // Java2D's default stroke: square caps, mitre joins.
            _cap = exact ? PathCap.Square : PathCap.Round;
            _join = exact ? PathJoin.Miter : PathJoin.Round;
        }

        public void DrawRect(int x1, int y1, int width, int height)
        {
            _sb.DrawRectangle(
                new Vector2(x1, y1),
                new Vector2(width, height),
                Color.Transparent,
                _color,
                _strokeWidth,
                new CornerRadii(),
                aaSize: _aaSize
            );
        }

        public void DrawVariableBorderRect(
            float x,
            float y,
            float width,
            float height,
            float top,
            float right,
            float bottom,
            float left,
            CornerRadius tl,
            CornerRadius tr,
            CornerRadius br,
            CornerRadius bl
        )
        {
            _sb.DrawRectangle(
                new Vector2(x, y),
                new Vector2(width, height),
                Color.Transparent,
                _color,
                _strokeWidth,
                new CornerRadii(
                    (tl.Rx + tl.Ry) / 2,
                    (tr.Rx + tr.Ry) / 2,
                    (br.Rx + br.Ry) / 2,
                    (bl.Rx + bl.Ry) / 2
                )
            );
        }

        public void FillVariableBorderRect(
            float x,
            float y,
            float width,
            float height,
            float top,
            float right,
            float bottom,
            float left,
            CornerRadius tl,
            CornerRadius tr,
            CornerRadius br,
            CornerRadius bl
        )
        {
            _sb.DrawRectangle(
                new Vector2(x, y),
                new Vector2(width, height),
                _color,
                Color.Transparent,
                0,
                new CornerRadii(
                    (tl.Rx + tl.Ry) / 2,
                    (tr.Rx + tr.Ry) / 2,
                    (br.Rx + br.Ry) / 2,
                    (bl.Rx + bl.Ry) / 2
                )
            );
        }

        public void DrawLine(int x1, int y1, int x2, int y2)
        {
            if (_cap == PathCap.Round)
            {
                _sb.DrawLine(new Vector2(x1, y1), new Vector2(x2, y2), _strokeWidth, _color, _color, aaSize: _aaSize);

                return;
            }

            ReadOnlySpan<Vector2> points = [new Vector2(x1, y1), new Vector2(x2, y2)];
            _sb.DrawPath(points, _strokeWidth, _color, _color, 0f, _join, _cap, _cap, aaSize: _aaSize);
        }

        public void DrawRoundedRect(
            int x,
            int y,
            int width,
            int height,
            float radTopLeft,
            float radTopRight,
            float radBottomRight,
            float radBottomLeft
        )
        {
            _sb.DrawRectangle(
                new Vector2(x, y),
                new Vector2(width, height),
                Color.Transparent,
                _color,
                _strokeWidth,
                new CornerRadii(radTopLeft, radTopRight, radBottomRight, radBottomLeft),
                aaSize: _aaSize
            );
        }

        public void FillRoundedRect(
            int x,
            int y,
            int width,
            int height,
            float radTopLeft,
            float radTopRight,
            float radBottomRight,
            float radBottomLeft
        )
        {
            _sb.DrawRectangle(
                new Vector2(x, y),
                new Vector2(width, height),
                _color,
                Color.Transparent,
                0,
                new CornerRadii(radTopLeft, radTopRight, radBottomRight, radBottomLeft),
                aaSize: _aaSize
            );
        }

        public void FillRect(int x, int y, int width, int height)
        {
            _sb.DrawRectangle(
                new Vector2(x, y),
                new Vector2(width, height),
                _color,
                Color.Transparent,
                0,
                new CornerRadii(),
                aaSize: _aaSize
            );
        }

        public void FillOval(int x, int y, int width, int height)
        {
            if (width == 0 || height == 0)
                return;
            _sb.FillEllipse(
                new Vector2(x + width / 2f, y + height / 2f),
                MathF.Abs(width / 2f),
                MathF.Abs(height / 2f),
                _color,
                aaSize: _aaSize
            );
        }

        public void FillTriangles(ReadOnlySpan<Vector2> positions, ReadOnlySpan<Color> colors)
        {
            _sb.FillTriangles(positions, colors, _alpha.A / 255f);
        }

        public void FillPolygon(ReadOnlySpan<int> x, ReadOnlySpan<int> y, int n)
        {
            if (n < 3)
                return;
            BeginPath();
            MoveTo(x[0], y[0]);
            for (var i = 1; i < n; i++)
                LineTo(x[i], y[i]);
            ClosePath();
            Fill();
        }

        public void DrawPolygon(ReadOnlySpan<int> x, ReadOnlySpan<int> y, int n)
        {
            Span<Vector2> points = stackalloc Vector2[n];

            for (var i = 0; i < n; i++)
            {
                points[i] = new Vector2(x[i], y[i]);
            }

            _sb.DrawPath(points, 0, Color.Transparent, _color, _strokeWidth, join: _join, closed: true, aaSize: _aaSize);
        }
    }

#if NFMW_PREVIEW
    public void SetAllVolumes(float vol)
    {
    }
#else
    public void SetAllVolumes(float vol) => SoundEffects.SetVolume(vol);
#endif

    /// <summary>
    /// Layout-independent ("physical") key for the same press - used by the UI's
    /// <c>KeyboardEvent.KeyCode</c>. This used to round-trip through FNA's
    /// <c>Keyboard.GetKeyFromScancodeEXT</c> to translate a logical XNA key into its physical
    /// position; SDL already hands us scancode-derived keys (<c>SdlKeyMap.FromScancode</c>), so the
    /// key arriving here *is* the physical one and there is nothing left to translate.
    /// </summary>
    public Key GetKeyFromScancode(Key key)
    {
        return key;
    }
}

internal abstract class AposShape : IImage
{
    public abstract void Draw(ShapeBatch sb, float x, float y, float width, float height, Color opacity);
    public abstract int Height { get; }
    public abstract int Width { get; }
}

internal class AposShapeSvg : AposShape
{
    private readonly string _markup;
    private ShapeSvg _shape;
    private Vector3 _rgbMultiplier = Vector3.One;
    private byte _maximumChannel = 255;
    private bool _colorDirty;
    private IRenderTarget? _cache;
    private float _contentWidth;
    private float _contentHeight;

    public AposShapeSvg(Stream stream, Vector3? rgbMultiplier = null, byte maximumChannel = 255)
    {
        _markup = SvgStyles.ReadWithInlineStyles(stream);
        _rgbMultiplier = rgbMultiplier ?? Vector3.One;
        _maximumChannel = maximumChannel;
        _shape = new ShapeSvg(
            rgbMultiplier is null ? _markup : SvgColorAdjustment.Apply(_markup, _rgbMultiplier, maximumChannel)
        );
    }

    public void SetColorAdjustment(Vector3 multiplier, byte maximumChannel)
    {
        if (_rgbMultiplier == multiplier && _maximumChannel == maximumChannel)
            return;
        var adjusted = new ShapeSvg(SvgColorAdjustment.Apply(_markup, multiplier, maximumChannel));
        _shape = adjusted;
        _rgbMultiplier = multiplier;
        _maximumChannel = maximumChannel;
        _colorDirty = true;
    }

    public bool NeedsCache(IGraphicsDevice device) => _colorDirty
                                                      || _cache?.ColorTexture is not { } texture
                                                      || texture.Width != Math.Max(1, device.Swapchain.Width)
                                                      || texture.Height != Math.Max(1, device.Swapchain.Height);

    public void Prepare(IGraphicsDevice device, ShapeBatch batch, ICommandBuffer cb)
    {
        var width = Math.Max(1, device.Swapchain.Width);
        var height = Math.Max(1, device.Swapchain.Height);
        _contentWidth = Math.Max(1, Math.Min(width * 0.55f, height * _shape.Width / _shape.Height));
        _contentHeight = _contentWidth * _shape.Height / _shape.Width;

        ReleaseCache();
        _cache = device.CreateRenderTarget(
            new RenderTargetDesc(
                width,
                height,
                TextureFormat.Rgba8,
                HasDepthStencil: false
            )
        );

        try
        {
            cb.SetRenderTarget(_cache);
            cb.SetViewport(new Viewport(0, 0, width, height));
            cb.SetScissorRect(new ScissorRect(0, 0, width, height));
            cb.Clear(ClearOptions.Color, new ColorRgba(0, 0, 0, 0));
            // Flip the cache projection on GL so its texture samples upright.
            var projection = device.HasBottomLeftFramebufferOrigin
                ? Matrix.CreateOrthographicOffCenter(0, width, 0, height, 0, 1)
                : Matrix.CreateOrthographicOffCenter(0, width, height, 0, 0, 1);
            batch.Begin(cb, projection: projection);
            batch.SetClipRect(null);
            batch.DrawSvg(_shape, Vector2.Zero, _contentHeight);
            batch.End();
            _colorDirty = false;
        }
        finally
        {
            cb.SetRenderTarget(null);
            cb.SetViewport(new Viewport(0, 0, device.Swapchain.Width, device.Swapchain.Height));
            cb.SetScissorRect(new ScissorRect(0, 0, device.Swapchain.Width, device.Swapchain.Height));
        }
    }

    public override void Draw(ShapeBatch sb, float x, float y, float width, float height, Color opacity)
    {
        if (_cache != null)
            sb.Draw(
                _cache.ColorTexture,
                new RectangleF(x, y, width, height),
                new RectangleF(0, 0, _contentWidth, _contentHeight),
                Color.White * (opacity.A / 255f)
            );
    }

    public void ReleaseCache()
    {
        _cache?.Dispose();
        _cache = null;
    }

    public override int Height => (int)_shape.Height;
    public override int Width => (int)_shape.Width;
}

internal readonly struct AposFontMetrics(ShapeFont font, float size) : IFontMetrics
{
    public Vector2 MeasureText(ReadOnlySpan<char> text)
    {
        return font.MeasureString(text, size);
    }

    public float LineHeight => font.LineHeight * size;

    public float Ascent => font.Ascent * size;
}

internal sealed class ThumbnailRegion(ITexture texture, int left, int top, int width, int height) : AposShape
{
    public override int Width => width;
    public override int Height => height;

    public override void Draw(ShapeBatch sb, float x, float y, float w, float h, Color opacity)
        => sb.Draw(
            texture,
            new RectangleF(x, y, w, h),
            new RectangleF(left, top, width, height),
            Color.White * (opacity.A / 255f)
        );
}

internal class TextureImage(ITexture texture) : IImage
{
    public ITexture Texture { get; } = texture;
    public int Height => Texture.Height;
    public int Width => Texture.Width;
}
