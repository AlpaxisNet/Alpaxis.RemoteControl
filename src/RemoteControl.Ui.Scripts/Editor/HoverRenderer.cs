using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Highlighting;
using RemoteControl.Scripting;
using RemoteControl.Ui.Common;

namespace RemoteControl.Ui.Scripts;

/// <summary>
/// The colours and fonts of a hover, taken from the editor's syntax theme: what the editor draws its text with, so every theme
/// (dark or light, synchronised with the user interface or not) keeps its contrast. Built on the UI thread.
/// </summary>
internal sealed class HoverStyle
{
    private HoverStyle(SyntaxTheme theme, IHighlightingDefinition? highlighting, FontFamily codeFont, double codeSize)
    {
        Theme = theme;
        Highlighting = highlighting;
        CodeFont = codeFont;
        CodeSize = codeSize;
        Background = Solid(theme.Background);
        Foreground = Solid(theme.Foreground);
        Dim = theme.LineNumbersForeground is { } numbers && numbers != theme.Background
            ? Solid(numbers)
            : new SolidColorBrush(Color.FromArgb(150, theme.Foreground.R, theme.Foreground.G, theme.Foreground.B));
        Well = new SolidColorBrush(Mix(theme.Background, theme.Foreground, 0.06));
        Chip = new SolidColorBrush(Mix(theme.Background, theme.Foreground, 0.12));
        bool colours = highlighting is not null;
        Function = colours ? Of(theme, "Function") : Foreground;
        Parameter = colours ? Of(theme, "Others5") : Foreground;
        Type = colours ? Of(theme, "DataType") : Foreground;
        Keyword = colours ? Of(theme, "Keyword") : Foreground;
        Constant = colours ? Of(theme, "Decimal") : Foreground;
        Punctuation = colours ? Of(theme, "Others4") : Dim;
    }

    /// <summary>The syntax theme the colours come from.</summary>
    public SyntaxTheme Theme { get; }

    /// <summary>The GS2 highlighting of the editor (coloured with <see cref="Theme"/>), or null when highlighting is off.</summary>
    public IHighlightingDefinition? Highlighting { get; }

    /// <summary>The editor's font, for signatures and code.</summary>
    public FontFamily CodeFont { get; }

    /// <summary>The size of code text.</summary>
    public double CodeSize { get; }

    /// <summary>The editor background: the hover's background.</summary>
    public IBrush Background { get; }

    /// <summary>The editor text colour: descriptions.</summary>
    public IBrush Foreground { get; }

    /// <summary>The line-number colour: labels, the kind line, notes.</summary>
    public IBrush Dim { get; }

    /// <summary>A shade of the background for code blocks.</summary>
    public IBrush Well { get; }

    /// <summary>A stronger shade of the background for the kind badge.</summary>
    public IBrush Chip { get; }

    /// <summary>Function names.</summary>
    public IBrush Function { get; }

    /// <summary>Parameter names (the colour of <c>this</c>, <c>temp</c> and the other variable scopes).</summary>
    public IBrush Parameter { get; }

    /// <summary>Types.</summary>
    public IBrush Type { get; }

    /// <summary>Scopes such as GLOBAL.</summary>
    public IBrush Keyword { get; }

    /// <summary>Members of an enum.</summary>
    public IBrush Constant { get; }

    /// <summary>Brackets and commas of a signature.</summary>
    public IBrush Punctuation { get; }

    /// <summary>The style of a theme.</summary>
    /// <param name="theme">The syntax theme.</param>
    /// <param name="highlighting">The GS2 highlighting, or null when highlighting is off.</param>
    /// <param name="codeFont">The editor font.</param>
    /// <param name="editorSize">The editor font size; code in a hover is kept between 10 and 14.</param>
    /// <returns>The style.</returns>
    public static HoverStyle From(SyntaxTheme theme, IHighlightingDefinition? highlighting, FontFamily? codeFont, double editorSize) =>
        new(theme ?? SyntaxThemeLoader.Classic, highlighting, codeFont ?? FontFamily.Default, double.IsFinite(editorSize) ? Math.Clamp(editorSize, 10, 14) : 12);

    private static IBrush Solid(ThemeColor color) => new SolidColorBrush(EditorTheme.ToColor(color));

    private static IBrush Of(SyntaxTheme theme, string name) =>
        theme.Colors.TryGetValue(name, out SyntaxStyle? style) ? Solid(style.Foreground) : Solid(theme.Foreground);

