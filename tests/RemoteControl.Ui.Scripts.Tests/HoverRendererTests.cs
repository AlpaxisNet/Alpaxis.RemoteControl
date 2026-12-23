using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using RemoteControl.Scripting;
using RemoteControl.Scripting.Semantics;
using RemoteControl.Ui.Common;
using RemoteControl.Ui.TestKit;

namespace RemoteControl.Ui.Scripts.Tests;

public sealed class HoverRendererTests
{
    // ---- what the hovers say (the shapes the hover texts of the Scripting library produce) ------------------------------------

    private static readonly ApiDefinition FileExists = new("fileexists", "function", ["filename"], "bool", "global",
        "fileexists(string) - Returns true if the specified file exists.",
        "if (!fileexists(\"levels/archetype/monster/dragon.arc\")) return; // Returns false if file is missing");

    private static HoverContent ApiFunction() => new(0, 10, [new HoverBlock(FileExists.Signature, true), new HoverBlock(FileExists.Info, false)], FileExists);

    private static HoverContent ClassFunction()
    {
        var doc = new JsDoc("Gives gold to a player and writes it in the bank log.",
            [new JsDocParam("amount", "int", "how much gold"), new JsDocParam("who", "object", "the player who gets it")],
            "bool", "whether the bank had enough",
            [new JsDocTag("example", "temp.ok = Bank::giveGold(5, player);\nif (!temp.ok) echo(\"no gold\"); // the bank is empty"), new JsDocTag("see", "takeGold")]);
        return new HoverContent(0, 8,
        [
            new HoverBlock("giveGold(amount, who)", true),
            new HoverBlock("Function · Server side · Public · From class Bank", false),
            new HoverBlock(doc.ToText(), false),
        ], new ApiDefinition("giveGold", "function", ["amount", "who"]));
    }

    private static HoverContent Unreadable() => new(0, 4, [new HoverBlock("Class Bank exists, but its script cannot be read.", false)], null);

    private static HoverContent WithDiagnostic() => new(0, 10,
    [
        new HoverBlock("Script analysis — Error: Missing ';'\nScript analysis — Warning: fileexists is slow", true),
        new HoverBlock(FileExists.Signature, true),
        new HoverBlock(FileExists.Info, false),
    ], FileExists);

    private static HoverContent Variable() => new(0, 7, [new HoverBlock("temp.pl", true), new HoverBlock("Variable of temp\nType: player", false)], null);

    private static HoverContent EnumHover() => new(0, 6, [new HoverBlock("enum Colors", true), new HoverBlock("Members: Red, Green, Blue\nIn this script", false)], null);

    private static HoverContent ServerMember() => new(0, 4,
    [
        new HoverBlock("chat", true),
        new HoverBlock("Property of player · Server side\nType: string", false),
        new HoverBlock("The chat text above the head of the player.", false),
    ], null);

    private static HoverContent Keyword() => new(0, 4, [new HoverBlock("temp", true), new HoverBlock("Scope of variables", false)], null);

    private static IEnumerable<(string Name, HoverContent Content)> Samples()
    {
        yield return ("api-function", ApiFunction());
        yield return ("class-function-jsdoc", ClassFunction());
        yield return ("unreadable-class", Unreadable());
        yield return ("diagnostic", WithDiagnostic());
        yield return ("variable", Variable());
        yield return ("enum", EnumHover());
        yield return ("server-member", ServerMember());
        yield return ("keyword", Keyword());
    }

    // ---- helpers ------------------------------------------------------------------------------------------------------------

    private static HoverStyle Style(SyntaxTheme theme, bool highlighting = true) =>
        HoverStyle.From(theme, highlighting ? EditorTheme.Definition(HighlightingLanguage.GScript, theme) : null, new FontFamily("Consolas, monospace"), 13);

    private static SyntaxTheme Dark() =>
        SyntaxThemeLoader.Load(Path.Combine(TestEnvironment.RepositoryRoot, "assets", "runtime", "language-specs", "gscriptcolors.xml")).Theme!;

    private static Color ColorOf(SyntaxTheme theme, string name) => EditorTheme.ToColor(theme.Colors[name].Foreground);

    private static IEnumerable<Run> Runs(TextBlock line)
    {
        foreach (Inline inline in line.Inlines ?? [])
        {
            if (inline is Run run) yield return run;
        }
    }

    private static Run RunOf(HoverRenderer renderer, string text) =>
        renderer.Lines.SelectMany(Runs).FirstOrDefault(run => run.Text == text) ?? throw new Xunit.Sdk.XunitException("No run \"" + text + "\" in:\n" + renderer.PlainText);

    private static Color? Foreground(TextElement element) => (element.Foreground as ISolidColorBrush)?.Color;

