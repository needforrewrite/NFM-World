using System.Collections.Concurrent;
using System.Numerics;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Graphics;
using NFMWorld.Util;
using StbImageSharp;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using SignalsDotnet;

namespace NFMWorld.UI.Components;

internal readonly record struct EmojiImageState(IImage? Image, bool Missing);

internal sealed class EmojiImageEntry
{
    public Signal<EmojiImageState> State { get; } = new(new EmojiImageState(null, false));

    public bool Started;
}

internal sealed class AnimatedImage(IImage[] frames, int[] delaysMs, int width, int height) : IAnimatedImage
{
    public IReadOnlyList<IImage> Frames => frames;
    public IReadOnlyList<int> DelaysMs => delaysMs;
    public int Width => width;
    public int Height => height;
}

/// Twemoji artwork for chat emoji, fetched on demand from the pinned jsDelivr copy of
/// jdecked/twemoji (the URL scheme twemoji.js itself uses) and cached per grapheme for
/// the session. A grapheme with no published asset (404 on every spelling) stays text.
internal static class EmojiImages
{
    private const string BaseUrl = "https://cdn.jsdelivr.net/gh/jdecked/twemoji@17.0.3/assets/72x72/";

    private static readonly ConcurrentDictionary<string, EmojiImageEntry> Entries = new();
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static readonly SemaphoreSlim Gate = new(4);

    internal static Func<string, Task<byte[]?>> FetcherOverride;

    /// Raised on the game thread after an entry settles (loaded or missing), so text
    /// inputs showing a reserved placeholder can swap in the image or the glyphs.
    public static event Action? Loaded;

    public static EmojiImageEntry Get(string grapheme)
    {
        lock (Entries)
        {
            if (!Entries.TryGetValue(grapheme, out var entry))
                Entries[grapheme] = entry = new EmojiImageEntry();

            if (!entry.Started)
            {
                entry.Started = true;
                _ = LoadAsync(grapheme, entry);
            }

            return entry;
        }
    }

    private static async Task LoadAsync(string grapheme, EmojiImageEntry entry)
    {
        try
        {
            await Gate.WaitAsync().ConfigureAwait(false);

            try
            {
                foreach (var key in EmojiSegmenter.Keys(grapheme))
                {
                    var bytes = await FetchAsync(key).ConfigureAwait(false);

                    if (bytes is null)
                        continue;

                    await LoadingWork.NextFrame;
                    IImage? image;

                    try
                    {
                        image = DecodeStatic(bytes);

                        if (image is null)
                            continue;
                    }
                    catch (Exception)
                    {
                        continue;
                    }

                    entry.State.Value = new EmojiImageState(image, false);
                    Loaded?.Invoke();

                    return;
                }
            }
            finally
            {
                Gate.Release();
            }
        }
        catch (Exception)
        {
        }

        await LoadingWork.NextFrame;
        entry.State.Value = new EmojiImageState(null, true);
        Loaded?.Invoke();
    }