    private static Color Mix(ThemeColor from, ThemeColor to, double amount) => Color.FromRgb(
        (byte)Math.Round(from.R + (to.R - from.R) * amount),
        (byte)Math.Round(from.G + (to.G - from.G) * amount),
        (byte)Math.Round(from.B + (to.B - from.B) * amount));
}

/// <summary>
/// Draws a hover like the hovers of VS Code, in the editor's colours: the signature as coloured code, the kind as a badge, a
/// rule, then the description with its labels dimmed, parameter names and types coloured, and the example as highlighted code
/// (the editor's own GS2 highlighting). Diagnostics come first in their severity colour. The text is never changed: the lines
/// read, joined with line feeds, exactly as the blocks of the hover (<see cref="PlainText"/>). Descriptions and code wrap at the
/// width of the hover (a hover cannot be scrolled: it closes when the pointer moves), so no part of an example is hidden. Used on the UI thread; it never throws on odd text.
/// </summary>
internal sealed class HoverRenderer
{
    /// <summary>The most characters drawn of one block; a longer block is cut and ends with an ellipsis.</summary>
    internal const int MaxBlockLength = 4000;

    /// <summary>The most lines drawn of one block.</summary>
    internal const int MaxBlockLines = 200;

    /// <summary>The width descriptions wrap at.</summary>
    internal const double TextWidth = 460;

    private const string DiagnosticPrefix = "Script analysis — ";

    private static readonly string[] Labels = ["Parameters", "Returns", "Type", "Members", "Example", "Value", "Values"];

    private static readonly string[] Tags = ["See", "Since", "Deprecated", "Throws", "Note", "Author", "Version", "Todo", "Default"];

    private static readonly string[] MetaPrefixes =
    [
        "Member of enum", "Variable of ", "Dynamic variable of ", "Parameter of ", "Object type of the server", "Scope of variables",
        "Word of the language", "Class of the server",
    ];

    private readonly Border _root;
    private readonly StackPanel _panel;
    private readonly List<TextBlock> _lines = [];
    private HoverContent? _content;
    private HoverStyle? _style;

    /// <summary>Creates an empty hover.</summary>
    public HoverRenderer()
    {
        _panel = new StackPanel { Name = "HoverPanel", MaxWidth = TextWidth + 20 };
        _root = new Border { Name = "HoverText", Child = _panel, CornerRadius = new CornerRadius(3), ClipToBounds = true };
    }

    /// <summary>The control to put in the popup.</summary>
    public Control Root => _root;

    /// <summary>The lines drawn, in order (tests read their runs).</summary>
    public IReadOnlyList<TextBlock> Lines => _lines;

    /// <summary>The style in use, or null before the first <see cref="Render"/>.</summary>
    public HoverStyle? Style => _style;

    /// <summary>The text of the lines joined with line feeds: the blocks of the hover, one after the other.</summary>
    public string PlainText => string.Join("\n", _lines.Select(TextOf));

    /// <summary>Draws a hover.</summary>
    /// <param name="content">What the hover says.</param>
    /// <param name="style">The colours and fonts.</param>
    public void Render(HoverContent content, HoverStyle style)
    {
        _content = content;
        _style = style;
        Build();
    }

    /// <summary>Draws the last hover again in another style (a theme change while it is open).</summary>
    /// <param name="style">The new style.</param>
    public void Restyle(HoverStyle style)
    {
        _style = style;
        if (_content is not null) Build();
    }

    /// <summary>The text of a line as it reads: its runs and line breaks, and the text of a badge inside it.</summary>
    /// <param name="block">The line.</param>
    /// <returns>The text.</returns>
    internal static string TextOf(TextBlock block)
    {
        if (block.Inlines is null || block.Inlines.Count == 0) return block.Text ?? string.Empty;
        var builder = new System.Text.StringBuilder();
        Append(builder, block.Inlines);
        return builder.ToString();
    }

    private static void Append(System.Text.StringBuilder builder, InlineCollection inlines)
    {
        foreach (Inline inline in inlines)
        {
            switch (inline)
            {
                case Run run: builder.Append(run.Text); break;
                case LineBreak: builder.Append('\n'); break;
                case Span span: Append(builder, span.Inlines); break;
                case InlineUIContainer { Child: Border { Child: TextBlock inner } }: builder.Append(TextOf(inner)); break;
            }
        }
    }