    private static string OldText(HoverContent content) => string.Join("\n", content.Blocks.Select(block => block.Text));

    // ---- tests --------------------------------------------------------------------------------------------------------------

    [AvaloniaFact]
    public void A_function_hover_colours_the_signature_dims_the_labels_and_highlights_the_example()
    {
        SyntaxTheme theme = Dark();
        var renderer = new HoverRenderer();
        renderer.Render(ApiFunction(), Style(theme));

        TextBlock signature = renderer.Lines[0];
        Assert.Equal("fileexists(filename)", HoverRenderer.TextOf(signature));
        Assert.Equal(ColorOf(theme, "Function"), Foreground(Runs(signature).Single(run => run.Text == "fileexists")));
        Assert.Equal(ColorOf(theme, "Others5"), Foreground(Runs(signature).Single(run => run.Text == "filename")));
        Assert.NotEqual(ColorOf(theme, "Function"), ColorOf(theme, "Others5"));

        Run label = RunOf(renderer, "Parameters:");
        Assert.Equal(FontWeight.Bold, label.FontWeight);
        Assert.Equal((renderer.Style!.Dim as ISolidColorBrush)!.Color, Foreground(label));
        Assert.Equal(ColorOf(theme, "DataType"), Foreground(RunOf(renderer, "bool")));

        // The example: the editor's own highlighting, in the editor's font.
        Assert.Equal(ColorOf(theme, "Keyword"), Foreground(RunOf(renderer, "if")));
        Assert.Equal(ColorOf(theme, "String"), Foreground(RunOf(renderer, "\"levels/archetype/monster/dragon.arc\"")));
        Assert.Equal(ColorOf(theme, "Comment"), Foreground(RunOf(renderer, "// Returns false if file is missing")));
        Assert.NotEqual(ColorOf(theme, "String"), EditorTheme.ToColor(theme.Foreground));
        TextBlock code = renderer.Lines.Single(line => HoverRenderer.TextOf(line).StartsWith("if (", StringComparison.Ordinal));
        Assert.Equal("Consolas", code.FontFamily.FamilyNames[0]);
        Assert.Equal(TextWrapping.Wrap, code.TextWrapping);
    }

    [AvaloniaFact]
    public void The_kind_line_is_a_badge_and_a_scope_under_the_signature()
    {
        SyntaxTheme theme = Dark();
        var renderer = new HoverRenderer();
        renderer.Render(ApiFunction(), Style(theme));
        TextBlock kind = renderer.Lines[1];
        Assert.Equal("function  GLOBAL", HoverRenderer.TextOf(kind));
        Assert.Contains(kind.Inlines!, inline => inline is InlineUIContainer { Child: Border { Name: "HoverBadge" } });
        Assert.Equal(ColorOf(theme, "Keyword"), Foreground(Runs(kind).Single(run => run.Text == "GLOBAL")));

        // The facts of a script function read the same way, separated by dots.
        renderer.Render(ClassFunction(), Style(theme));
        Assert.Equal("Function · Server side · Public · From class Bank", HoverRenderer.TextOf(renderer.Lines[1]));
        Assert.Contains(renderer.Lines[1].Inlines!, inline => inline is InlineUIContainer);
    }

    [AvaloniaFact]
    public void A_documented_function_colours_each_parameter_and_type_and_its_example()
    {
        SyntaxTheme theme = Dark();
        var renderer = new HoverRenderer();
        renderer.Render(ClassFunction(), Style(theme));
        Assert.Equal(ColorOf(theme, "Others5"), Foreground(RunOf(renderer, "amount")));
        Assert.Equal(ColorOf(theme, "Others5"), Foreground(RunOf(renderer, "who")));
        Assert.Equal(ColorOf(theme, "DataType"), Foreground(RunOf(renderer, "int")));
        Assert.Equal(ColorOf(theme, "DataType"), Foreground(RunOf(renderer, "object")));
        Assert.Equal(ColorOf(theme, "Comment"), Foreground(RunOf(renderer, "// the bank is empty")));
        Assert.Equal(ColorOf(theme, "String"), Foreground(RunOf(renderer, "\"no gold\"")));
        Assert.Equal(FontWeight.Bold, RunOf(renderer, "See:").FontWeight);
    }

    [AvaloniaFact]
    public void The_text_reads_exactly_as_the_blocks_of_every_kind_of_hover()
    {
        var renderer = new HoverRenderer();
        foreach ((string name, HoverContent content) in Samples())
        {
            foreach (bool highlighting in new[] { true, false })
            {
                renderer.Render(content, Style(SyntaxThemeLoader.Classic, highlighting));
                Assert.True(OldText(content) == renderer.PlainText, name + ":\n" + renderer.PlainText);
            }
        }
    }