    private static async Task<byte[]?> FetchAsync(string key)
    {
        if (FetcherOverride is { } fetch)
            return await fetch(key);

        try
        {
            using var response = await Http.GetAsync(BaseUrl + key + ".png").ConfigureAwait(false);

            return response.IsSuccessStatusCode
                ? await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false)
                : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            return null;
        }
    }

    private static readonly ConcurrentDictionary<string, EmojiImageEntry> SmilieEntries = new();

    public static EmojiImageEntry GetSmilie(string code)
    {
        lock (SmilieEntries)
        {
            if (!SmilieEntries.TryGetValue(code, out var entry))
                SmilieEntries[code] = entry = new EmojiImageEntry();

            if (!entry.Started)
            {
                entry.Started = true;
                _ = LoadSmilieAsync(code, entry);
            }

            return entry;
        }
    }

    private static async Task LoadSmilieAsync(string code, EmojiImageEntry entry)
    {
        try
        {
            await Gate.WaitAsync().ConfigureAwait(false);

            try
            {
                var file = SmilieData.CodeToFile[code];
                var bytes = await NFMWorldLibrary.TheVFS.VFS.ReadAllBytesAsync("data/images/smilies/" + file);
                await LoadingWork.NextFrame;
                var image = file.EndsWith(".gif", StringComparison.OrdinalIgnoreCase)
                    ? DecodeGif(bytes)
                    : DecodeStatic(bytes);

                if (image is not null)
                {
                    entry.State.Value = new EmojiImageState(image, false);
                    Loaded?.Invoke();

                    return;
                }
            }
            finally
            {
                Gate.Release();
            }
        }
        catch (Exception)
        {
        }

        await LoadingWork.NextFrame;
        entry.State.Value = new EmojiImageState(null, true);
        Loaded?.Invoke();
    }

    private static IImage? DecodeStatic(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        var result = ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
        Premultiply(result.Data);

        return CreateTextureImage(result.Data, result.Width, result.Height);
    }

    private static IImage? DecodeGif(byte[] bytes)
    {
        if (!GifDecoder.TryDecode(bytes, out var width, out var height, out var frames) || frames.Count == 0)
            return DecodeStatic(bytes);

        var images = new IImage[frames.Count];
        var delays = new int[frames.Count];

        for (var i = 0; i < frames.Count; i++)
        {
            Premultiply(frames[i].Rgba);
            images[i] = CreateTextureImage(frames[i].Rgba, width, height);
            delays[i] = frames[i].DelayMs;
        }

        return frames.Count == 1 ? images[0] : new AnimatedImage(images, delays, width, height);
    }

    private static TextureImage CreateTextureImage(byte[] rgba, int width, int height)
        => new(GameSparker.GraphicsDevice.CreateTexture(new TextureDesc(width, height, TextureFormat.Rgba8), rgba));

    /// The 2D batch blends premultiplied but stb/GIF give straight alpha: a transparent
    /// pixel's RGB (twemoji's palette index 0 is green) would add straight into the
    /// framebuffer as a visible background. Premultiply so transparent stays transparent.
    internal static void Premultiply(byte[] rgba)
    {
        for (var i = 0; i < rgba.Length; i += 4)
        {
            var a = rgba[i + 3];

            if (a == 0)
            {
                rgba[i] = 0;
                rgba[i + 1] = 0;
                rgba[i + 2] = 0;
            }
            else if (a < 255)
            {
                rgba[i] = (byte)(rgba[i] * a / 255);
                rgba[i + 1] = (byte)(rgba[i + 1] * a / 255);
                rgba[i + 2] = (byte)(rgba[i + 2] * a / 255);
            }
        }
    }
}

/// Renders a chat string with emoji as inline Twemoji images. Plain text keeps the
/// single wrapping Sx.Text it had before; once a string contains an emoji it becomes a
/// wrapping row of word tokens and emoji images, because Text can only draw glyphs.
internal static class EmojiText
{
    public static Node Build(string text, Func<TextStyles> style, Func<Styles>? layout = null)
    {
        var segments = EmojiSegmenter.Segment(text);

        if (!segments.Any(s => s.IsEmoji))
            return Sx.Text(style: style, layout: layout, text: () => text);

        var children = new List<object?>();

        foreach (var segment in segments)
        {
            if (segment.IsEmoji)
            {
                children.Add(EmojiNode(segment, style));

                continue;
            }

            foreach (var token in WordTokens(segment.Text))
            {
                if (token == "\n")
                {
                    children.Add(Sx.View(style: () => Sx.Styles(width: 100.Percent(), height: 0, flexShrink: 0)));
                }
                else
                {
                    var captured = token;
                    // The text layout trims a token's trailing space, so a word that was
                    // followed by one gets the space back as a margin instead. Tokens may
                    // shrink below their natural width and then character-wrap inside
                    // themselves, so a space-free long word cannot overflow the row.
                    children.Add(
                        Sx.Text(
                            style: () => style().Over(
                                Sx.TextStyles(
                                    breakType: BreakType.Character,
                                    overflowBehavior: OverflowBehavior.ContinueVertically
                                )
                            ),
                            layout: () => Sx.Styles(
                                flexShrink: 1,
                                minWidth: 0,
                                marginRight: captured.EndsWith(' ') ? (style().FontSize ?? 12) * 0.3f : 0
                            ),
                            text: () => captured
                        )
                    );
                }
            }
        }

        return Sx.View(
            style: () => Sx.Styles(
                flexDirection: FlexDirection.Row,
                flexWrap: Wrap.Wrap,
                alignItems: Align.Center,
                flexShrink: 0
            )
                .Over(layout?.Invoke() ?? new Styles()),
            children: children.ToArray()
        );
    }