    private void Build()
    {
        _panel.Children.Clear();
        _lines.Clear();
        HoverStyle style = _style!;
        _root.Background = style.Background;
        TextElement.SetForeground(_root, style.Foreground);
        IReadOnlyList<HoverBlock> blocks = _content?.Blocks ?? [];
        StackPanel? header = null;
        StackPanel? body = null;
        bool kindPending = false;
        for (int index = 0; index < blocks.Count; index++)
        {
            HoverBlock? block = blocks[index];
            bool bold = block?.Bold == true;
            string[] lines = Split(block?.Text);
            if (bold && lines.All(line => line.StartsWith(DiagnosticPrefix, StringComparison.Ordinal)))
            {
                // The diagnostics at the place, above everything else.
                var section = Section(new Thickness(8, 5, 8, 5));
                foreach (string line in lines) section.Children.Add(Add(DiagnosticLine(line, style)));
                _panel.Children.Add(Framed(section, rule: index + 1 < blocks.Count));
                continue;
            }

            if (bold && header is null)
            {
                // The signature, and below it the kind line of the next block.
                header = Section(new Thickness(8, 6, 8, 5));
                foreach (string line in lines) header.Children.Add(Add(SignatureLine(line, style)));
                _panel.Children.Add(header);
                kindPending = true;
                continue;
            }

            if (body is null)
            {
                if (header is not null && kindPending && !bold && lines.Length > 0 && IsMeta(lines[0], _content?.Definition))
                {
                    header.Children.Add(Add(MetaLine(lines[0], style)));
                    lines = lines[1..];
                }

                if (header is not null && (lines.Length > 0 || index + 1 < blocks.Count)) _panel.Children.Add(Rule());
                body = Section(new Thickness(8, 5, 8, 7));
                _panel.Children.Add(body);
            }

            kindPending = false;
            AddBody(body, lines, bold, header is not null, style);
        }

        if (_panel.Children.Count > 0 && _panel.Children[^1] is StackPanel { Children.Count: 0 } empty)
        {
            _panel.Children.Remove(empty);
            if (_panel.Children.Count > 0 && _panel.Children[^1] is Border { Name: "HoverRule" } rule) _panel.Children.Remove(rule);
        }
    }

    private void AddBody(StackPanel body, string[] lines, bool bold, bool headerSeen, HoverStyle style)
    {
        bool example = false;
        StackPanel? code = null;
        for (int index = 0; index < lines.Length; index++)
        {
            string line = lines[index];
            if (example && !IsTagLine(line))
            {
                // The lines after "Example:" are code, in a box of their own made at the first of them.
                if (code is null)
                {
                    code = new StackPanel();
                    body.Children.Add(Well(code, style));
                }

                code.Children.Add(Add(CodeLine(line, style)));
                continue;
            }

            example = false;
            code = null;
            if (bold)
            {
                body.Children.Add(Add(SignatureLine(line, style)));
                continue;
            }

            if (Label(line) is { } label)
            {
                body.Children.Add(Add(LabelLine(line, label, style)));
                if (label.Name == "Example")
                {
                    example = true;
                }
                else if (label.Name == "Parameters" && label.Tail.Length == 0)
                {
                    while (index + 1 < lines.Length && lines[index + 1].StartsWith("  ", StringComparison.Ordinal))
                    {
                        body.Children.Add(Add(ParameterEntry(lines[++index], style)));
                    }
                }

                continue;
            }

            body.Children.Add(Add(headerSeen ? TextLine(line, style) : NoteLine(line, style)));
        }
    }

    private TextBlock Add(TextBlock line)
    {
        _lines.Add(line);
        return line;
    }

    // ---- lines --------------------------------------------------------------------------------------------------------------

    private static TextBlock DiagnosticLine(string line, HoverStyle style)
    {
        var block = Prose(style);
        string rest = line[DiagnosticPrefix.Length..];
        int colon = rest.IndexOf(':', StringComparison.Ordinal);
        string severity = colon > 0 ? rest[..(colon + 1)] : string.Empty;
        IBrush brush = severity switch
        {
            "Error:" => new SolidColorBrush(DiagnosticsRenderer.ErrorColor),
            "Warning:" => new SolidColorBrush(DiagnosticsRenderer.WarningColor),
            _ => new SolidColorBrush(DiagnosticsRenderer.InfoColor),
        };
        block.Inlines!.Add(new Run(DiagnosticPrefix) { Foreground = style.Dim });
        if (severity.Length > 0) block.Inlines.Add(new Run(severity) { Foreground = brush, FontWeight = FontWeight.Bold });
        block.Inlines.Add(new Run(rest[severity.Length..]));
        return block;
    }

