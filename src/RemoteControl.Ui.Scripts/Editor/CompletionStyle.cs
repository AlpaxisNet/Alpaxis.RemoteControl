using Avalonia.Media;
using Avalonia.Media.Immutable;
using RemoteControl.Scripting;

namespace RemoteControl.Ui.Scripts;

/// <summary>
/// The look of the autocomplete popup: sizes that follow the editor font and colours taken from the editor's syntax theme, so the
/// popup is of one family with the hover (same background, theme colours) and every theme keeps the contrast of its labels. A
/// proposal row is 1.65 times the font size high (22 px at the default font), the popup 440 px wide at that size, and shows twelve
/// rows before it scrolls. Built on the UI thread; immutable.
/// </summary>
internal sealed class CompletionStyle
{
    /// <summary>The font size (device pixels) at which the popup is 440 px wide: 10 points.</summary>
    internal const double ReferenceSize = 40.0 / 3.0;

    /// <summary>The rows shown before the list scrolls.</summary>
    internal const int VisibleRows = 12;

    private const double MinimumSize = 6;
    private const double MaximumSize = 32;

    private static readonly Color White = Color.FromRgb(255, 255, 255);
    private static readonly Color Black = Color.FromRgb(0, 0, 0);

    private readonly Dictionary<CompletionItemKind, Color> _kinds = [];

    private CompletionStyle(SyntaxTheme theme, FontFamily codeFont, double size)
    {
        Theme = theme;
        CodeFont = codeFont;
        EditorSize = size;
        FontSize = double.IsFinite(size) ? Math.Clamp(size, MinimumSize, MaximumSize) : ReferenceSize;
        TypeSize = Math.Round(FontSize * 0.9, 1);
        ScopeSize = Math.Round(FontSize * 0.72, 1);
        DetailsSize = Math.Round(FontSize * 0.825, 1);
        RowHeight = Math.Round(FontSize * 1.65);
        IconSize = Math.Round(RowHeight * 0.64);
        Width = Math.Clamp(Math.Round(440 * FontSize / ReferenceSize), 300, 640);
        MaxListHeight = VisibleRows * RowHeight;

        Color background = Opaque(theme.Background, White);
        Color foreground = Ensure(Opaque(theme.Foreground, Black), 4.5, background);
        Color selected = SelectionColor(theme, background, foreground);
        Color selectedText = SelectionText(theme, selected, foreground);
        Color hover = Mix(background, foreground, 0.08);
        ForegroundColor = foreground;
        Color dim = Ensure(Mix(background, foreground, 0.62), 3.5, background, hover);
        Color selectedDim = Ensure(Mix(selected, selectedText, 0.78), 3.5, selected);
        Color match = MatchColor(theme, foreground, background);
        Background = Solid(background);
        Foreground = Solid(foreground);
        Dim = Solid(dim);
        HoverBackground = Solid(hover);
        SelectedBackgroundBrush = Solid(selected);
        SelectedForegroundBrush = Solid(selectedText);
        SelectedDim = Solid(selectedDim);
        Match = Solid(Ensure(match, 4.5, background, hover));
        SelectedMatch = Solid(Ensure(match, 4.5, selected));
        Details = Solid(Mix(background, foreground, 0.045));
        Thumb = Solid(Mix(background, foreground, 0.3));
        BuildKinds(theme, background, selected);
    }

    /// <summary>The syntax theme the colours come from.</summary>
    public SyntaxTheme Theme { get; }

    /// <summary>The font of labels, types and signatures: the editor's.</summary>
    public FontFamily CodeFont { get; }

    /// <summary>The editor font size this style was made for.</summary>
    public double EditorSize { get; }

    /// <summary>The label size: the editor font size, kept between 6 and 32 pixels.</summary>
    public double FontSize { get; }

    /// <summary>The size of the type after the label.</summary>
    public double TypeSize { get; }

    /// <summary>The size of the scope after the type.</summary>
    public double ScopeSize { get; }

    /// <summary>The size of the text of the details strip (11 at the default font).</summary>
    public double DetailsSize { get; }

    /// <summary>The height of a row, whole pixels (22 at the default font).</summary>
    public double RowHeight { get; }

    /// <summary>The side of the kind tile (14 at the default font).</summary>
    public double IconSize { get; }

    /// <summary>The width of the popup (440 at the default font).</summary>
    public double Width { get; }

    /// <summary>The height of the list before it scrolls.</summary>
    public double MaxListHeight { get; }

    /// <summary>The popup background: the editor's, like the hover.</summary>
    public IBrush Background { get; }