    private static IEnumerable<string> WordTokens(string text)
    {
        var start = 0;

        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                if (i > start)
                    yield return text[start..i];

                yield return "\n";
                start = i + 1;
            }
            else if (text[i] == ' ')
            {
                yield return text[start..(i + 1)];
                start = i + 1;
            }
        }

        if (start < text.Length)
            yield return text[start..];
    }

    private static Node EmojiNode(EmojiSegment segment, Func<TextStyles> style)
        => Sx.View(
            children: (Func<object?>)(() =>
            {
                var entry = segment.IsSmilie ? EmojiImages.GetSmilie(segment.Text) : EmojiImages.Get(segment.Text);
                var state = entry.State.Value;
                var size = EmojiSize(state.Image, style().FontSize ?? 12);

                if (state.Image is { } image)
                {
                    return new NFMWorld.DriverInterface.UI.Image
                {
                    ImageData = image,
                    Styles = Sx.Styles(width: size.X, height: size.Y, flexShrink: 0)
                };
                }

                if (state.Missing)
                    return Sx.Text(style: style, text: () => segment.Text);

                return Sx.View(style: () => Sx.Styles(width: size.X, height: size.Y, flexShrink: 0));
            })
        );

    private static Vector2 EmojiSize(IImage? image, float em)
    {
        var height = em * 1.25f;

        if (image is null || image.Height == 0)
            return new Vector2(height, height);

        var width = Math.Clamp(height * image.Width / image.Height, em * 0.5f, em * 3f);

        return new Vector2(width, height);
    }

    public static IReadOnlyList<InlineImageSegment> InputSegments(string text, float fontSize)
    {
        var segments = new List<InlineImageSegment>();
        var run = new System.Text.StringBuilder();

        void Flush()
        {
            if (run.Length > 0)
            {
                segments.Add(new InlineImageSegment(run.ToString(), null, default));
                run.Clear();
            }
        }

        foreach (var segment in EmojiSegmenter.Segment(text))
        {
            if (!segment.IsEmoji)
            {
                run.Append(segment.Text);

                continue;
            }

            var entry = segment.IsSmilie ? EmojiImages.GetSmilie(segment.Text) : EmojiImages.Get(segment.Text);
            var state = entry.State.Value;

            if (state.Missing)
            {
                run.Append(segment.Text);

                continue;
            }

            Flush();
            segments.Add(new InlineImageSegment(segment.Text, state.Image, EmojiSize(state.Image, fontSize)));
        }

        Flush();

        return segments;
    }

    public static void AttachToInput(TextInput input, Func<float> fontSize)
    {
        input.InlineImageSegments = text => InputSegments(text, fontSize());
        var weak = new WeakReference<TextInput>(input);
        // Not unsubscribed: the handler holds only the weak reference, so a disposed
        // input neither stays alive nor gets refreshed.
        EmojiImages.Loaded += () =>
        {
            if (weak.TryGetTarget(out var target))
                target.RefreshInlineImages();
        };
    }
}