    // The signature: the editor's highlighting, then the called name as a function, the names inside its brackets as parameters
    // and a word before a parameter name as its type.
    private static TextBlock SignatureLine(string line, HoverStyle style)
    {
        var block = Code(style);
        block.FontWeight = FontWeight.SemiBold;
        block.TextWrapping = TextWrapping.Wrap;
        AddSignature(block.Inlines!, line, style);
        return block;
    }

    private static void AddSignature(InlineCollection inlines, string line, HoverStyle style)
    {
        var brushes = new IBrush?[line.Length];
        var weights = new FontWeight?[line.Length];
        var italics = new FontStyle?[line.Length];
        if (style.Highlighting is not null)
        {
            Highlight(line, style.Highlighting, brushes, weights, italics);
            ColourSignature(line, style, brushes);
        }

        Emit(inlines, line, brushes, weights, italics);
    }

    // ---- the signature hint -------------------------------------------------------------------------------------------------

    private enum HintPart
    {
        Head,
        Parameters,
        Returns,
        Example,
        Text,
    }

    /// <summary>
    /// The signature hint in the colours of the hover: the signature as coloured code, the kind dimmed, the parameters in the
    /// parameter colour (the active one stays bold and underlined), the labels dimmed, the type returned and the example coloured.
    /// The runs and line breaks read exactly as the parts (each part split at its line feeds, empty pieces left out).
    /// </summary>
    /// <param name="parts">The parts of the hint.</param>
    /// <param name="style">The colours and fonts.</param>
    /// <returns>The inlines of the hint.</returns>
    internal static InlineCollection SignatureInlines(IReadOnlyList<SignaturePart> parts, HoverStyle style)
    {
        var inlines = new InlineCollection();
        HintPart state = HintPart.Head;
        for (int index = 0; index < parts.Count; index++)
        {
            SignaturePart part = parts[index];
            string text = part.Text ?? string.Empty;
            if (index == 0 && part.Bold && !text.Contains('\n', StringComparison.Ordinal))
            {
                int before = inlines.Count;
                AddSignature(inlines, text, style);
                for (int added = before; added < inlines.Count; added++)
                {
                    if (inlines[added] is not Run run) continue;
                    run.FontFamily = style.CodeFont;
                    run.FontWeight = FontWeight.SemiBold;
                }

                continue;
            }

            if (part.Bold && !part.Underline && text is "Returns:" or "Example:")
            {
                inlines.Add(new Run(text) { Foreground = style.Dim, FontWeight = FontWeight.Bold });
                state = text == "Returns:" ? HintPart.Returns : HintPart.Example;
                continue;
            }

            if (state == HintPart.Head && text == "\n")
            {
                inlines.Add(new LineBreak());
                state = HintPart.Parameters;
                continue;
            }

            if (state == HintPart.Parameters && !text.StartsWith('\n'))
            {
                if (text == ", ")
                {
                    inlines.Add(new Run(text) { Foreground = style.Dim });
                    continue;
                }

                AddPieces(inlines, text, piece => Styled(new Run(piece) { Foreground = style.Parameter, FontFamily = style.CodeFont }, part));
                continue;
            }

            HintPart current = state;
            if (state == HintPart.Parameters || (state == HintPart.Head && text.StartsWith('\n'))) state = HintPart.Text;
            switch (current)
            {
                case HintPart.Head when part.Italic:
                    AddPieces(inlines, text, piece => Styled(new Run(piece) { Foreground = style.Dim }, part));
                    break;
                case HintPart.Returns when IsTypeText(text):
                    AddPieces(inlines, text, piece =>
                    {
                        var span = new Span();
                        int lead = piece.Length - piece.TrimStart().Length;
                        if (lead > 0) span.Inlines.Add(new Run(piece[..lead]));
                        span.Inlines.Add(TypeRun(piece[lead..], style));
                        return span;
                    });
                    state = HintPart.Text;
                    break;
                case HintPart.Example:
                    AddPieces(inlines, text, piece =>
                    {
                        var span = new Span();
                        AddCode(span.Inlines, piece, style);
                        return span;
                    });
                    state = HintPart.Text;
                    break;
                default:
                    AddPieces(inlines, text, piece => Styled(new Run(piece), part));
                    if (current == HintPart.Returns) state = HintPart.Text;
                    break;
            }
        }

        return inlines;
    }