    /// <summary>The label colour.</summary>
    public IBrush Foreground { get; }

    /// <summary>The colour of types and scopes.</summary>
    public IBrush Dim { get; }

    /// <summary>The faint tint of the row under the pointer.</summary>
    public IBrush HoverBackground { get; }

    /// <summary>The background of the selected row.</summary>
    public IBrush SelectedBackgroundBrush { get; }

    /// <summary>The label colour of the selected row.</summary>
    public IBrush SelectedForegroundBrush { get; }

    /// <summary>The colour of types and scopes on the selected row.</summary>
    public IBrush SelectedDim { get; }

    /// <summary>The accent of the characters that match what was typed.</summary>
    public IBrush Match { get; }

    /// <summary>The accent of the matched characters on the selected row.</summary>
    public IBrush SelectedMatch { get; }

    /// <summary>The background of the details strip.</summary>
    public IBrush Details { get; }

    /// <summary>The scroll bar thumb.</summary>
    public IBrush Thumb { get; }

    /// <summary>The label colour.</summary>
    public Color ForegroundColor { get; }

    /// <summary>A style for a theme, font and size.</summary>
    /// <param name="theme">The syntax theme.</param>
    /// <param name="codeFont">The editor font.</param>
    /// <param name="fontSize">The editor font size in pixels.</param>
    /// <returns>The style.</returns>
    public static CompletionStyle From(SyntaxTheme theme, FontFamily? codeFont, double fontSize) =>
        new(theme ?? SyntaxThemeLoader.Classic, codeFont ?? FontFamily.Default, fontSize);

    /// <summary>Whether this style was made for the same theme, font and size.</summary>
    /// <param name="theme">The syntax theme.</param>
    /// <param name="codeFont">The editor font.</param>
    /// <param name="fontSize">The editor font size.</param>
    /// <returns>True when nothing would change.</returns>
    public bool IsFor(SyntaxTheme theme, FontFamily? codeFont, double fontSize) =>
        ReferenceEquals(Theme, theme) && Equals(CodeFont, codeFont ?? FontFamily.Default) && EditorSize.Equals(fontSize);

    /// <summary>The colour of the tile and letter of a kind.</summary>
    /// <param name="kind">The kind.</param>
    /// <returns>The colour.</returns>
    public Color KindColor(CompletionItemKind kind) => _kinds.TryGetValue(kind, out Color color) ? color : ForegroundColor;

    /// <summary>The brush of the letter of a kind.</summary>
    /// <param name="kind">The kind.</param>
    /// <returns>The brush.</returns>
    public IBrush KindBrush(CompletionItemKind kind) => Solid(KindColor(kind));

    /// <summary>The brush of the tile behind the letter of a kind: the kind colour, faint.</summary>
    /// <param name="kind">The kind.</param>
    /// <returns>The brush.</returns>
    public IBrush KindTile(CompletionItemKind kind)
    {
        Color color = KindColor(kind);
        return new ImmutableSolidColorBrush(Color.FromArgb(52, color.R, color.G, color.B));
    }

