using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Rendering;
using RemoteControl.Scripting;
using RemoteControl.Scripting.Intelligence;
using RemoteControl.Ui.TestKit;

namespace RemoteControl.Ui.Scripts.Tests;

public sealed class ParameterHintGeneratorTests
{
    private const string Text = "f(1, x);\nf(22, y);\n";

    private static (TestEnvironment Env, Window Host, TextEditor Editor, ParameterHintGenerator Generator) Open(string text = Text, IReadOnlyList<ParameterHint>? hints = null)
    {
        var env = new TestEnvironment();
        var editor = new TextEditor { Text = text, FontFamily = new FontFamily("Consolas, monospace"), FontSize = 14 };
        var generator = new ParameterHintGenerator { Hints = hints ?? Hints(text) };
        editor.TextArea.TextView.ElementGenerators.Add(generator);
        Window host = env.Show(new Window { Content = editor }, 500, 300);
        editor.TextArea.Focus();
        TestUi.Settle();
        return (env, host, editor, generator);
    }

    // A hint before the first character of every argument of the test text ("1", "x", "22", "y").
    private static List<ParameterHint> Hints(string text)
    {
        var hints = new List<ParameterHint>();
        foreach ((string argument, string name) in new[] { ("1", "a:"), ("x", "b:"), ("22", "a:"), ("y", "b:") })
        {
            int at = text.IndexOf(argument, StringComparison.Ordinal);
            if (at >= 0) hints.Add(new ParameterHint(at, name));
        }
        return hints;
    }

    private static List<VisualLineElement> HintElements(TextEditor editor, int line)
    {
        TextView view = editor.TextArea.TextView;
        VisualLine visual = view.GetOrConstructVisualLine(editor.Document.GetLineByNumber(line));
        return visual.Elements.Where(element => element is ParameterHintElement).ToList();
    }

    private static double XOf(TextEditor editor, int offset)
    {
        var position = new TextViewPosition(editor.Document.GetLocation(offset));
        return editor.TextArea.TextView.GetVisualPosition(position, VisualYPosition.LineTop).X;
    }

    [AvaloniaFact]
    public void Hints_are_drawn_before_their_arguments_and_the_document_is_unchanged()
    {
        var (env, host, editor, generator) = Open();
        using (env)
        {
            Assert.Equal(2, HintElements(editor, 1).Count);
            Assert.Equal(2, HintElements(editor, 2).Count);
            Assert.All(HintElements(editor, 1), element => Assert.Equal(0, element.DocumentLength));
            Assert.Equal(Text, editor.Document.Text);
            Assert.False(editor.Document.UndoStack.CanUndo);

            // The argument is pushed right by the hint: "1" is further right than without the hint.
            Shots.Save(host, "parameter-hints");
            double after = XOf(editor, Text.IndexOf('1') + 1);
            generator.Hints = [];
            editor.TextArea.TextView.Redraw();
            TestUi.Settle();
            Assert.Empty(HintElements(editor, 1));
            Assert.True(after > XOf(editor, Text.IndexOf('1') + 1), "the hint takes room before the argument");
        }
    }

    [AvaloniaFact]
    public void The_hint_has_its_own_dimmed_colour_over_the_syntax_colours()
    {
        var (env, _, editor, generator) = Open();
        using (env)
        {
            editor.SyntaxHighlighting = HighlightingManager.Instance.GetDefinition("C#");
            var brush = new SolidColorBrush(Color.FromArgb(120, 10, 20, 30));
            generator.Foreground = brush;
            editor.TextArea.TextView.Redraw();
            TestUi.Settle();
            VisualLineElement element = HintElements(editor, 1)[0];
            Assert.Equal(brush.Color, Assert.IsAssignableFrom<ISolidColorBrush>(element.TextRunProperties.ForegroundBrush).Color);
            Assert.Null(element.TextRunProperties.BackgroundBrush);
        }
    }

    // Underlines whole lines, as a syntax theme or the link under Ctrl does with a part of one.
    private sealed class Underliner : DocumentColorizingTransformer
    {
        protected override void ColorizeLine(AvaloniaEdit.Document.DocumentLine line) =>
            ChangeLinePart(line.Offset, line.EndOffset, element => element.TextRunProperties.SetTextDecorations(TextDecorations.Underline));
    }

    [AvaloniaFact]
    public void A_hint_in_underlined_text_is_drawn_without_an_error()
    {
        var (env, host, editor, _) = Open();
        using (env)
        {
            editor.TextArea.TextView.LineTransformers.Add(new Underliner());
            editor.TextArea.TextView.Redraw();
            TestUi.Settle();
            List<VisualLineElement> hints = HintElements(editor, 1);
            Assert.Equal(2, hints.Count);
            Assert.All(hints, hint => Assert.Null(hint.CreateTextRun(hint.VisualColumn, null!).Properties!.TextDecorations));
            Shots.Save(host, "parameter-hints-underlined");
        }
    }