    // A part split at its line feeds, as the hint always split it: a line break before every piece but the first, no empty run.
    private static void AddPieces(InlineCollection inlines, string text, Func<string, Inline> make)
    {
        string[] pieces = text.Split('\n');
        for (int index = 0; index < pieces.Length; index++)
        {
            if (index > 0) inlines.Add(new LineBreak());
            if (pieces[index].Length > 0) inlines.Add(make(pieces[index]));
        }
    }

    private static Run Styled(Run run, SignaturePart part)
    {
        if (part.Bold) run.FontWeight = FontWeight.Bold;
        if (part.Italic) run.FontStyle = FontStyle.Italic;
        if (part.Underline) run.TextDecorations = TextDecorations.Underline;
        return run;
    }

    private static void ColourSignature(string line, HoverStyle style, IBrush?[] brushes)
    {
        int open = line.IndexOf('(', StringComparison.Ordinal);
        if (open < 0)
        {
            // A name without brackets (a variable, a property, an enum member): the last word is the name.
            int end = line.Length;
            int equals = line.IndexOf(" = ", StringComparison.Ordinal);
            if (equals >= 0) end = equals;
            int start = end;
            while (start > 0 && IsWord(line[start - 1])) start--;
            if (start < end && brushes[start] is null)
            {
                bool type = start >= 1 && (line[..start].TrimEnd().EndsWith("class", StringComparison.Ordinal) || line[..start].TrimEnd().EndsWith("enum", StringComparison.Ordinal));
                Fill(brushes, start, end, type ? style.Type : style.Parameter);
            }

            return;
        }

        int nameEnd = open;
        while (nameEnd > 0 && line[nameEnd - 1] == ' ') nameEnd--;
        int nameStart = nameEnd;
        while (nameStart > 0 && IsWord(line[nameStart - 1])) nameStart--;
        Fill(brushes, nameStart, nameEnd, style.Function);
        int close = line.LastIndexOf(')');
        if (close < open) close = line.Length;
        int segment = open + 1;
        for (int index = open + 1; index <= close; index++)
        {
            if (index < close && line[index] != ',') continue;
            ColourParameter(line, segment, index, style, brushes);
            segment = index + 1;
        }

        for (int index = 0; index < line.Length; index++)
        {
            if (line[index] is '(' or ')' or ',' && (index == open || index == close || (index > open && index < close))) brushes[index] = style.Punctuation;
        }
    }

    // One parameter between commas: its last word is the name, a word before it is a type ("string name", "name: type" the other way).
    private static void ColourParameter(string line, int start, int end, HoverStyle style, IBrush?[] brushes)
    {
        var words = new List<(int Start, int End)>();
        int index = start;
        while (index < end)
        {
            if (!IsWord(line[index]))
            {
                index++;
                continue;
            }

            int wordStart = index;
            while (index < end && IsWord(line[index])) index++;
            words.Add((wordStart, index));
        }

        if (words.Count == 0) return;
        int colon = line.IndexOf(':', start, end - start);
        int nameIndex = colon >= 0 ? words.FindLastIndex(word => word.End <= colon) : words.Count - 1;
        if (nameIndex < 0) nameIndex = words.Count - 1;
        for (int word = 0; word < words.Count; word++)
        {
            (int wordStart, int wordEnd) = words[word];
            if (brushes[wordStart] is not null && brushes[wordStart] != style.Function) continue;
            Fill(brushes, wordStart, wordEnd, word == nameIndex ? style.Parameter : style.Type);
        }
    }

    // The kind and where it comes from: the first part as a badge, the scope (GLOBAL, Server side ...) after it.
    private static TextBlock MetaLine(string line, HoverStyle style)
    {
        var block = Prose(style);
        int split = line.IndexOf("  ", StringComparison.Ordinal);
        string separator = "  ";
        if (split < 0)
        {
            split = line.IndexOf(" · ", StringComparison.Ordinal);
            separator = " · ";
        }

        if (split <= 0)
        {
            block.Inlines!.Add(new Run(line) { Foreground = style.Dim, FontStyle = FontStyle.Italic });
            return block;
        }

        block.Inlines!.Add(Badge(line[..split], style));
        string rest = line[split..];
        if (separator == "  ")
        {
            block.Inlines.Add(new Run(separator) { Foreground = style.Dim });
            block.Inlines.Add(new Run(rest[separator.Length..]) { Foreground = style.Keyword, FontWeight = FontWeight.SemiBold });
            return block;
        }

        foreach (string part in rest.Split(" · "))
        {
            if (part.Length == 0 && block.Inlines.Count == 1) continue;
            block.Inlines.Add(new Run(" · ") { Foreground = style.Dim });
            block.Inlines.Add(new Run(part) { Foreground = style.Dim });
        }

        return block;
    }

