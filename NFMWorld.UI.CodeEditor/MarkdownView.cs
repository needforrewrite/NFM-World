using Maxine.Extensions.Mathematics;
using NFMWorld.DriverInterface.DriverInterface;
using SxApi = NFMWorld.Reactor.Sx.Sx;

namespace NFMWorld.Reactor.CodeEditing;

/// <summary>Colors and fonts for rendered markdown.</summary>
public sealed record MarkdownStyle(
    Color Foreground,
    Color Link,
    Color CodeBackground,
    FontFamily CodeFont,
    float FontSize);

/// <summary>
/// Renders the small markdown subset used by hover cards, completion docs and signature
/// help: paragraphs, bold, inline code, fenced code blocks and dash lists.
/// </summary>
public sealed class MarkdownView : View
{
    private readonly string _source;
    private readonly MarkdownStyle _style;

    public MarkdownView(string source, MarkdownStyle style)
    {
        _source = source;
        _style = style;
        Styles = SxApi.Styles(
            flexDirection: FlexDirection.Column,
            gapRow: 6,
            minWidth: 0
        );
        IsFocusable = false;
        Build();
    }

    private void Build()
    {
        var lines = _source.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var paragraph = new List<string>();
        var i = 0;

        void FlushParagraph()
        {
            if (paragraph.Count == 0)
                return;
            var text = string.Join(" ", paragraph.Select(line => line.Trim())).Trim();
            paragraph.Clear();

            if (text.Length == 0)
                return;
            AddChild(InlineText(text, null));
        }

        while (i < lines.Length)
        {
            var raw = lines[i];
            var trimmed = raw.TrimStart();

            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                FlushParagraph();
                i++;
                var code = new List<string>();

                while (i < lines.Length && !lines[i].TrimStart().StartsWith("```", StringComparison.Ordinal))
                {
                    code.Add(lines[i]);
                    i++;
                }

                if (i < lines.Length)
                    i++;
                AddChild(CodeBlock(string.Join("\n", code)));

                continue;
            }

            if (trimmed.Length == 0)
            {
                FlushParagraph();
                i++;

                continue;
            }

            if (trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal))
            {
                FlushParagraph();
                var indent = raw.Length - trimmed.Length;
                var depth = indent / 2;
                var item = trimmed[2..];
                var text = InlineText(item, $"{new string(' ', depth * 2)}• ");
                AddChild(text);
                i++;

                continue;
            }

            paragraph.Add(raw);
            i++;
        }

        FlushParagraph();
    }

    private Text CodeBlock(string code)
    {
        var text = new Text
        {
            TextContent = code,
            TextStyles = new TextStyles
            {
                ForegroundColor = _style.Foreground,
                FontFamily = _style.CodeFont,
                FontSize = _style.FontSize,
                BreakType = BreakType.None,
                OverflowBehavior = OverflowBehavior.Stretch,
            },
            Styles = SxApi.Styles(
                paddingTop: 4,
                paddingBottom: 4,
                paddingLeft: 4,
                paddingRight: 4,
                borderRadius: 3,
                backgroundColor: _style.CodeBackground
            ),
        };

        return text;
    }

    private View InlineText(string source, string? prefix)
    {
        var row = new View();
        row.Styles = SxApi.Styles(
            flexDirection: FlexDirection.Row,
            flexWrap: Wrap.Wrap,
            alignItems: Align.FlexStart
        );

        TextStyles plainStyle = new()
        {
            ForegroundColor = _style.Foreground,
            FontSize = _style.FontSize,
            BreakType = BreakType.Word,
            OverflowBehavior = OverflowBehavior.ContinueVertically,
        };

        void AddText(string text, TextStyles styles, Styles? layout = null)
        {
            if (text.Length == 0)
                return;
            // Text layout trims a trailing space, which would glue this to the next span.
            var trimmed = text.TrimEnd(' ');
            var node = new Text
            {
                TextContent = trimmed + new string('\u00A0', text.Length - trimmed.Length), TextStyles = styles
            };
            if (layout is not null)
                node.Styles = layout.Value;
            row.AddChild(node);
        }

        if (!string.IsNullOrEmpty(prefix))
            AddText(prefix, plainStyle);

        var plain = new System.Text.StringBuilder();

        void FlushPlain()
        {
            if (plain.Length == 0)
                return;
            AddText(plain.ToString(), plainStyle);
            plain.Clear();
        }

        for (var i = 0; i < source.Length;)
        {
            if (i + 1 < source.Length && source[i] == '*' && source[i + 1] == '*')
            {
                var end = source.IndexOf("**", i + 2, StringComparison.Ordinal);

                if (end > i + 1)
                {
                    FlushPlain();
                    AddText(source[(i + 2)..end], new TextStyles
                    {
                        ForegroundColor = _style.Foreground,
                        FontStyle = FontStyle.Bold,
                        FontSize = _style.FontSize,
                        BreakType = BreakType.Word,
                        OverflowBehavior = OverflowBehavior.ContinueVertically,
                    });
                    i = end + 2;

                    continue;
                }
            }

            if (source[i] == '`')
            {
                var end = source.IndexOf('`', i + 1);

                if (end > i)
                {
                    FlushPlain();
                    AddText(source[(i + 1)..end], new TextStyles
                    {
                        ForegroundColor = _style.Foreground,
                        FontFamily = _style.CodeFont,
                        FontSize = _style.FontSize,
                        BreakType = BreakType.None,
                        OverflowBehavior = OverflowBehavior.Stretch,
                    }, SxApi.Styles(backgroundColor: _style.CodeBackground));
                    i = end + 1;

                    continue;
                }
            }

            plain.Append(source[i]);
            i++;
        }

        FlushPlain();

        return row;
    }
}