    [AvaloniaFact]
    public void A_hover_without_parameters_or_example_and_a_note_alone_still_render()
    {
        SyntaxTheme theme = SyntaxThemeLoader.Classic;
        var renderer = new HoverRenderer();
        renderer.Render(Keyword(), Style(theme));
        Assert.Equal(2, renderer.Lines.Count);
        Assert.Equal(FontStyle.Italic, Runs(renderer.Lines[1]).Single().FontStyle);

        renderer.Render(Unreadable(), Style(theme));
        TextBlock note = Assert.Single(renderer.Lines);
        Assert.Equal(FontStyle.Italic, Runs(note).Single().FontStyle);

        renderer.Render(Variable(), Style(theme));
        Assert.Equal(ColorOf(theme, "DataType"), Foreground(RunOf(renderer, "player")));

        renderer.Render(EnumHover(), Style(theme));
        Assert.Equal(ColorOf(theme, "Decimal"), Foreground(RunOf(renderer, "Green")));

        renderer.Render(WithDiagnostic(), Style(theme));
        Assert.Equal(DiagnosticsRenderer.ErrorColor, Foreground(RunOf(renderer, "Error:")));
        Assert.Equal(DiagnosticsRenderer.WarningColor, Foreground(RunOf(renderer, "Warning:")));
    }

    [AvaloniaFact]
    public void Odd_empty_and_huge_texts_never_throw_and_stay_bounded()
    {
        string huge = string.Concat(Enumerable.Repeat("word ", 40_000));
        string many = string.Join("\n", Enumerable.Range(0, 5_000).Select(index => "line " + index));
        var texts = new[]
        {
            string.Empty, "(", ")", "(((", ")))(", "f(,,)", "f(a:)", "f(:a)", "Example:", "Example:\n", "Parameters:", "Parameters:\n  ", "Parameters:\n  x (",
            "Returns (", "Returns ():", "Returns (int):", "Returns: ", "Type:", "Members: , ,", " · ", "a ·  · b", "  ", "function  ", "\r\n\r\n", "\uD800", "a\uDC00b",
            "Script analysis — ", "Script analysis — Error:", "Script analysis — :", "x = ", " = 3", "enum ", "class", "\"unclosed", "/* open", huge, many,
            "Example:\n" + many, "Public functions (server side): a, b, ...", "See:", "\t\u0000​",
        };
        var renderer = new HoverRenderer();
        foreach (string text in texts)
        {
            foreach (bool bold in new[] { true, false })
            {
                var content = new HoverContent(0, 1, [new HoverBlock(text, bold), new HoverBlock(text, !bold), new HoverBlock(null!, false)], null);
                renderer.Render(content, Style(SyntaxThemeLoader.Classic));
                Assert.True(renderer.PlainText.Length <= 3 * (HoverRenderer.MaxBlockLength + 1) + 2);
                Assert.True(renderer.Lines.Count <= 3 * HoverRenderer.MaxBlockLines);
            }
        }

        renderer.Render(new HoverContent(0, 0, [], null), Style(SyntaxThemeLoader.Classic));
        Assert.Empty(renderer.Lines);
        Assert.Equal(string.Empty, renderer.PlainText);
    }

    [AvaloniaFact]
    public async Task A_theme_change_restyles_the_open_hover_of_the_editor()
    {
        using var env = new TestEnvironment("monokai");
        var editor = new ScriptEditorControl(env.Services, ScriptEditorMode.Script);
        Window host = env.Show(new Window { Content = editor }, 700, 480);
        await ApiDefinitionCatalog.WhenLoadedAsync();
        editor.SetContent("function onCreated() {\n  echo(\"a\");\n}");
        Assert.True(editor.ShowHover(editor.Text.IndexOf("echo", StringComparison.Ordinal) + 1));
        string before = editor.HoverText;
        Assert.Equal(ColorOf(editor.SyntaxThemeInUse!, "Function"), Foreground(RunOf(editor.Hover, "echo")));
        Shots.Save(TopLevel.GetTopLevel(editor.Hover.Root) ?? host, "hover-in-editor-monokai");

        env.SetOptions(options => options with { Theme = "nord" });
        Assert.Equal("nord", editor.SyntaxThemeInUse!.Id);
        Assert.True(editor.IsHoverOpen);
        Assert.Equal(ColorOf(editor.SyntaxThemeInUse, "Function"), Foreground(RunOf(editor.Hover, "echo")));
        Assert.Equal(EditorTheme.ToColor(editor.SyntaxThemeInUse.Background), (editor.Hover.Root as Border)!.Background is ISolidColorBrush brush ? brush.Color : default);
        Assert.Equal(before, editor.HoverText);
    }