    private static InlineUIContainer Badge(string text, HoverStyle style) => new()
    {
        BaselineAlignment = BaselineAlignment.Center,
        Child = new Border
        {
            Name = "HoverBadge",
            Background = style.Chip,
            BorderBrush = style.Dim,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(2),
            Padding = new Thickness(4, 0, 4, 1),
            Child = new TextBlock { Text = text, Foreground = style.Foreground, FontSize = 10.5 },
        },
    };

    // "Parameters: a, b", "Returns: bool", "Returns (type): text", "Type: player", "Members: A, B", "Example:" ...
    private static TextBlock LabelLine(string line, (string Name, int Length, string Tail) label, HoverStyle style)
    {
        var block = Prose(style);
        string head = line[..label.Length];
        int paren = head.IndexOf('(', StringComparison.Ordinal);
        if (paren > 0 && head.EndsWith("):", StringComparison.Ordinal))
        {
            // "Returns (bool):": the type inside the brackets.
            block.Inlines!.Add(new Run(head[..paren]) { Foreground = style.Dim, FontWeight = FontWeight.Bold });
            block.Inlines.Add(new Run("(") { Foreground = style.Dim });
            block.Inlines.Add(TypeRun(head[(paren + 1)..^2], style));
            block.Inlines.Add(new Run("):") { Foreground = style.Dim });
        }
        else
        {
            block.Inlines!.Add(new Run(head) { Foreground = style.Dim, FontWeight = FontWeight.Bold });
        }

        string rest = line[label.Length..];
        switch (label.Name)
        {
            case "Parameters":
                AddList(block.Inlines, rest, style.Parameter, style);
                break;
            case "Members":
                AddList(block.Inlines, rest, style.Constant, style);
                break;
            case "Returns" or "Type" when paren < 0 && IsTypeText(rest):
                int start = rest.Length - rest.TrimStart().Length;
                int end = start;
                while (end < rest.Length && rest[end] != ' ') end++;
                block.Inlines.Add(new Run(rest[..start]));
                block.Inlines.Add(TypeRun(rest[start..end], style));
                AddCode(block.Inlines, rest[end..], style);
                break;
            case "Value" or "Values" or "Example":
                AddCode(block.Inlines, rest, style);
                break;
            default:
                if (rest.Length > 0) block.Inlines.Add(new Run(rest));
                break;
        }

        return block;
    }

    // "  name (type): text" of a documentation comment.
    private static TextBlock ParameterEntry(string line, HoverStyle style)
    {
        var block = Prose(style);
        block.Margin = new Thickness(10, 0, 0, 0);
        int start = line.Length - line.TrimStart().Length;
        int end = start;
        while (end < line.Length && line[end] != ' ' && line[end] != ':') end++;
        block.Inlines!.Add(new Run(line[..start]));
        block.Inlines.Add(new Run(line[start..end]) { Foreground = style.Parameter, FontFamily = style.CodeFont, FontWeight = FontWeight.SemiBold });
        string rest = line[end..];
        if (rest.StartsWith(" (", StringComparison.Ordinal) && rest.IndexOf(')', StringComparison.Ordinal) is var close and > 2)
        {
            block.Inlines.Add(new Run(" (") { Foreground = style.Dim });
            block.Inlines.Add(TypeRun(rest[2..close], style));
            block.Inlines.Add(new Run(")") { Foreground = style.Dim });
            rest = rest[(close + 1)..];
        }

        if (rest.StartsWith(':'))
        {
            block.Inlines.Add(new Run(":") { Foreground = style.Dim });
            rest = rest[1..];
        }

        if (rest.Length > 0) block.Inlines.Add(new Run(rest));
        return block;
    }

    private static TextBlock TextLine(string line, HoverStyle style)
    {
        var block = Prose(style);
        if (line.Length == 0)
        {
            block.FontSize = 6;
            return block;
        }

        block.Inlines!.Add(new Run(line));
        return block;
    }

    // A text without a signature above it, such as "Class X exists, but its script cannot be read.".
    private static TextBlock NoteLine(string line, HoverStyle style)
    {
        var block = Prose(style);
        block.Inlines!.Add(new Run(line) { FontStyle = FontStyle.Italic });
        return block;
    }