    [AvaloniaFact]
    public void A_theme_gives_the_colour_of_the_line_numbers()
    {
        var generator = new ParameterHintGenerator();
        SyntaxTheme theme = SyntaxThemeLoader.Classic;
        generator.ApplyTheme(theme);
        Color expected = theme.LineNumbersForeground is { } numbers
            ? EditorTheme.ToColor(numbers)
            : Color.FromArgb(128, theme.Foreground.R, theme.Foreground.G, theme.Foreground.B);
        Assert.Equal(expected, Assert.IsType<SolidColorBrush>(generator.Foreground).Color);
    }

    [AvaloniaFact]
    public void The_caret_steps_over_a_hint_in_one_key_press()
    {
        var (env, host, editor, _) = Open();
        using (env)
        {
            int one = Text.IndexOf('1');
            editor.TextArea.Caret.Offset = one - 1;
            TestUi.PressKey(host, Key.Right);
            Assert.Equal(one, editor.TextArea.Caret.Offset);
            TestUi.PressKey(host, Key.Right);
            Assert.Equal(one + 1, editor.TextArea.Caret.Offset);
            TestUi.PressKey(host, Key.Left);
            Assert.Equal(one, editor.TextArea.Caret.Offset);
            TestUi.PressKey(host, Key.Left);
            Assert.Equal(one - 1, editor.TextArea.Caret.Offset);

            // "22": the hint is before the first character; moving left from inside the argument passes it once.
            int twentyTwo = Text.IndexOf("22", StringComparison.Ordinal);
            editor.TextArea.Caret.Offset = twentyTwo + 2;
            TestUi.PressKey(host, Key.Left);
            TestUi.PressKey(host, Key.Left);
            Assert.Equal(twentyTwo, editor.TextArea.Caret.Offset);
            TestUi.PressKey(host, Key.Left);
            Assert.Equal(twentyTwo - 1, editor.TextArea.Caret.Offset);

            // A selection over a hint holds only the text of the document.
            editor.TextArea.Caret.Offset = one - 1;
            TestUi.PressKey(host, Key.Right, RawInputModifiers.Shift);
            TestUi.PressKey(host, Key.Right, RawInputModifiers.Shift);
            Assert.Equal("(1", editor.SelectedText);

            // Typing at the argument puts the text in the document, not in the hint.
            editor.TextArea.ClearSelection();
            editor.TextArea.Caret.Offset = one;
            TestUi.TypeText(host, "9");
            Assert.StartsWith("f(91, x);", editor.Document.Text, StringComparison.Ordinal);
        }
    }

    [AvaloniaFact]
    public void Stale_hints_are_ignored_and_nothing_throws()
    {
        var stale = new List<ParameterHint>
        {
            new(-5, "neg:"), new(1, "paren:"), new(3, "comma:"), new(4, "space:"), new(Text.Length, "end:"), new(Text.Length + 100, "far:"), new(2, "a:"), new(2, "again:"),
        };
        var (env, _, editor, generator) = Open(hints: stale);
        using (env)
        {
            // Only the hints at a character that is not a space and inside the document are drawn, one per offset.
            List<VisualLineElement> first = HintElements(editor, 1);
            Assert.Equal(3, first.Count);
            Assert.Equal(Text, editor.Document.Text);

            // The document shrinks under the hints: nothing is drawn past its end and nothing throws.
            editor.Document.Text = "f(";
            TestUi.Settle();
            editor.TextArea.TextView.Redraw();
            TestUi.Settle();
            Assert.Single(HintElements(editor, 1));
            editor.Document.Text = string.Empty;
            TestUi.Settle();
            Assert.Empty(HintElements(editor, 1));

            // Typing in the middle of a hinted line, with hints that no longer fit, keeps the editor working.
            editor.Document.Text = Text;
            generator.Hints = Hints(Text);
            editor.Document.Insert(Text.IndexOf('x'), "long_name + ");
            TestUi.Settle();
            Assert.Contains("long_name + x", editor.Document.Text, StringComparison.Ordinal);
            generator.Hints = null!;
            editor.TextArea.TextView.Redraw();
            TestUi.Settle();
            Assert.Empty(HintElements(editor, 1));
        }
    }

    [AvaloniaFact]
    public void Removing_the_generator_removes_the_hints()
    {
        var (env, _, editor, generator) = Open();
        using (env)
        {
            Assert.NotEmpty(HintElements(editor, 1));
            editor.TextArea.TextView.ElementGenerators.Remove(generator);
            TestUi.Settle();
            Assert.Empty(HintElements(editor, 1));
            Assert.Equal(Text, editor.Document.Text);
        }
    }
}
