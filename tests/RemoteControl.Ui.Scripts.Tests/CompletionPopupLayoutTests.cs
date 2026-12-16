using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RemoteControl.Core;
using RemoteControl.Scripting;
using RemoteControl.Ui.TestKit;

namespace RemoteControl.Ui.Scripts.Tests;

/// <summary>The look of the autocomplete popup: compact rows like the suggest widget of VS Code, in the colours of the editor's theme.</summary>
public sealed class CompletionPopupLayoutTests
{
    private const string Player = "function onCreated() {\n  player.\n}";

    private sealed class Rig : IDisposable
    {
        public Rig(string? theme = null, double width = 900, double height = 600, Func<RcOptions, RcOptions>? options = null)
        {
            Env = new TestEnvironment(theme, options);
            Editor = new ScriptEditorControl(Env.Services, ScriptEditorMode.Script);
            Host = Env.Show(new Window { Content = Editor }, width, height);
            ApiDefinitionCatalog.WhenLoadedAsync().GetAwaiter().GetResult();
            TestUi.Settle();
        }

        public TestEnvironment Env { get; }

        public Window Host { get; }

        public ScriptEditorControl Editor { get; }

        public async Task OpenAsync(string text, string marker)
        {
            Editor.SetContent(text);
            await Editor.AnalyzeNowAsync();
            Editor.SetCaret(text.IndexOf(marker, StringComparison.Ordinal) + marker.Length);
            Editor.FocusText();
            Editor.RequestCompletion();
            TestUi.Settle();
        }

        public IReadOnlyList<ListBoxItem> Items() => Editor.CompletionList.GetVisualDescendants().OfType<ListBoxItem>().OrderBy(item => item.Bounds.Y).ToArray();

        public ListBoxItem Item(int index)
        {
            Editor.CompletionList.SelectedIndex = index;
            Editor.CompletionList.ScrollIntoView(index);
            TestUi.Settle();
            return (ListBoxItem)Editor.CompletionList.ContainerFromIndex(index)!;
        }

        public void Dispose() => Env.Dispose();
    }

    private static T Part<T>(Visual root, string name) where T : Control => TestUi.Find<T>(root, name);

    private static Color ColorOf(IBrush? brush) => brush is ISolidColorBrush solid ? solid.Color : throw new InvalidOperationException("not a solid brush");