    private static TextBlock CodeLine(string line, HoverStyle style)
    {
        var block = Code(style);
        block.TextWrapping = TextWrapping.Wrap;
        if (style.Highlighting is null)
        {
            block.Inlines!.Add(new Run(line));
            return block;
        }

        var brushes = new IBrush?[line.Length];
        var weights = new FontWeight?[line.Length];
        var italics = new FontStyle?[line.Length];
        Highlight(line, style.Highlighting, brushes, weights, italics);
        Emit(block.Inlines!, line, brushes, weights, italics);
        return block;
    }

    // ---- pieces -------------------------------------------------------------------------------------------------------------

    private static void AddList(InlineCollection inlines, string rest, IBrush brush, HoverStyle style)
    {
        int index = 0;
        while (index < rest.Length)
        {
            int comma = rest.IndexOf(", ", index, StringComparison.Ordinal);
            int end = comma < 0 ? rest.Length : comma;
            string item = rest[index..end];
            int lead = item.Length - item.TrimStart().Length;
            if (lead > 0) inlines.Add(new Run(item[..lead]));
            if (item.Length > lead) inlines.Add(new Run(item[lead..]) { Foreground = item.Trim() == "..." ? style.Dim : brush, FontFamily = style.CodeFont });
            if (comma < 0) break;
            inlines.Add(new Run(", ") { Foreground = style.Dim });
            index = comma + 2;
        }
    }

    private static void AddCode(InlineCollection inlines, string text, HoverStyle style)
    {
        if (text.Length == 0) return;
        if (style.Highlighting is null)
        {
            inlines.Add(new Run(text));
            return;
        }

        var brushes = new IBrush?[text.Length];
        var weights = new FontWeight?[text.Length];
        var italics = new FontStyle?[text.Length];
        Highlight(text, style.Highlighting, brushes, weights, italics);
        int before = inlines.Count;
        Emit(inlines, text, brushes, weights, italics);
        for (int index = before; index < inlines.Count; index++)
        {
            if (inlines[index] is Run run && !string.IsNullOrWhiteSpace(run.Text)) run.FontFamily = style.CodeFont;
        }
    }

    private static Run TypeRun(string text, HoverStyle style) => new(text) { Foreground = style.Type, FontFamily = style.CodeFont };

