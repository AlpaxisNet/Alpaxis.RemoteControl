using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using AvaloniaEdit.Folding;
using RemoteControl.Core;
using RemoteControl.Scripting;
using RemoteControl.Ui.TestKit;

namespace RemoteControl.Ui.Scripts.Tests;

public sealed class FoldingTests
{
    // Four folds: three functions and the "if" inside the second.
    private const string ThreeFunctions =
        "function onCreated() {\n  this.x = 1;\n  this.y = 2;\n}\n\n"
        + "function onTimeout() {\n  if (this.x > 0) {\n    this.x--;\n  }\n  setTimer(1);\n}\n\n"
        + "function onWeaponFired() {\n  echo(\"fired\");\n  echo(\"twice\");\n}\n";

    private static (TestEnvironment Env, Window Host, ScriptEditorControl Editor) Open(string? theme = null, Func<RcOptions, RcOptions>? options = null, ScriptEditorMode mode = ScriptEditorMode.Script)
    {
        // Folding is off by default: these tests switch it on first (a test of the default or of the switch passes its own change after).
        var env = new TestEnvironment(theme, current => options is null ? current with { ScriptFolding = true } : options(current with { ScriptFolding = true }));
        var editor = new ScriptEditorControl(env.Services, mode);
        var host = env.Show(new Window { Content = editor }, 700, 480);
        return (env, host, editor);
    }

    private static int VisibleLines(ScriptEditorControl editor)
    {
        var view = editor.Editor.TextArea.TextView;
        view.EnsureVisualLines();
        return view.VisualLines.Count;
    }

    // Whether a document line is drawn as a line of the view: in the visual lines and not hidden by a folded block.
    private static bool IsShown(ScriptEditorControl editor, int line)
    {
        var view = editor.Editor.TextArea.TextView;
        TestUi.Settle();
        view.EnsureVisualLines();
        var document = editor.Editor.Document;
        bool hidden = editor.Folding.Sections.Any(section => section.IsFolded
            && document.GetLineByOffset(section.StartOffset).LineNumber < line && line <= document.GetLineByOffset(section.EndOffset).LineNumber);
        return !hidden && view.VisualLines.Any(visual => visual.FirstDocumentLine.LineNumber <= line && line <= visual.LastDocumentLine.LineNumber);
    }

    private static int Offset(string text) => ThreeFunctions.IndexOf(text, StringComparison.Ordinal);

    private static Color PixelAt(WriteableBitmap bitmap, int x, int y)
    {
        using ILockedFramebuffer buffer = bitmap.Lock();
        var bytes = new byte[4];
        Marshal.Copy(buffer.Address + y * buffer.RowBytes + x * 4, bytes, 0, 4);
        return buffer.Format == PixelFormat.Rgba8888 ? Color.FromArgb(bytes[3], bytes[0], bytes[1], bytes[2]) : Color.FromArgb(bytes[3], bytes[2], bytes[1], bytes[0]);
    }