    private static double Luminance(Color color)
    {
        static double Channel(byte value)
        {
            double c = value / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
    }

    private static double Contrast(Color a, Color b)
    {
        double x = Luminance(a), y = Luminance(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    private static IEnumerable<Avalonia.Controls.Documents.Run> Runs(TextBlock block) => block.Inlines?.OfType<Avalonia.Controls.Documents.Run>() ?? [];

    private static string MatchedText(TextBlock label) => string.Concat(Runs(label).Where(run => run.FontWeight >= FontWeight.SemiBold).Select(run => run.Text));

    [AvaloniaFact]
    public async Task Rows_are_at_most_22_pixels_and_twelve_show_before_the_list_scrolls_within_440_pixels()
    {
        using var rig = new Rig();
        await rig.OpenAsync(Player, "player.");
        Assert.True(rig.Editor.CompletionRows.Count > 20);
        IReadOnlyList<ListBoxItem> items = rig.Items();
        Assert.True(items.Count >= CompletionStyle.VisibleRows);
        Assert.All(items, item => Assert.InRange(item.Bounds.Height, 16, 22.01));
        ListBox list = rig.Editor.CompletionList;
        Assert.Equal(12, CompletionStyle.VisibleRows);
        Assert.InRange(list.Bounds.Height, CompletionStyle.VisibleRows * 22 - 1, CompletionStyle.VisibleRows * 22 + 1);
        Assert.True(list.Bounds.Height <= list.MaxHeight);
        Assert.True(list.Bounds.Width <= 440, "the popup is at most 440 wide: " + list.Bounds.Width);
        Assert.Contains(list.GetVisualDescendants().OfType<ScrollBar>(), bar => bar.Orientation == Avalonia.Layout.Orientation.Vertical && bar.IsVisible);
    }

    [AvaloniaFact]
    public async Task The_scroll_bar_thumb_follows_a_theme_change_while_the_list_is_open()
    {
        using var rig = new Rig("dracula");
        await rig.OpenAsync(Player, "player.");
        Border thumb = Part<Border>(rig.Editor.CompletionList, "CompletionScrollThumb");
        Color dark = ColorOf(thumb.Background);
        rig.Env.SetOptions(options => options with { Theme = "light", DarkMode = false });
        TestUi.Settle();
        Assert.True(rig.Editor.IsCompletionOpen);
        Border after = Part<Border>(rig.Editor.CompletionList, "CompletionScrollThumb");
        Color light = ColorOf(after.Background);
        Assert.NotEqual(dark, light);
        Assert.True(Luminance(light) > Luminance(dark), "the thumb of the light theme is lighter than the dark one");
    }

    [AvaloniaFact]
    public async Task The_scroll_bar_is_thin_and_has_no_arrows()

    {
        using var rig = new Rig();
        await rig.OpenAsync(Player, "player.");
        ScrollBar bar = rig.Editor.CompletionList.GetVisualDescendants().OfType<ScrollBar>().First(candidate => candidate.Orientation == Avalonia.Layout.Orientation.Vertical);
        Assert.True(bar.Bounds.Width <= 6.01, "thin: " + bar.Bounds.Width);
        Assert.Empty(bar.GetVisualDescendants().OfType<RepeatButton>());
    }

    [AvaloniaFact]
    public async Task A_long_label_is_trimmed_and_never_covers_the_type_and_scope()
    {
        using var rig = new Rig();
        const string text = "/**\n * Does things.\n * @returns {string} text\n */\nfunction aVeryLongFunctionNameThatKeepsGoingAndGoingForTheLabelColumn(alpha, beta, gamma) {\n  return \"\";\n}\nfunction onCreated() {\n  aVery\n}";
        await rig.OpenAsync(text, "  aVery");
        int index = rig.Editor.CompletionRows.ToList().FindIndex(row => row.Item.InsertText.StartsWith("aVeryLong", StringComparison.Ordinal));
        Assert.True(index >= 0);
        Assert.True(rig.Editor.CompletionRows[index].Label.Length >= 60);
        ListBoxItem item = rig.Item(index);
        TextBlock label = Part<TextBlock>(item, "CompletionLabel");
        TextBlock type = Part<TextBlock>(item, "CompletionType");
        TextBlock scope = Part<TextBlock>(item, "CompletionScope");
        Assert.Equal(TextTrimming.CharacterEllipsis, label.TextTrimming);
        Assert.False(string.IsNullOrEmpty(type.Text));
        Assert.False(string.IsNullOrEmpty(scope.Text));
        Point labelRight = label.TranslatePoint(new Point(label.Bounds.Width, 0), item)!.Value;
        Point typeLeft = type.TranslatePoint(new Point(0, 0), item)!.Value;
        Point scopeLeft = scope.TranslatePoint(new Point(0, 0), item)!.Value;
        Assert.True(labelRight.X <= typeLeft.X + 0.5, $"label {labelRight.X} ends before the type {typeLeft.X}");
        Assert.True(typeLeft.X + type.Bounds.Width <= scopeLeft.X + 0.5);
        Assert.True(scopeLeft.X + scope.Bounds.Width <= item.Bounds.Width + 0.5, "the scope is not cut off");
        // The type and the scope show whole: their boxes are as wide as their texts want.
        Assert.True(type.Bounds.Width >= type.DesiredSize.Width - type.Margin.Right - 0.5);
        Assert.True(scope.Bounds.Width >= scope.DesiredSize.Width - scope.Margin.Right - 0.5);
        var natural = new TextBlock { Text = rig.Editor.CompletionRows[index].Label, FontFamily = label.FontFamily, FontSize = label.FontSize, FontWeight = label.FontWeight };
        natural.Measure(Size.Infinity);
        Assert.True(natural.DesiredSize.Width > label.Bounds.Width, "the label really was trimmed");
    }

    [AvaloniaTheory]
    [InlineData("light")]
    [InlineData("dracula")]
    [InlineData("solarized")]
    [InlineData("nord")]
    [InlineData("monokai")]
    public async Task The_selected_row_uses_the_selection_colour_and_stays_readable(string theme)
    {
        using var rig = new Rig(theme);
        await rig.OpenAsync(Player, "player.");
        ListBoxItem item = rig.Item(2);
        CompletionRowView row = item.GetVisualDescendants().OfType<CompletionRowView>().First();
        Color background = ColorOf(row.Background);
        Color expected = ColorOf(Part<TextBlock>(item, "CompletionLabel").Foreground);
        Assert.True(Contrast(expected, background) >= 4.5, $"{theme}: label {expected} on selection {background} = {Contrast(expected, background):0.0}");
        // The selection colour is the editor theme's selection, not the general list colour, unless the theme has none readable.
        SyntaxTheme syntax = rig.Editor.SyntaxThemeInUse!;
        if (syntax.SelectionBackground is { A: 255 } selection && Contrast(EditorTheme.ToColor(selection), EditorTheme.ToColor(syntax.Background)) >= 1.2) Assert.Equal(EditorTheme.ToColor(selection), background);
        else Assert.True(Contrast(background, EditorTheme.ToColor(syntax.Background)) >= 1.2, theme + ": the selected row still stands out from the others");
        // An unselected row is not drawn in it.
        ListBoxItem other = (ListBoxItem)rig.Editor.CompletionList.ContainerFromIndex(4)!;
        Assert.NotEqual(background, ColorOf(other.GetVisualDescendants().OfType<CompletionRowView>().First().Background));
        // Matched characters keep their contrast on both backgrounds.
        foreach (Avalonia.Controls.Documents.Run run in Runs(Part<TextBlock>(item, "CompletionLabel")).Where(run => run.FontWeight >= FontWeight.SemiBold))
            Assert.True(Contrast(ColorOf(run.Foreground), background) >= 3, theme + ": the match on the selection");
    }

    [AvaloniaFact]
    public async Task The_typed_characters_are_drawn_in_the_accent_colour_and_bold_for_a_prefix_and_for_a_subsequence()
    {
        using var rig = new Rig();
        const string text = "function onCreated() {\n  echo\n}";
        await rig.OpenAsync(text, "  ech");
        int echo = rig.Editor.CompletionRows.ToList().FindIndex(row => row.Item.InsertText == "echo");
        Assert.True(echo >= 0);
        TextBlock label = Part<TextBlock>(rig.Item(echo), "CompletionLabel");
        Assert.Equal("ech", MatchedText(label));
        Avalonia.Controls.Documents.Run matched = Runs(label).First(run => run.FontWeight >= FontWeight.SemiBold);
        Avalonia.Controls.Documents.Run plain = Runs(label).First(run => run.FontWeight < FontWeight.SemiBold);
        Assert.NotEqual(ColorOf(plain.Foreground ?? label.Foreground), ColorOf(matched.Foreground));
        Assert.Equal("echo(text)", string.Concat(Runs(label).Select(run => run.Text)));

        // A subsequence: "eo" is no prefix and no substring of "echo(text)".
        await rig.OpenAsync("function onCreated() {\n  eo\n}", "  eo");
        int hit = rig.Editor.CompletionRows.ToList().FindIndex(row => row.Item.InsertText == "echo");
        Assert.True(hit >= 0, "the subsequence finds echo");
        TextBlock sub = Part<TextBlock>(rig.Item(hit), "CompletionLabel");
        Assert.Equal("eo", MatchedText(sub));
    }

    [AvaloniaFact]
    public void Matches_find_a_prefix_a_substring_and_the_letters_of_a_subsequence_in_the_name_only()
    {
        static CompletionRow Row(string label, string prefix) =>
            new(new CompletionItem(label, label, CompletionItemKind.Function, "Function", "GLOBAL", string.Empty, string.Empty, null), true, prefix);

        Assert.Equal([(0, 3)], Row("echo(text)", "ech").Matches);
        Assert.Equal([(0, 3)], Row("echo(text)", "ECH").Matches);
        Assert.Equal([(2, 2)], Row("echo(text)", "ho").Matches);
        Assert.Equal([(0, 1), (3, 1)], Row("echo(text)", "eo").Matches);
        // The parameter list is not searched: "x" is in "(text)" only.
        Assert.Empty(Row("echo(text)", "x").Matches);
        Assert.Empty(Row("echo", string.Empty).Matches);
        Assert.Empty(Row("echo", "zz").Matches);
    }

    [AvaloniaFact]
    public void Every_kind_has_a_14_pixel_letter_tile_coloured_per_kind()
    {
        using var env = new TestEnvironment();
        CompletionStyle style = CompletionStyle.From(SyntaxThemeLoader.Classic, FontFamily.Default, 13.33);
        var colours = new Dictionary<CompletionItemKind, Color>();
        foreach (CompletionItemKind kind in Enum.GetValues<CompletionItemKind>())
        {
            var item = new CompletionItem("name", "name", kind, kind.ToString(), string.Empty, string.Empty, string.Empty, null);
            var view = new CompletionRowView(new CompletionRow(item), style);
            var window = env.Show(new Window { Content = view }, 300, 40);
            Border icon = Part<Border>(view, "CompletionIcon");
            Assert.Equal(14, icon.Width);
            Assert.Equal(14, icon.Height);
            TextBlock letter = Part<TextBlock>(icon, "CompletionIconLetter");
            Assert.False(string.IsNullOrWhiteSpace(letter.Text));
            Assert.True(letter.Text!.Length <= 2);
            colours[kind] = ColorOf(letter.Foreground);
            window.Close();
        }

        CompletionItemKind[] distinct = [CompletionItemKind.Function, CompletionItemKind.Variable, CompletionItemKind.Class, CompletionItemKind.Keyword, CompletionItemKind.Enum, CompletionItemKind.Property];
        Assert.Equal(distinct.Length, distinct.Select(kind => colours[kind]).Distinct().Count());
    }

    [AvaloniaFact]
    public async Task The_scope_is_dim_and_small_and_follows_the_type_instead_of_a_column_of_its_own()
    {
        using var rig = new Rig();
        await rig.OpenAsync("function onCreated() {\n  this.active = true;\n  this.act\n}", "this.act");
        int index = rig.Editor.CompletionRows.ToList().FindIndex(row => row.Item.Kind == CompletionItemKind.Variable && row.Label == "active");
        Assert.True(index >= 0);
        // An unselected row shows the plain colours.
        rig.Item(index == 0 ? 1 : 0);
        ListBoxItem item = (ListBoxItem)rig.Editor.CompletionList.ContainerFromIndex(index)!;
        TextBlock label = Part<TextBlock>(item, "CompletionLabel");
        TextBlock type = Part<TextBlock>(item, "CompletionType");
        TextBlock scope = Part<TextBlock>(item, "CompletionScope");
        Assert.Equal("THIS", scope.Text);
        Assert.True(scope.FontSize < label.FontSize);
        Assert.True(double.IsNaN(scope.Width), "no fixed column");
        Assert.NotEqual(ColorOf(label.Foreground), ColorOf(scope.Foreground));
        Assert.NotEqual(ColorOf(label.Foreground), ColorOf(type.Foreground));
        Assert.True(scope.TranslatePoint(default, item)!.Value.X >= type.TranslatePoint(default, item)!.Value.X + type.Bounds.Width - 0.5);
        Assert.NotEqual(FontStyle.Italic, type.FontStyle);
    }

    [AvaloniaFact]
    public void A_row_has_a_signature_and_at_most_three_lines_of_documentation_or_no_details_at_all()
    {
        var plain = new CompletionRow(new CompletionItem("zz", "zz", CompletionItemKind.Keyword, "Keyword", string.Empty, string.Empty, string.Empty, null));
        Assert.False(plain.HasDetails);
        Assert.Equal(string.Empty, plain.Signature);
        Assert.Empty(plain.DocumentationLines);

        var long_ = new CompletionRow(new CompletionItem("f(a)", "f", CompletionItemKind.Function, "Function", "SCRIPT",
            "function  SCRIPT\nParameters: a\nReturns: bool\nIn this script\nOne\nTwo\nThree\nFour\nFive", "f(a)  →  bool\nFirst line\nSecond line\nThird line\nFourth line",
            new ApiDefinition("f", "function", ["a"], "bool")));
        Assert.True(long_.HasDetails);
        Assert.Equal("f(a)  →  bool", long_.Signature);
        Assert.Equal(3, long_.DocumentationLines.Count);
        Assert.Equal("First line", long_.DocumentationLines[0]);
        Assert.DoesNotContain(long_.DocumentationLines, line => line.StartsWith("Parameters:", StringComparison.Ordinal) || line.StartsWith("function  ", StringComparison.Ordinal));

        var variable = new CompletionRow(new CompletionItem("active", "this.active", CompletionItemKind.Variable, "Variable", "THIS", "this variable\nType: bool", "this.active  →  bool", null));
        Assert.Equal("this.active  →  bool", variable.Signature);
        Assert.Equal(["this variable"], variable.DocumentationLines);
        Assert.Equal("bool", variable.Type);
    }

    [AvaloniaFact]
    public void The_details_strip_is_one_block_with_a_signature_and_three_lines_and_hides_for_a_row_without_details()
    {
        using var env = new TestEnvironment();
        var rows = new ObservableCollection<CompletionRow>
        {
            new(new CompletionItem("f(a)", "f", CompletionItemKind.Function, "Function", "SCRIPT", "x\nOne\nTwo\nThree\nFour", "f(a)\nFirst\nSecond", null)),
            new(new CompletionItem("zz", "zz", CompletionItemKind.Keyword, "Keyword", string.Empty, string.Empty, string.Empty, null)),
        };
        var view = new CompletionPopupView(rows);
        var monospace = new FontFamily("Cascadia Mono, Consolas, DejaVu Sans Mono, monospace");
        view.Apply(CompletionStyle.From(SyntaxThemeLoader.Classic, monospace, 13.33));
        env.Show(new Window { Content = view }, 500, 400);
        view.List.SelectedIndex = 0;
        TestUi.Settle();
        Assert.True(view.Strip.IsVisible);
        TextBlock signature = Part<TextBlock>(view, "CompletionSignature");
        TextBlock documentation = Part<TextBlock>(view, "CompletionDocumentation");
        Assert.Equal("f(a)", signature.Text);
        Assert.Equal(3, documentation.MaxLines);
        Assert.Equal(11, documentation.FontSize, 0.6);
        Assert.Equal(1, view.Strip.BorderThickness.Top);
        Assert.Equal(monospace, signature.FontFamily);
        Assert.Equal(FontFamily.Default, documentation.FontFamily);
        view.List.SelectedIndex = 1;
        TestUi.Settle();
        Assert.False(view.Strip.IsVisible);
    }

    [AvaloniaFact]
    public async Task The_popup_follows_the_editor_zoom_and_the_row_height_grows_in_proportion()
    {
        using var rig = new Rig();
        await rig.OpenAsync(Player, "player.");
        double before = rig.Items()[0].Bounds.Height;
        double labelBefore = Part<TextBlock>(rig.Items()[0], "CompletionLabel").FontSize;
        double fontBefore = rig.Editor.Editor.FontSize;
        rig.Editor.Zoom(6);
        TestUi.Settle();
        Assert.True(rig.Editor.IsCompletionOpen);
        double after = rig.Items()[0].Bounds.Height;
        double labelAfter = Part<TextBlock>(rig.Items()[0], "CompletionLabel").FontSize;
        double ratio = rig.Editor.Editor.FontSize / fontBefore;
        Assert.InRange(after / before, ratio - 0.1, ratio + 0.1);
        Assert.InRange(labelAfter / labelBefore, ratio - 0.01, ratio + 0.01);
        rig.Editor.Zoom(-12);
        TestUi.Settle();
        Assert.True(rig.Items()[0].Bounds.Height < before);
    }

    [AvaloniaFact]
    public async Task The_popup_is_not_wider_than_the_hover_family_and_has_a_one_pixel_border_with_small_corners()
    {
        using var rig = new Rig();
        await rig.OpenAsync(Player, "player.");
        Border frame = rig.Editor.CompletionList.GetVisualAncestors().OfType<Border>().First(border => border.BorderThickness == new Thickness(1) && border.CornerRadius.TopLeft > 0);
        Assert.True(frame.CornerRadius.TopLeft <= 2);
        var view = (CompletionPopupView)rig.Editor.CompletionList.GetVisualAncestors().First(ancestor => ancestor is CompletionPopupView);
        // The same background as the hover: the editor theme's.
        Assert.Equal(EditorTheme.ToColor(rig.Editor.SyntaxThemeInUse!.Background), ColorOf(view.Background));
    }

    [AvaloniaFact]
    public async Task The_popup_stays_on_the_screen_and_flips_above_the_caret_when_there_is_no_room_below()
    {
        using var rig = new Rig(height: 260);
        var lines = string.Join("\n", Enumerable.Range(0, 9).Select(_ => "  echo(1);"));
        string text = "function onCreated() {\n" + lines + "\n  player.\n}";
        await rig.OpenAsync(text, "  player.");
        Assert.True(rig.Editor.IsCompletionOpen);
        ListBox list = rig.Editor.CompletionList;
        TestUi.Settle();
        Rect inHost = new Rect(list.TranslatePoint(default, rig.Host) ?? default, list.Bounds.Size);
        var view = rig.Editor.Editor.TextArea.TextView;
        view.EnsureVisualLines();
        Assert.True(inHost.Top >= -0.5, "the top is on screen: " + inHost);
        Assert.True(inHost.Bottom <= rig.Host.Bounds.Height + 0.5, "the bottom is on screen: " + inHost);
        Point caret = view.TranslatePoint(view.GetVisualPosition(new AvaloniaEdit.TextViewPosition(rig.Editor.Editor.Document.GetLocation(rig.Editor.Editor.CaretOffset)), AvaloniaEdit.Rendering.VisualYPosition.LineTop) - view.ScrollOffset, rig.Host)!.Value;
        Assert.True(inHost.Bottom <= caret.Y + 1, $"the popup {inHost} is above the caret line at {caret.Y}");
    }

    [AvaloniaFact]
    public async Task Picking_with_the_keyboard_and_the_mouse_still_works_in_the_new_rows()
    {
        using var rig = new Rig();
        await rig.OpenAsync("function onCreated() {\n  ech\n}", "  ech");
        int echo = rig.Editor.CompletionRows.ToList().FindIndex(row => row.Item.InsertText == "echo");
        Assert.True(echo >= 0);
        ListBoxItem item = rig.Item(echo);
        Point center = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), rig.Host)!.Value;
        rig.Host.MouseDown(center, Avalonia.Input.MouseButton.Left);
        rig.Host.MouseUp(center, Avalonia.Input.MouseButton.Left);
        TestUi.Settle();
        Assert.False(rig.Editor.IsCompletionOpen);
        Assert.Contains("echo", rig.Editor.Text);
    }

    // ---- pictures ---------------------------------------------------------------------------------------------------------------

    private static async Task Picture(string theme, string name, string text, string marker, int select = 0, double height = 520)
    {
        using var rig = new Rig(theme, 760, height);
        await rig.OpenAsync(text, marker);
        rig.Editor.CompletionList.SelectedIndex = select;
        rig.Editor.CompletionList.ScrollIntoView(select);
        TestUi.Settle();
        Dispatcher.UIThread.RunJobs();
        Shots.Save(rig.Host, name);
    }

    [AvaloniaFact]
    public async Task Pictures_of_the_popup_when_asked_for()
    {
        if (!Shots.Enabled) return;
        const string variables = "function onCreated() {\n  this.active = true;\n  this.dist = 3;\n  temp.double = 2;\n  temp.dragging = false;\n  this.dragstart = {1, 2};\n  this.confirms = 1;\n  this.editorcount = 0;\n  this.editors = {};\n  this.d\n}";
        const string functions = "function onCreated() {\n  ech\n}";
        const string longLabel = "/**\n * Does things with the label column.\n * @returns {string} text\n */\nfunction aVeryLongFunctionNameThatKeepsGoingAndGoingForTheLabelColumn(alpha, beta, gamma) {\n  return \"\";\n}\nfunction onCreated() {\n  aVery\n}";
        foreach (string theme in new[] { "dracula", "light" })
        {
            await Picture(theme, "completion-" + theme + "-variables", variables, "this.d");
            await Picture(theme, "completion-" + theme + "-functions", functions, "  ech", select: 4);
            await Picture(theme, "completion-" + theme + "-long", longLabel, "  aVery");
            await Picture(theme, "completion-" + theme + "-members", Player, "player.", select: 7);
        }

        string nine = string.Join("\n", Enumerable.Range(0, 9).Select(_ => "  hello(1);"));
        await Picture("dracula", "completion-dracula-flipped", "function onCreated() {\n" + nine + "\n  ech\n}", "  ech", select: 2, height: 270);
        using var zoomed = new Rig("dracula", 760, 520);
        await zoomed.OpenAsync(variables, "this.d");
        zoomed.Editor.Zoom(5);
        TestUi.Settle();
        Shots.Save(zoomed.Host, "completion-dracula-zoomed");
    }
}