    // The editor's own highlighting of one line, as a colour per character.
    private static void Highlight(string text, IHighlightingDefinition definition, IBrush?[] brushes, FontWeight?[] weights, FontStyle?[] italics)
    {
        if (text.Length == 0) return;
        try
        {
            var document = new TextDocument(text.Replace('\n', ' ').Replace('\r', ' '));
            using var highlighter = new DocumentHighlighter(document, definition);
            HighlightedLine highlighted = highlighter.HighlightLine(1);
            foreach (HighlightedSection section in highlighted.Sections)
            {
                HighlightingColor color = section.Color;
                IBrush? brush = color.Foreground?.GetBrush(null);
                int start = Math.Clamp(section.Offset, 0, text.Length);
                int end = Math.Clamp(section.Offset + section.Length, start, text.Length);
                for (int index = start; index < end; index++)
                {
                    if (brush is not null) brushes[index] = brush;
                    if (color.FontWeight is { } weight) weights[index] = weight;
                    if (color.FontStyle is { } italic) italics[index] = italic;
                }
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Highlighting is decoration: a text the highlighter cannot take is drawn plain.
            UiSafe.Log.Warn("Hover highlighting: " + exception.Message);
        }
    }

    // Runs of equal look, covering the text exactly.
    private static void Emit(InlineCollection inlines, string text, IBrush?[] brushes, FontWeight?[] weights, FontStyle?[] italics)
    {
        int start = 0;
        for (int index = 1; index <= text.Length; index++)
        {
            if (index < text.Length && brushes[index] == brushes[start] && weights[index] == weights[start] && italics[index] == italics[start]) continue;
            if (index < text.Length && char.IsLowSurrogate(text[index])) continue;
            var run = new Run(text[start..index]);
            if (brushes[start] is { } brush) run.Foreground = brush;
            if (weights[start] is { } weight) run.FontWeight = weight;
            if (italics[start] is { } italic) run.FontStyle = italic;
            inlines.Add(run);
            start = index;
        }
    }

    private static void Fill(IBrush?[] brushes, int start, int end, IBrush brush)
    {
        for (int index = Math.Max(0, start); index < Math.Min(end, brushes.Length); index++) brushes[index] = brush;
    }

    private static TextBlock Prose(HoverStyle style) => new()
    {
        TextWrapping = TextWrapping.Wrap,
        MaxWidth = TextWidth,
        Inlines = new InlineCollection(),
        Foreground = style.Foreground,
    };

    private static TextBlock Code(HoverStyle style) => new()
    {
        TextWrapping = TextWrapping.NoWrap,
        MaxWidth = TextWidth,
        FontFamily = style.CodeFont,
        FontSize = style.CodeSize,
        Inlines = new InlineCollection(),
        Foreground = style.Foreground,
    };

    private static StackPanel Section(Thickness margin) => new() { Margin = margin, Spacing = 1 };

    private static Border Rule() => new()
    {
        Name = "HoverRule",
        Height = 1,
        [!Border.BackgroundProperty] = new DynamicResourceExtension(ThemeKeys.BorderBrush),
    };

    private static Control Framed(StackPanel section, bool rule)
    {
        if (!rule) return section;
        return new Border
        {
            Child = section,
            BorderThickness = new Thickness(0, 0, 0, 1),
            [!Border.BorderBrushProperty] = new DynamicResourceExtension(ThemeKeys.BorderBrush),
        };
    }

    private static Border Well(StackPanel code, HoverStyle style) => new()
    {
        Name = "HoverCode",
        Child = code,
        Background = style.Well,
        BorderThickness = new Thickness(1),
        Padding = new Thickness(6, 3, 6, 4),
        Margin = new Thickness(0, 2, 0, 0),
        MaxWidth = TextWidth,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        [!Border.BorderBrushProperty] = new DynamicResourceExtension(ThemeKeys.BorderBrush),
    };

    // ---- reading the text ---------------------------------------------------------------------------------------------------

    private static string[] Split(string? text)
    {
        string value = text ?? string.Empty;
        if (value.Length > MaxBlockLength)
        {
            int cut = MaxBlockLength - 1;
            if (char.IsHighSurrogate(value[cut - 1])) cut--;
            value = value[..cut] + "…";
        }

        string[] lines = value.Split('\n');
        return lines.Length <= MaxBlockLines ? lines : [.. lines.Take(MaxBlockLines - 1), "…"];
    }

    private static bool IsMeta(string line, ApiDefinition? definition)
    {
        if (line.Length == 0 || line.Length > 160) return false;
        if (Label(line) is not null) return false;
        if (definition is not null)
        {
            string kind = definition.Type + (definition.Scope.Length == 0 ? string.Empty : (definition.Type.Length == 0 ? string.Empty : "  ") + definition.Scope.ToUpperInvariant());
            if (kind.Length > 0 && line == kind) return true;
        }

        return line.Contains(" · ", StringComparison.Ordinal) || MetaPrefixes.Any(prefix => line.StartsWith(prefix, StringComparison.Ordinal));
    }

    // A known label at the start of a line ("Parameters:", "Returns (int):", "Public functions (server side):"), its length
    // with the colon, and the text after it.
    private static (string Name, int Length, string Tail)? Label(string line)
    {
        foreach (string name in Labels.Concat(Tags).Append("Public functions"))
        {
            if (!line.StartsWith(name, StringComparison.Ordinal)) continue;
            int index = name.Length;
            if (index < line.Length && line[index] == ' ' && index + 1 < line.Length && line[index + 1] == '(')
            {
                int close = line.IndexOf("):", index, StringComparison.Ordinal);
                if (close < 0 || close > index + 80) continue;
                index = close + 1;
            }

            if (index < line.Length && line[index] == ':' && (index + 1 == line.Length || line[index + 1] == ' '))
            {
                return (name, index + 1, line[(index + 1)..]);
            }
        }

        return null;
    }

    private static bool IsTagLine(string line) => Label(line) is { } label && label.Name != "Example" && label.Name != "Value" && label.Name != "Values";

    private static bool IsTypeText(string rest)
    {
        string trimmed = rest.Trim();
        if (trimmed.Length == 0 || trimmed.Length > 60) return false;
        int space = trimmed.IndexOf(' ', StringComparison.Ordinal);
        string first = space < 0 ? trimmed : trimmed[..space];
        // "Type: player", "Type: object \"Weapon\"", "Returns: bool"; a sentence is not a type.
        return first.All(character => IsWord(character) || character is '.' or '[' or ']' or '|' or '<' or '>')
            && (space < 0 || trimmed[(space + 1)..].StartsWith('"'));
    }

    private static bool IsWord(char character) => char.IsLetterOrDigit(character) || character is '_' or '$';
}