    [AvaloniaFact]
    public void The_signature_hint_is_coloured_like_the_hover_and_reads_as_its_parts()
    {
        SyntaxTheme theme = Dark();
        var definitions = ApiDefinitionSet.Create([FileExists, new ApiDefinition("setTimer", "function", ["seconds"], scope: "script"), new ApiDefinition("now")]);
        foreach (string call in new[] { "fileexists(", "setTimer(", "fileexists(a, b, " })
        {
            SignatureHelpResult help = SignatureHelp.At(call, call.Length, definitions)!;
            var block = new TextBlock { Inlines = HoverRenderer.SignatureInlines(help.Parts, Style(theme)) };
            Assert.Equal(help.ToPlainText(), HoverRenderer.TextOf(block));
        }

        SignatureHelpResult hint = SignatureHelp.At("fileexists(", 11, definitions)!;
        var hinted = new TextBlock { Inlines = HoverRenderer.SignatureInlines(hint.Parts, Style(theme)) };
        List<Run> runs = hinted.Inlines!.SelectMany(inline => inline is Span span ? span.Inlines : [inline]).OfType<Run>().ToList();
        Assert.Equal(ColorOf(theme, "Function"), Foreground(runs.First(run => run.Text == "fileexists")));
        Run active = runs.Last(run => run.Text == "filename");
        Assert.Equal(ColorOf(theme, "Others5"), Foreground(active));
        Assert.Equal(TextDecorations.Underline, active.TextDecorations);
        Assert.Equal(ColorOf(theme, "String"), Foreground(runs.First(run => run.Text == "\"levels/archetype/monster/dragon.arc\"")));
        Assert.Equal(ColorOf(theme, "DataType"), Foreground(runs.First(run => run.Text == "bool")));

        // Odd parts never throw.
        var odd = new List<SignaturePart> { new(string.Empty, Bold: true), new("\n"), new("\n\n", Bold: true, Underline: true), new("Returns:", Bold: true), new("\n"), new("Example:", Bold: true), new(null!), new("x\n\ny") };
        var oddBlock = new TextBlock { Inlines = HoverRenderer.SignatureInlines(odd, Style(theme, highlighting: false)) };
        Assert.Equal(string.Concat(odd.Select(part => part.Text)), HoverRenderer.TextOf(oddBlock));
    }

    [AvaloniaFact]
    public void Pictures_of_hovers()
    {
        if (!Shots.Enabled) return;
        foreach (string theme in new[] { "dark", "light", "dracula" })
        {
            using var env = new TestEnvironment(theme);
            var editor = new ScriptEditorControl(env.Services, ScriptEditorMode.Script);
            env.Show(new Window { Content = editor }, 300, 200);
            HoverStyle style = HoverStyle.From(editor.SyntaxThemeInUse!, editor.HighlightingDefinition, editor.Editor.FontFamily, editor.Editor.FontSize);
            foreach ((string name, HoverContent content) in Samples())
            {
                var renderer = new HoverRenderer();
                renderer.Render(content, style);
                // The frame of the editor's popups around it.
                var frame = new Border
                {
                    Child = renderer.Root,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(4),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(12),
                    [!Border.BackgroundProperty] = new DynamicResourceExtension(ThemeKeys.SurfaceBrush),
                    [!Border.BorderBrushProperty] = new DynamicResourceExtension(ThemeKeys.BorderBrush),
                    [!TextElement.ForegroundProperty] = new DynamicResourceExtension(ThemeKeys.TextBrush),
                };
                Window window = env.Show(new Window { Content = frame, [!Window.BackgroundProperty] = new DynamicResourceExtension(ThemeKeys.BackgroundBrush) }, 540, 380);
                Shots.Save(window, "hover-" + name + "-" + theme);
                window.Close();
            }

            SignatureHelpResult hint = SignatureHelp.At("fileexists(", 11, ApiDefinitionSet.Create([FileExists]))!;
            var text = new TextBlock { Inlines = HoverRenderer.SignatureInlines(hint.Parts, style), Foreground = style.Foreground, TextWrapping = TextWrapping.Wrap, MaxWidth = 460, Margin = new Thickness(8, 6) };
            var hintFrame = new Border
            {
                Child = new Border { Child = text, Background = style.Background, CornerRadius = new CornerRadius(3) },
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(12),
                [!Border.BorderBrushProperty] = new DynamicResourceExtension(ThemeKeys.BorderBrush),
            };
            Window hintWindow = env.Show(new Window { Content = hintFrame, [!Window.BackgroundProperty] = new DynamicResourceExtension(ThemeKeys.BackgroundBrush) }, 540, 300);
            Shots.Save(hintWindow, "signature-hint-" + theme);
            hintWindow.Close();
        }
    }
}