    private static int Difference(Color a, Color b) => Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);

    [AvaloniaFact]
    public void A_script_gets_a_fold_for_every_block_that_spans_lines()
    {
        var (env, _, editor) = Open();
        using (env)
        {
            editor.SetContent(ThreeFunctions);
            Assert.Equal(4, editor.Folding.Count);
            Assert.Equal(0, editor.Folding.FoldedCount);
            Assert.NotNull(editor.Folding.Margin);
            // A fold keeps the braces visible: it starts after "{" and ends before "}".
            FoldingSection first = editor.Folding.Sections[0];
            Assert.Equal(Offset("{"), first.StartOffset - 1);
            Assert.Equal('}', ThreeFunctions[first.EndOffset]);
        }
    }

    [AvaloniaFact]
    public void Fold_all_folds_every_block_and_unfold_all_restores_the_lines()
    {
        var (env, _, editor) = Open();
        using (env)
        {
            editor.SetContent(ThreeFunctions);
            int all = VisibleLines(editor);
            Assert.Equal(17, all);
            editor.Folding.FoldAll();
            Assert.Equal(4, editor.Folding.FoldedCount);
            TestUi.Settle();
            // Three functions on a line each, two empty lines between them, and the empty last line.
            Assert.Equal(6, VisibleLines(editor));
            editor.Folding.UnfoldAll();
            TestUi.Settle();
            Assert.Equal(0, editor.Folding.FoldedCount);
            Assert.Equal(all, VisibleLines(editor));
            Assert.Equal(ThreeFunctions, editor.Text);
        }
    }

    [AvaloniaFact]
    public void Folding_keeps_the_text_and_moves_the_caret_out_of_the_hidden_part()
    {
        var (env, _, editor) = Open();
        using (env)
        {
            editor.SetContent(ThreeFunctions);
            editor.SetCaret(Offset("this.y"));
            Assert.True(editor.Folding.FoldAt(editor.Editor.CaretOffset));
            Assert.Equal(1, editor.Folding.FoldedCount);
            Assert.Equal(Offset("{") + 1, editor.Editor.CaretOffset);
            Assert.Equal(ThreeFunctions, editor.Text);
        }
    }

    [AvaloniaFact]
    public void An_update_after_an_edit_keeps_the_folded_state_of_the_other_folds()
    {
        var (env, _, editor) = Open();
        using (env)
        {
            editor.SetContent(ThreeFunctions);
            editor.Folding.Sections[3].IsFolded = true;
            editor.Folding.Sections[0].IsFolded = true;
            // Text before them, and text inside another fold, changes.
            editor.Editor.Document.Insert(0, "// header\n");
            editor.Editor.Document.Insert(editor.Text.IndexOf("this.x--", StringComparison.Ordinal), "this.z = 0;\n    ");
            editor.UpdateFoldsNow();
            Assert.Equal(4, editor.Folding.Count);
            Assert.Equal([true, false, false, true], editor.Folding.Sections.Select(section => section.IsFolded).ToArray());
            // The fold was found again at the shifted place.
            Assert.Equal(editor.Text.IndexOf("echo(\"fired\")", StringComparison.Ordinal) - 3, editor.Folding.Sections[3].StartOffset);
        }
    }

    [AvaloniaFact]
    public async Task Typing_waits_for_the_timer_and_then_folds_the_new_block()
    {
        var (env, _, editor) = Open();
        using (env)
        {
            editor.SetContent("function a() {\n  b();\n}\n");
            Assert.Equal(1, editor.Folding.Count);
            editor.Editor.Document.Insert(editor.Text.Length, "function c() {\n  d();\n}\n");
            TestUi.Settle();
            // Nothing is re-read until the timer ticks.
            Assert.Equal(1, editor.Folding.Count);
            await TestUi.WaitUntilAsync(() => editor.Folding.Count == 2, what: "the new fold");
        }
    }

    [AvaloniaFact]
    public void Deleting_the_first_line_of_a_fold_and_undo_leave_the_folds_consistent()
    {
        var (env, _, editor) = Open();
        using (env)
        {
            editor.SetContent(ThreeFunctions);
            editor.Folding.Sections[0].IsFolded = true;
            var document = editor.Editor.Document;
            document.Remove(0, document.GetLineByNumber(1).TotalLength);
            editor.UpdateFoldsNow();
            Assert.Equal(3, editor.Folding.Count);
            Assert.StartsWith("  this.x = 1;", editor.Text, StringComparison.Ordinal);
            document.UndoStack.Undo();
            editor.UpdateFoldsNow();
            Assert.Equal(ThreeFunctions, editor.Text);
            Assert.Equal(4, editor.Folding.Count);
        }
    }

    [AvaloniaFact]
    public void A_large_paste_is_folded_and_the_text_is_whole()
    {
        var (env, _, editor) = Open();
        using (env)
        {
            editor.SetContent(string.Empty);
            string big = string.Concat(Enumerable.Repeat(ThreeFunctions, 200));
            editor.Editor.Document.Insert(0, big);
            editor.UpdateFoldsNow();
            Assert.Equal(800, editor.Folding.Count);
            Assert.Equal(big, editor.Text);
            editor.Folding.FoldAll();
            Assert.Equal(800, editor.Folding.FoldedCount);
            Assert.Equal(big, editor.Text);
        }
    }

    [AvaloniaFact]
    public void Reveal_opens_the_folds_that_hide_an_offset_and_only_those()
    {
        var (env, _, editor) = Open();
        using (env)
        {
            editor.SetContent(ThreeFunctions);
            editor.Folding.FoldAll();
            // setTimer(1) is inside onTimeout only, not inside its "if".
            Assert.True(editor.Folding.Reveal(Offset("setTimer")));
            Assert.Equal([true, false, true, true], editor.Folding.Sections.Select(section => section.IsFolded).ToArray());
            // this.x-- is inside the "if" (still folded) and onTimeout (open).
            Assert.True(editor.Folding.Reveal(Offset("this.x--")));
            Assert.Equal([true, false, false, true], editor.Folding.Sections.Select(section => section.IsFolded).ToArray());
            // The places right after "{" and right before "}" are shown by a folded block, so they open nothing.
            Assert.False(editor.Folding.Reveal(Offset("{") + 1));
            Assert.False(editor.Folding.Reveal(editor.Folding.Sections[0].EndOffset));
            Assert.Equal(2, editor.Folding.FoldedCount);
        }
    }

    [AvaloniaFact]
    public void Go_to_a_hidden_line_opens_the_block_and_puts_the_caret_there()
    {
        var (env, _, editor) = Open();
        using (env)
        {
            editor.SetContent(ThreeFunctions);
            editor.Folding.FoldAll();
            editor.GoToLine(3);
            Assert.True(IsShown(editor, 3));
            Assert.Equal([false, true, true, true], editor.Folding.Sections.Select(section => section.IsFolded).ToArray());
            Assert.Equal(3, editor.CaretLine);
            // Line 4 is the "}" line of the block: a line of the block too.
            editor.Folding.FoldAll();
            editor.GoToLine(4);
            Assert.True(IsShown(editor, 4));
            Assert.False(editor.Folding.Sections[0].IsFolded);
            // The first line of a folded block is shown, so going there opens nothing.
            editor.Folding.FoldAll();
            editor.GoToLine(6);
            Assert.True(editor.Folding.Sections[1].IsFolded);
        }
    }

    [AvaloniaFact]
    public void Find_next_and_select_open_the_block_with_the_match()
    {
        var (env, _, editor) = Open();
        using (env)
        {
            editor.SetContent(ThreeFunctions);
            editor.Folding.FoldAll();
            editor.ShowFind(false);
            editor.FindBox.Text = "twice";
            Assert.True(editor.FindNext());
            int found = editor.Editor.Document.GetLineByOffset(editor.Editor.SelectionStart).LineNumber;
            Assert.True(IsShown(editor, found));
            Assert.False(editor.Folding.Sections[3].IsFolded);
            Assert.Equal("twice", editor.SelectedText.Trim('"'));
            Assert.Equal(3, editor.Folding.FoldedCount);

            editor.Folding.FoldAll();
            editor.Select(Offset("this.x--"), 4);
            Assert.True(IsShown(editor, 8));
            Assert.Equal([true, false, false, true], editor.Folding.Sections.Select(section => section.IsFolded).ToArray());
        }
    }

    [AvaloniaFact]
    public void Folding_is_off_with_the_option_and_comes_back_with_it()
    {
        var (env, _, editor) = Open(options: options => options with { ScriptFolding = false });
        using (env)
        {
            editor.SetContent(ThreeFunctions);
            Assert.Equal(0, editor.Folding.Count);
            Assert.Null(editor.Folding.Margin);
            Assert.False(editor.Folding.Enabled);

            env.SetOptions(options => options with { ScriptFolding = true });
            Assert.Equal(4, editor.Folding.Count);
            Assert.NotNull(editor.Folding.Margin);
            editor.Folding.FoldAll();

            env.SetOptions(options => options with { ScriptFolding = false });
            Assert.Equal(0, editor.Folding.Count);
            Assert.Null(editor.Folding.Margin);
            Assert.Equal(ThreeFunctions, editor.Text);
            TestUi.Settle();
            Assert.Equal(17, VisibleLines(editor));
        }
    }

    [AvaloniaFact]
    public void Configuration_and_plain_text_are_not_folded()
    {
        foreach (ScriptEditorMode mode in new[] { ScriptEditorMode.Configuration, ScriptEditorMode.Plain })
        {
            var (env, _, editor) = Open(mode: mode);
            using (env)
            {
                editor.SetContent(ThreeFunctions);
                Assert.Equal(0, editor.Folding.Count);
                Assert.Null(editor.Folding.Margin);
            }
        }
    }

    [AvaloniaFact]
    public void Large_content_is_not_folded()
    {
        var (env, _, editor) = Open();
        using (env)
        {
            editor.SetContent(ThreeFunctions);
            Assert.Equal(4, editor.Folding.Count);
            string large = string.Concat(Enumerable.Repeat("function f() {\n  a();\n}\n", EditorLimits.LargeContentBytes / 20));
            Assert.True(EditorLimits.IsLargeContent(large));
            editor.SetContent(large);
            Assert.True(editor.IsLargeContent);
            Assert.Equal(0, editor.Folding.Count);
            Assert.Null(editor.Folding.Margin);
            // Going back to a normal text folds again.
            editor.SetContent(ThreeFunctions);
            Assert.Equal(4, editor.Folding.Count);
        }
    }

    [AvaloniaFact]
    public void A_script_with_unbalanced_braces_folds_what_is_balanced_and_still_types()
    {
        var (env, host, editor) = Open();
        using (env)
        {
            editor.SetContent("function a() {\n  b();\n}\nfunction c() {\n  s = \"{\";\n");
            Assert.Equal(1, editor.Folding.Count);
            editor.SetCaret(editor.Text.Length);
            editor.FocusText();
            TestUi.TypeText(host, "}");
            editor.UpdateFoldsNow();
            Assert.Equal(2, editor.Folding.Count);
            Assert.EndsWith("}", editor.Text, StringComparison.Ordinal);
        }
    }

    [AvaloniaFact]
    public void The_keys_fold_and_unfold()
    {
        var (env, host, editor) = Open();
        using (env)
        {
            editor.SetContent(ThreeFunctions);
            editor.FocusText();
            TestUi.PressKey(host, Key.D0, RawInputModifiers.Alt);
            Assert.Equal(4, editor.Folding.FoldedCount);
            TestUi.PressKey(host, Key.D0, RawInputModifiers.Alt | RawInputModifiers.Shift);
            Assert.Equal(0, editor.Folding.FoldedCount);

            editor.SetCaret(Offset("this.x--"));
            TestUi.PressKey(host, Key.OemOpenBrackets, RawInputModifiers.Control | RawInputModifiers.Shift);
            Assert.Equal([false, false, true, false], editor.Folding.Sections.Select(section => section.IsFolded).ToArray());
            Assert.Equal(Offset("(this.x > 0) {") + "(this.x > 0) {".Length, editor.Editor.CaretOffset);
            TestUi.PressKey(host, Key.OemCloseBrackets, RawInputModifiers.Control | RawInputModifiers.Shift);
            Assert.Equal(0, editor.Folding.FoldedCount);
            Assert.Equal(ThreeFunctions, editor.Text);
        }
    }

    [AvaloniaFact]
    public void The_keys_do_nothing_when_folding_is_off()
    {
        var (env, host, editor) = Open(options: options => options with { ScriptFolding = false });
        using (env)
        {
            editor.SetContent(ThreeFunctions);
            editor.FocusText();
            TestUi.PressKey(host, Key.D0, RawInputModifiers.Alt);
            Assert.Equal(0, editor.Folding.FoldedCount);
        }
    }

    [AvaloniaFact]
    public void Closing_the_editor_removes_the_folding()
    {
        var (env, _, editor) = Open();
        using (env)
        {
            editor.SetContent(ThreeFunctions);
            editor.Folding.FoldAll();
            editor.Shutdown();
            Assert.Equal(0, editor.Folding.Count);
            Assert.Null(editor.Folding.Margin);
        }
    }

    [AvaloniaFact]
    public void The_margin_shows_the_start_box_and_a_line_down_to_the_closing_line()
    {
        foreach (string theme in new[] { "catppuccin", "light" })
        {
            var (env, host, editor) = Open(theme);
            using (env)
            {
                // One block on lines 1 to 4 and plain lines after it.
                editor.SetContent("function a() {\n  b();\n  c();\n}\nx = 1;\ny = 2;\n");
                editor.SetCaret(editor.Text.IndexOf("y = 2", StringComparison.Ordinal));
                TestUi.Settle();
                using WriteableBitmap frame = Shots.Capture(host);
                FoldingMargin margin = editor.Folding.Margin!;
                Point origin = margin.TranslatePoint(new Point(0, 0), host)!.Value;
                var view = editor.Editor.TextArea.TextView;
                double lineHeight = view.DefaultLineHeight;
                int Row(int line) => (int)(origin.Y + view.GetVisualTopByDocumentLine(line) - view.ScrollOffset.Y + lineHeight / 2);
                int column = (int)(origin.X + margin.Bounds.Width / 2);
                Color background = PixelAt(frame, column + 3, Row(6));

                // The box of the first line: its top edge is drawn left of the line, above its centre.
                int boxTop = Row(1) - 4;
                bool box = Enumerable.Range(column - 4, 9).Any(x => Difference(PixelAt(frame, x, boxTop), background) > 60)
                    || Enumerable.Range(boxTop - 2, 5).Any(y => Difference(PixelAt(frame, column - 4, y), background) > 60);
                Assert.True(box, "no box at the start line in " + theme);

                // The line runs down the block: below the box, beside the lines inside it and to the closing line.
                for (int line = 2; line <= 3; line++)
                    Assert.True(Difference(PixelAt(frame, column, Row(line)), background) > 60, "no line beside line " + line + " in " + theme);
                // The end cap: a short horizontal stroke at the closing line, to the right of the vertical line.
                Assert.True(Enumerable.Range(Row(4) - 1, 3).Any(y => Difference(PixelAt(frame, column + 4, y), background) > 60), "no end cap in " + theme);
                // Below the closing line there is nothing.
                Assert.True(Difference(PixelAt(frame, column, Row(5)), background) < 20, "the line goes on after the block in " + theme);
                Assert.True(Difference(PixelAt(frame, column, Row(6)), background) < 20, "the line goes on after the block in " + theme);
            }
        }
    }

    [AvaloniaFact]
    public void The_block_with_the_caret_is_drawn_brighter_than_the_others()
    {
        foreach (string theme in new[] { "catppuccin", "light" })
        {
            var (env, host, editor) = Open(theme);
            using (env)
            {
                editor.SetContent("function a() {\n  b();\n  c();\n}\nfunction d() {\n  e();\n  f();\n}\n");
                editor.SetCaret(editor.Text.IndexOf("b();", StringComparison.Ordinal));
                TestUi.Settle();
                using WriteableBitmap frame = Shots.Capture(host);
                FoldingMargin margin = editor.Folding.Margin!;
                Point origin = margin.TranslatePoint(new Point(0, 0), host)!.Value;
                var view = editor.Editor.TextArea.TextView;
                int Row(int line) => (int)(origin.Y + view.GetVisualTopByDocumentLine(line) - view.ScrollOffset.Y + view.DefaultLineHeight / 2);
                int column = (int)(origin.X + margin.Bounds.Width / 2);
                Color background = PixelAt(frame, column + 3, Row(2));
                int withCaret = Difference(PixelAt(frame, column, Row(2)), background);
                int other = Difference(PixelAt(frame, column, Row(6)), background);
                Assert.True(other > 20, "the other block has no line in " + theme);
                Assert.True(withCaret > other + 40, $"the block with the caret ({withCaret}) is not brighter than the other ({other}) in {theme}");
            }
        }
    }

    // The colour a stroke of the margin has: the theme's text colour at the alpha of the quiet lines, over the editor background.
    private static Color Quiet(ScriptEditorControl editor)
    {
        SyntaxTheme theme = editor.SyntaxThemeInUse!;
        Color foreground = EditorTheme.ToColor(theme.Foreground);
        Color background = EditorTheme.ToColor(theme.Background);
        static byte Mix(byte fore, byte back) => (byte)Math.Round(back + (fore - back) * 0.45);
        return Color.FromRgb(Mix(foreground.R, background.R), Mix(foreground.G, background.G), Mix(foreground.B, background.B));
    }

    [AvaloniaFact]
    public void The_box_and_the_line_have_the_colour_of_the_theme()
    {
        foreach (string theme in new[] { "catppuccin", "light", "dark" })
        {
            var (env, host, editor) = Open(theme);
            using (env)
            {
                editor.SetContent("function a() {\n  b();\n  c();\n}\nx = 1;\ny = 2;\n");
                editor.SetCaret(editor.Text.IndexOf("y = 2", StringComparison.Ordinal));
                TestUi.Settle();
                using WriteableBitmap frame = Shots.Capture(host);
                FoldingMargin margin = editor.Folding.Margin!;
                Point origin = margin.TranslatePoint(new Point(0, 0), host)!.Value;
                var view = editor.Editor.TextArea.TextView;
                int Row(int line) => (int)(origin.Y + view.GetVisualTopByDocumentLine(line) - view.ScrollOffset.Y + view.DefaultLineHeight / 2);
                int column = (int)(origin.X + margin.Bounds.Width / 2);
                Color background = PixelAt(frame, column + 3, Row(6));
                Color expected = Quiet(editor);
                Assert.True(Difference(expected, background) > 60, "the quiet colour cannot be told from the background in " + theme);
                // The line beside the lines inside the block and the left edge of the box on the first line.
                Color line = PixelAt(frame, column, Row(2));
                Assert.True(Difference(expected, line) <= 12, $"line {line} is not the theme colour {expected} in {theme}");
                int edge = Enumerable.Range((int)origin.X, column - (int)origin.X).First(x => Difference(PixelAt(frame, x, Row(1)), background) > 60);
                Color box = PixelAt(frame, edge, Row(1));
                Assert.True(Difference(expected, box) <= 12, $"box {box} is not the theme colour {expected} in {theme}");
            }
        }
    }

    // The pixels of the first line of the margin that differ from its background.
    private static HashSet<(int X, int Y)> Drawn(WriteableBitmap frame, FoldingMargin margin, Window host, ScriptEditorControl editor, out int total)
    {
        Point origin = margin.TranslatePoint(new Point(0, 0), host)!.Value;
        var view = editor.Editor.TextArea.TextView;
        int top = (int)(origin.Y + view.GetVisualTopByDocumentLine(1) - view.ScrollOffset.Y);
        int bottom = (int)(origin.Y + view.GetVisualTopByDocumentLine(2) - view.ScrollOffset.Y);
        int below = (int)(origin.Y + view.GetVisualTopByDocumentLine(7) - view.ScrollOffset.Y);
        Color background = PixelAt(frame, (int)origin.X, below);
        var set = new HashSet<(int, int)>();
        total = 0;
        for (int y = top; y < bottom; y++)
        {
            for (int x = (int)origin.X; x < (int)(origin.X + margin.Bounds.Width); x++)
            {
                int difference = Difference(PixelAt(frame, x, y), background);
                if (difference > 60) set.Add((x, y));
                total += difference;
            }
        }
        return set;
    }

    [AvaloniaTheory]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(14)]
    [InlineData(24)]
    [InlineData(30)]
    public void The_box_of_the_block_with_the_caret_is_the_box_of_the_margin_at_any_font_size(int points)
    {
        var (env, host, editor) = Open("dark", options => options with { ScriptFontSize = points });
        using (env)
        {
            editor.SetContent("function a() {\n  b();\n  c();\n}\nx = 1;\ny = 2;\n");
            FoldingMargin margin = editor.Folding.Margin!;

            // The caret outside every block: only the margin draws.
            editor.SetCaret(editor.Text.IndexOf("y = 2", StringComparison.Ordinal));
            TestUi.Settle();
            HashSet<(int X, int Y)> alone;
            int quiet;
            using (WriteableBitmap frame = Shots.Capture(host)) alone = Drawn(frame, margin, host, editor, out quiet);
            Assert.NotEmpty(alone);

            // The caret inside: the guide draws over it, so it must brighten the same strokes and add none (one box, not two).
            editor.SetCaret(editor.Text.IndexOf("b();", StringComparison.Ordinal));
            TestUi.Settle();
            HashSet<(int X, int Y)> guided;
            int bright;
            using (WriteableBitmap frame = Shots.Capture(host)) guided = Drawn(frame, margin, host, editor, out bright);
            Assert.True(bright > quiet, "the guide drew nothing at " + points + " pt");
            Assert.True(guided.SetEquals(alone), $"at {points} pt the guide's strokes differ from the margin's: only in the guide {string.Join(' ', guided.Except(alone).Take(8))}, only in the margin {string.Join(' ', alone.Except(guided).Take(8))}");
        }
    }

    [AvaloniaFact]
    public void A_refresh_that_makes_a_fold_cover_the_caret_opens_it()
    {
        var (env, _, editor) = Open();
        using (env)
        {
            const string text = "function f() {\n  if (a) {\n    b();\n  }\n  c();\n}\n";
            editor.SetContent(text);
            Assert.Equal(2, editor.Folding.Count);
            FoldingSection inner = editor.Folding.Sections[1];
            inner.IsFolded = true;
            // The caret sits right before the "}" the block closes with; deleting that "}" lets the block close at the function's.
            int close = inner.EndOffset;
            editor.SetCaret(close);
            Assert.True(editor.Folding.FoldedCount == 1);
            editor.Editor.Document.Remove(close, 1);
            editor.UpdateFoldsNow();
            Assert.Equal(close, editor.Editor.CaretOffset);
            Assert.DoesNotContain(editor.Folding.Sections, section => section.IsFolded && section.StartOffset < close && close < section.EndOffset);
            Assert.True(IsShown(editor, editor.CaretLine));
        }
    }

    private const string Nested = "function f() {\n  if (a) {\n    b();\n  }\n}\n";

    [AvaloniaFact]
    public void Fold_at_the_caret_picks_the_block_that_starts_on_the_line_first()
    {
        var (env, _, editor) = Open();
        using (env)
        {
            editor.SetContent(Nested);
            foreach (int caret in new[] { Nested.IndexOf("if (a)", StringComparison.Ordinal), Nested.IndexOf(" {\n    b", StringComparison.Ordinal), Nested.IndexOf("{\n    b", StringComparison.Ordinal) + 1, Nested.IndexOf("{\n    b", StringComparison.Ordinal) + 2 })
            {
                editor.Folding.UnfoldAll();
                Assert.True(editor.Folding.FoldAt(caret), "caret " + caret);
                Assert.Equal([false, true], editor.Folding.Sections.Select(section => section.IsFolded).ToArray());
            }
            // Folded already: the next one out is the function.
            Assert.True(editor.Folding.FoldAt(Nested.IndexOf("if (a)", StringComparison.Ordinal)));
            Assert.Equal([true, true], editor.Folding.Sections.Select(section => section.IsFolded).ToArray());

            // A body line folds the innermost block around it; the function's own line folds the function.
            editor.Folding.UnfoldAll();
            Assert.True(editor.Folding.FoldAt(Nested.IndexOf("b();", StringComparison.Ordinal)));
            Assert.Equal([false, true], editor.Folding.Sections.Select(section => section.IsFolded).ToArray());
            editor.Folding.UnfoldAll();
            Assert.True(editor.Folding.FoldAt(Nested.IndexOf("function", StringComparison.Ordinal) + 3));
            Assert.Equal([true, false], editor.Folding.Sections.Select(section => section.IsFolded).ToArray());
        }
    }

    [AvaloniaFact]
    public void The_key_folds_the_block_that_starts_on_the_caret_line()
    {
        var (env, host, editor) = Open();
        using (env)
        {
            editor.SetContent(Nested);
            editor.FocusText();
            editor.SetCaret(Nested.IndexOf("if (a)", StringComparison.Ordinal));
            TestUi.PressKey(host, Key.OemOpenBrackets, RawInputModifiers.Control | RawInputModifiers.Shift);
            Assert.Equal([false, true], editor.Folding.Sections.Select(section => section.IsFolded).ToArray());
        }
    }

    [AvaloniaFact]
    public void The_block_with_the_caret_is_found_from_every_place_of_its_lines()
    {
        var (env, _, editor) = Open();
        using (env)
        {
            editor.SetContent(Nested);
            var guide = editor.Folding.Guide!;
            FoldingSection function = editor.Folding.Sections[0];
            FoldingSection inner = editor.Folding.Sections[1];
            void Check(int caret, FoldingSection? expected)
            {
                editor.SetCaret(caret);
                Assert.Same(expected, guide.CaretBlock());
            }
            Check(0, function);
            Check(Nested.IndexOf("{\n  if", StringComparison.Ordinal) + 1, function);
            Check(Nested.IndexOf("if (a)", StringComparison.Ordinal), inner);
            Check(Nested.IndexOf("b();", StringComparison.Ordinal), inner);
            // The closing "}" at the start of its line belongs to the block it closes.
            Check(Nested.LastIndexOf('}'), function);
            Check(Nested.Length, null);
            inner.IsFolded = true;
            Check(Nested.IndexOf("if (a)", StringComparison.Ordinal), function);
        }
    }

    [AvaloniaFact]
    public void Looking_for_the_block_with_the_caret_stays_fast_with_thousands_of_folds()
    {
        var (env, _, editor) = Open();
        using (env)
        {
            string big = string.Concat(Enumerable.Repeat(ThreeFunctions, 1000));
            editor.SetContent(big);
            Assert.Equal(4000, editor.Folding.Count);
            var guide = editor.Folding.Guide!;
            editor.SetCaret(big.Length - 20);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 2000; i++) Assert.NotNull(guide.CaretBlock());
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "took " + watch.Elapsed);
        }
    }

    [AvaloniaFact]
    public void Folding_is_off_by_default_and_the_option_switches_it_on_and_off_at_run_time()
    {
        // Open() switches the option on; this test starts from the program's own defaults.
        Assert.False(RcOptions.Defaults.ScriptFolding);
        var env = new TestEnvironment("dark");
        using (env)
        {
            Assert.False(env.Options.ScriptFolding);
            var editor = new ScriptEditorControl(env.Services, ScriptEditorMode.Script);
            Window host = env.Show(new Window { Content = editor }, 700, 480);
            editor.SetContent(ThreeFunctions);
            Assert.False(editor.Folding.Enabled);
            Assert.Equal(0, editor.Folding.Count);
            Assert.Null(editor.Folding.Margin);
            Assert.Null(editor.Folding.Guide);
            Assert.Equal(17, VisibleLines(editor));

            // On, as the options window does it: the manager and margin come, and the blocks are read within the debounce.
            env.SetOptions(options => options with { ScriptFolding = true });
            Assert.True(editor.Folding.Enabled);
            Assert.NotNull(editor.Folding.Margin);
            TestUi.WaitUntil(() => editor.Folding.Count == 4, what: "the folds");
            editor.Folding.FoldAll();
            TestUi.Settle();
            Assert.Equal(6, VisibleLines(editor));

            // Off: the margin and the manager go, and everything folded is shown again.
            env.SetOptions(options => options with { ScriptFolding = false });
            Assert.False(editor.Folding.Enabled);
            Assert.Equal(0, editor.Folding.Count);
            Assert.Null(editor.Folding.Margin);
            Assert.Null(editor.Folding.Guide);
            Assert.Equal(17, VisibleLines(editor));
            Assert.Equal(ThreeFunctions, editor.Text);

            // The keys do nothing while it is off.
            editor.FocusText();
            TestUi.PressKey(host, Key.D0, RawInputModifiers.Alt);
            TestUi.PressKey(host, Key.OemOpenBrackets, RawInputModifiers.Control | RawInputModifiers.Shift);
            Assert.Equal(0, editor.Folding.FoldedCount);
            Assert.Equal(17, VisibleLines(editor));
        }
    }

    // Whether an offset is inside text a folded block hides.
    private static bool IsHidden(ScriptEditorControl editor, int offset) =>
        editor.Folding.Sections.Any(section => section.IsFolded && offset > section.StartOffset && offset < section.EndOffset);

    [AvaloniaFact]
    public void A_caret_added_on_the_line_below_never_lands_in_folded_text()
    {
        var (env, host, editor) = Open();
        using (env)
        {
            editor.SetContent(ThreeFunctions);
            editor.Folding.Sections[1].IsFolded = true;
            editor.FocusText();
            editor.SetCaret(Offset("function onTimeout"));
            Assert.Equal(1, editor.Folding.FoldedCount);
            TestUi.PressKey(host, Key.Down, RawInputModifiers.Control | RawInputModifiers.Alt);
            Assert.Equal(1, editor.Carets.Count);
            Assert.All(editor.Carets.Ranges, range =>
            {
                Assert.False(IsHidden(editor, range.Anchor));
                Assert.False(IsHidden(editor, range.Caret));
            });
            Assert.Equal(0, editor.Folding.FoldedCount);
            Assert.Equal(ThreeFunctions, editor.Text);
        }
    }

    [AvaloniaFact]
    public void The_next_occurrence_of_the_selected_word_opens_the_fold_that_hides_it()
    {
        var (env, host, editor) = Open();
        using (env)
        {
            const string text = "function a() {\n  foo = 1;\n}\nfoo = 2;";
            editor.SetContent(text);
            editor.Folding.Sections[0].IsFolded = true;
            editor.FocusText();
            editor.SetCaret(text.LastIndexOf("foo", StringComparison.Ordinal) + 1);
            TestUi.PressKey(host, Key.D, RawInputModifiers.Control);
            TestUi.PressKey(host, Key.D, RawInputModifiers.Control);
            Assert.Equal(1, editor.Carets.Count);
            Assert.All(editor.Carets.Ranges, range => Assert.False(IsHidden(editor, range.Caret)));
            Assert.Equal(0, editor.Folding.FoldedCount);
        }
    }

    [AvaloniaFact]
    public void An_extra_caret_added_with_alt_click_into_folded_text_opens_the_fold()
    {
        var (env, _, editor) = Open();
        using (env)
        {
            editor.SetContent(ThreeFunctions);
            editor.Folding.Sections[0].IsFolded = true;
            editor.Carets.Add(Offset("this.y"), Offset("this.y"));
            Assert.Equal(0, editor.Folding.FoldedCount);
        }
    }

    [AvaloniaFact]
    public async Task Folding_with_a_key_closes_the_completion_signature_and_hover_popups()
    {
        var (env, host, editor) = Open();
        using (env)
        {
            await ApiDefinitionCatalog.WhenLoadedAsync();
            const string text = "function a() {\n  echo(1);\n}\n\nec";
            editor.SetContent(text);
            editor.FocusText();
            editor.SetCaret(text.LastIndexOf("ec", StringComparison.Ordinal) + 2);
            editor.RequestCompletion();
            Assert.True(editor.IsCompletionOpen);
            TestUi.PressKey(host, Key.D0, RawInputModifiers.Alt);
            Assert.False(editor.IsCompletionOpen);

            Assert.True(editor.ShowHover(text.IndexOf("echo", StringComparison.Ordinal) + 1));
            Assert.True(editor.IsHoverOpen);
            TestUi.PressKey(host, Key.D0, RawInputModifiers.Alt | RawInputModifiers.Shift);
            Assert.False(editor.IsHoverOpen);

            editor.SetCaret(text.LastIndexOf("ec", StringComparison.Ordinal) + 2);
            editor.RequestCompletion();
            Assert.True(editor.IsCompletionOpen);
            TestUi.PressKey(host, Key.OemOpenBrackets, RawInputModifiers.Control | RawInputModifiers.Shift);
            Assert.False(editor.IsCompletionOpen);
        }
    }

    [AvaloniaFact]
    public async Task Clicking_in_the_fold_margin_closes_an_open_completion_list()
    {
        var (env, host, editor) = Open();
        using (env)
        {
            await ApiDefinitionCatalog.WhenLoadedAsync();
            const string text = "function a() {\n  echo(1);\n}\n\nec";
            editor.SetContent(text);
            editor.FocusText();
            editor.SetCaret(text.LastIndexOf("ec", StringComparison.Ordinal) + 2);
            editor.RequestCompletion();
            Assert.True(editor.IsCompletionOpen);
            FoldingMargin margin = editor.Folding.Margin!;
            Point point = margin.TranslatePoint(new Point(margin.Bounds.Width / 2, 9), host)!.Value;
            host.MouseDown(point, MouseButton.Left);
            host.MouseUp(point, MouseButton.Left);
            TestUi.Settle();
            Assert.False(editor.IsCompletionOpen);
        }
    }

    [AvaloniaFact]
    public void Pictures()
    {
        foreach (string theme in new[] { "dark", "catppuccin", "light" })
        {
            var (env, host, editor) = Open(theme);
            using (env)
            {
                editor.SetContent(ThreeFunctions);
                editor.Folding.Sections[1].IsFolded = true;
                editor.SetCaret(Offset("this.y"));
                TestUi.Settle();
                Shots.Save(host, "folding-" + theme);
            }
        }
    }
}