    /// <summary>The contrast ratio of two colours (1 to 21).</summary>
    /// <param name="a">One colour.</param>
    /// <param name="b">The other.</param>
    /// <returns>The ratio.</returns>
    public static double Contrast(Color a, Color b)
    {
        double x = Luminance(a), y = Luminance(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    // The colours the kinds take from the syntax theme; one that came out like an earlier kind's is turned in hue.
    private void BuildKinds(SyntaxTheme theme, Color background, Color selected)
    {
        (CompletionItemKind Kind, string Name)[] sources =
        [
            (CompletionItemKind.Function, "Function"), (CompletionItemKind.Variable, "Others5"), (CompletionItemKind.Class, "DataType"),
            (CompletionItemKind.Keyword, "Keyword"), (CompletionItemKind.Enum, "Decimal"), (CompletionItemKind.Property, "ObjectProperties"),
            (CompletionItemKind.Member, "Others4"), (CompletionItemKind.Player, "String"), (CompletionItemKind.Identifier, "Others"),
            (CompletionItemKind.Constant, "Decimal"),
        ];
        var used = new List<Color>();
        foreach ((CompletionItemKind kind, string name) in sources)
        {
            Color origin = theme.Colors.TryGetValue(name, out SyntaxStyle? style) ? Opaque(style.Foreground, ForegroundColor) : ForegroundColor;
            Color color = Ensure(origin, 3, background, selected);
            for (int turn = 1; turn < 12 && used.Any(other => Distance(other, color) < 60); turn++) color = Ensure(Turn(origin, 47 * turn), 3, background, selected);
            used.Add(color);
            _kinds[kind] = color;
        }
    }

    private static Color SelectionColor(SyntaxTheme theme, Color background, Color foreground)
    {
        if (theme.SelectionBackground is { } selection)
        {
            Color candidate = Over(selection, background);
            if (Contrast(candidate, background) >= 1.2) return candidate;
        }

        return Mix(background, foreground, 0.22);
    }

    private static Color SelectionText(SyntaxTheme theme, Color selected, Color foreground)
    {
        if (theme.SelectionForeground is { } own && Contrast(Opaque(own, foreground), selected) >= 4.5) return Opaque(own, foreground);
        if (Contrast(foreground, selected) >= 4.5) return foreground;
        return Contrast(White, selected) >= Contrast(Black, selected) ? White : Black;
    }

    // The accent of the typed letters: the theme's function colour, or the first of the other word colours that is not the text colour.
    private static Color MatchColor(SyntaxTheme theme, Color foreground, Color background)
    {
        foreach (string name in new[] { "Function", "Keyword", "DataType", "Decimal", "String" })
        {
            if (!theme.Colors.TryGetValue(name, out SyntaxStyle? style)) continue;
            Color candidate = Opaque(style.Foreground, foreground);
            if (Distance(candidate, foreground) >= 80) return candidate;
        }

        return Luminance(background) > 0.5 ? Color.FromRgb(0, 92, 197) : Color.FromRgb(77, 163, 255);
    }

    private static IBrush Solid(Color color) => new ImmutableSolidColorBrush(color);

    private static Color Opaque(ThemeColor color, Color fallback) => color.A == 0 ? fallback : Color.FromRgb(color.R, color.G, color.B);

    private static Color Over(ThemeColor top, Color below)
    {
        double alpha = top.A / 255.0;
        return Color.FromRgb(
            (byte)Math.Round(top.R * alpha + below.R * (1 - alpha)),
            (byte)Math.Round(top.G * alpha + below.G * (1 - alpha)),
            (byte)Math.Round(top.B * alpha + below.B * (1 - alpha)));
    }

    private static Color Mix(Color from, Color to, double amount) => Color.FromRgb(
        (byte)Math.Round(from.R + (to.R - from.R) * amount),
        (byte)Math.Round(from.G + (to.G - from.G) * amount),
        (byte)Math.Round(from.B + (to.B - from.B) * amount));

    private static int Distance(Color a, Color b) => Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);

    private static double Luminance(Color color)
    {
        static double Channel(byte value)
        {
            double c = value / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
    }

    // The colour, moved toward white or black (whichever the backgrounds are further from) until it reads on every background.
    private static Color Ensure(Color color, double ratio, params Color[] backgrounds)
    {
        if (backgrounds.All(background => Contrast(color, background) >= ratio)) return color;
        bool lightFirst = backgrounds.Average(Luminance) < 0.5;
        foreach (Color target in lightFirst ? new[] { White, Black } : new[] { Black, White })
        {
            for (int step = 1; step <= 20; step++)
            {
                Color moved = Mix(color, target, step / 20.0);
                if (backgrounds.All(background => Contrast(moved, background) >= ratio)) return moved;
            }
        }

        return lightFirst ? White : Black;
    }

    // A colour turned in hue by degrees, keeping its saturation and value.
    private static Color Turn(Color color, double degrees)
    {
        double r = color.R / 255.0, g = color.G / 255.0, b = color.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), delta = max - min;
        double hue = delta == 0 ? 0 : max == r ? 60 * (((g - b) / delta) % 6) : max == g ? 60 * ((b - r) / delta + 2) : 60 * ((r - g) / delta + 4);
        double saturation = max == 0 ? 0 : delta / max;
        // A grey has no hue to turn: it takes a tint instead.
        if (saturation < 0.15) saturation = 0.45;
        hue = (hue + degrees + 360) % 360;
        double chroma = max * saturation, x = chroma * (1 - Math.Abs(hue / 60 % 2 - 1)), m = max - chroma;
        (double rr, double gg, double bb) = hue switch
        {
            < 60 => (chroma, x, 0.0),
            < 120 => (x, chroma, 0.0),
            < 180 => (0.0, chroma, x),
            < 240 => (0.0, x, chroma),
            < 300 => (x, 0.0, chroma),
            _ => (chroma, 0.0, x),
        };
        return Color.FromRgb((byte)Math.Round((rr + m) * 255), (byte)Math.Round((gg + m) * 255), (byte)Math.Round((bb + m) * 255));
    }
}
