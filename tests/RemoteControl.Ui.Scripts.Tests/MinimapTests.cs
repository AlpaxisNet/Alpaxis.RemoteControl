using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using RemoteControl.Core;
using RemoteControl.Scripting;
using RemoteControl.Ui.TestKit;

namespace RemoteControl.Ui.Scripts.Tests;

public sealed class MinimapTests
{
    private static Diagnostic At(int line, DiagnosticSeverity severity = DiagnosticSeverity.Error, string message = "m") => new(severity, line, 1, message);

    // Offsets in these tests are line numbers: line n starts at offset n.
    private static IReadOnlyList<MinimapMark> Build(IReadOnlyList<Diagnostic> diagnostics, int lineCount, double height) =>
        MinimapMarks.Build(diagnostics, offset => offset, lineCount, height);

    [Fact]
    public void An_error_on_the_first_line_is_at_the_top_and_at_least_two_pixels_high()
    {
        IReadOnlyList<MinimapMark> marks = Build([At(1)], 100, 200);
        MinimapMark mark = Assert.Single(marks);
        Assert.Equal(0, mark.Top);
        Assert.True(mark.Height >= 2);
        Assert.Equal(DiagnosticSeverity.Error, mark.Severity);
        Assert.Equal(1, mark.FirstLine);
        Assert.Equal(1, mark.Count);
    }

    [Fact]
    public void An_error_on_the_last_line_stays_inside_the_map()
    {
        MinimapMark mark = Assert.Single(Build([At(100)], 100, 200));
        Assert.True(mark.Top + mark.Height <= 200);
        Assert.True(mark.Top >= 198 - 0.001 - 2);
    }

    [Fact]
    public void Marks_are_as_tall_as_their_severity_needs_and_not_taller_than_eight_pixels()
    {
        // A short script on a tall map: a line is 133 pixels, a mark is capped.
        Assert.Equal(8, Assert.Single(Build([At(2)], 3, 400)).Height);
        // 100 lines on 200 pixels: a line is 2 pixels, an error gets 4, a warning 3 and an information 2.
        Assert.Equal(4, Assert.Single(Build([At(50)], 100, 200)).Height);
        Assert.Equal(3, Assert.Single(Build([At(50, DiagnosticSeverity.Warning)], 100, 200)).Height);
        Assert.Equal(2, Assert.Single(Build([At(50, DiagnosticSeverity.Info)], 100, 200)).Height);
    }

    [Fact]
    public void A_mark_is_centred_on_its_line()
    {
        MinimapMark mark = Assert.Single(Build([At(51)], 100, 400));
        Assert.Equal(50.5 / 100 * 400, mark.Top + mark.Height / 2, 3);
    }

    [Fact]
    public void Diagnostics_a_pixel_apart_are_one_mark_because_a_bucket_is_as_tall_as_a_mark()
    {
        // 192 lines on 192 pixels: lines 10 and 11 are one pixel apart and share a four pixel bucket.
        MinimapMark mark = Assert.Single(Build([At(10), At(11, DiagnosticSeverity.Warning)], 192, 192));
        Assert.Equal(2, mark.Count);
        Assert.Equal(DiagnosticSeverity.Error, mark.Severity);
        Assert.Equal(2, Build([At(10), At(40)], 192, 192).Count);
    }

    [Fact]
    public void An_error_and_a_warning_on_the_same_pixel_row_are_one_mark_and_the_error_wins()
    {
        IReadOnlyList<MinimapMark> marks = Build([At(10, DiagnosticSeverity.Warning), At(10, DiagnosticSeverity.Error)], 100, 200);
        MinimapMark mark = Assert.Single(marks);
        Assert.Equal(DiagnosticSeverity.Error, mark.Severity);
        Assert.Equal(2, mark.Count);
        Assert.Equal(10, mark.FirstLine);
    }

    [Fact]
    public void The_line_of_a_merged_mark_is_the_first_line_with_its_worst_severity()
    {
        // 1000 lines on 100 px: ten lines share a pixel row.
        IReadOnlyList<MinimapMark> marks = Build([At(101, DiagnosticSeverity.Warning), At(105, DiagnosticSeverity.Error), At(107, DiagnosticSeverity.Error)], 1000, 100);
        MinimapMark mark = Assert.Single(marks);
        Assert.Equal(DiagnosticSeverity.Error, mark.Severity);
        Assert.Equal(105, mark.FirstLine);
        Assert.Equal(3, mark.Count);
    }

    [Fact]
    public void Marks_come_in_order_from_the_top()
    {
        IReadOnlyList<MinimapMark> marks = Build([At(80, DiagnosticSeverity.Warning), At(5), At(40, DiagnosticSeverity.Info)], 100, 200);
        Assert.Equal(3, marks.Count);
        Assert.Equal(new[] { 5, 40, 80 }, marks.Select(mark => mark.FirstLine));
        Assert.True(marks.Zip(marks.Skip(1), (a, b) => a.Top <= b.Top).All(ordered => ordered));
    }

    [Fact]
    public void Without_diagnostics_there_are_no_marks()
    {
        Assert.Empty(Build([], 100, 200));
        Assert.Empty(Build([At(3)], 0, 200));
        Assert.Empty(Build([At(3)], 100, 0));
    }

    [Fact]
    public void A_hundred_thousand_diagnostics_make_at_most_one_mark_per_pixel_row()
    {
        var diagnostics = new List<Diagnostic>();
        for (int index = 0; index < 100_000; index++) diagnostics.Add(At(1 + index % 5000, (DiagnosticSeverity)(index % 3)));
        var watch = Stopwatch.StartNew();
        IReadOnlyList<MinimapMark> marks = Build(diagnostics, 5000, 400);
        watch.Stop();
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "took " + watch.Elapsed);
        Assert.InRange(marks.Count, 1, 100);
        Assert.Equal(100_000, marks.Sum(mark => mark.Count));
        Assert.All(marks, mark => Assert.True(mark.Top + mark.Height <= 400 + 0.001));
    }

    [Fact]
    public void A_diagnostic_past_the_end_of_the_text_is_clamped()
    {
        IReadOnlyList<MinimapMark> marks = Build([At(5000), At(-20, DiagnosticSeverity.Warning)], 100, 200);
        Assert.Equal(2, marks.Count);
        Assert.Equal(1, marks[0].FirstLine);
        Assert.Equal(100, marks[1].FirstLine);
        Assert.All(marks, mark => Assert.InRange(mark.Top + mark.Height, 0, 200.001));
    }

    [Fact]
    public void A_line_lookup_that_throws_does_not_throw_out_of_the_build()
    {
        IReadOnlyList<MinimapMark> marks = MinimapMarks.Build([At(1)], _ => throw new InvalidOperationException("bad"), 100, 200);
        Assert.Empty(marks);
    }

    // ---- the view -------------------------------------------------------------------------------------------------------------

    // The editor's own analysis is off unless a test asks for it: it starts from a timer (180 ms of real time), so on a slow machine it
    // would run in the middle of a test and replace the marks the test set by hand with its own (a click then hit a mark).
    private static (TestEnvironment Env, Window Host, ScriptEditorControl Editor) Open(string? theme = null, Func<RcOptions, RcOptions>? options = null, int height = 480, bool analysis = false)
    {
        RcOptions Base(RcOptions o) => analysis ? o with { Minimap = true } : o with { Minimap = true, ScriptDiagnostics = false, Lsp = false };
        var env = new TestEnvironment(theme, options is null ? Base : (o => options(Base(o))));
        var editor = new ScriptEditorControl(env.Services, ScriptEditorMode.Script);
        var host = env.Show(new Window { Content = editor }, 700, height);
        return (env, host, editor);
    }

    private static Color PixelAt(WriteableBitmap bitmap, int x, int y)
    {
        using ILockedFramebuffer buffer = bitmap.Lock();
        var bytes = new byte[4];
        Marshal.Copy(buffer.Address + y * buffer.RowBytes + x * 4, bytes, 0, 4);
        return buffer.Format == PixelFormat.Rgba8888 ? Color.FromArgb(bytes[3], bytes[0], bytes[1], bytes[2]) : Color.FromArgb(bytes[3], bytes[2], bytes[1], bytes[0]);
    }

    private static int Difference(Color a, Color b) => Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);

    private static Point OriginOf(Window host, MinimapView minimap) => minimap.TranslatePoint(default, host) ?? throw new InvalidOperationException("The minimap is not shown.");

    private static void Load(ScriptEditorControl editor, string text)
    {
        editor.SetContent(text);
        TestUi.Settle();
    }

    private static string Lines(int count) => string.Concat(Enumerable.Range(1, count).Select(index => "x" + index + " = " + index + ";\n"));

    private static string Functions(int count) => string.Concat(Enumerable.Range(1, count).Select(index =>
        "function onFunction" + index + "() {\n  // handler " + index + "\n  this.value = " + index + ";\n  if (this.value > 2) {\n    echo(\"value \" @ " + index + ");\n  }\n  setTimer(1);\n}\n\n"));

    private static Diagnostic On(ScriptEditorControl editor, int line, DiagnosticSeverity severity, string message = "problem") =>
        new(severity, editor.Editor.Document.GetLineByNumber(line).Offset, 1, message);

    // The distinct colours of the bars of some lines, read on the first row of each line (a bar is 1.5 pixels high, so that row is whole).
    private static HashSet<Color> BarColors(WriteableBitmap frame, Point origin, IEnumerable<int> lines, int columns)
    {
        var colors = new HashSet<Color>();
        foreach (int line in lines)
            for (int column = 2; column < 2 + columns; column++)
            {
                Color pixel = PixelAt(frame, (int)origin.X + column, (int)origin.Y + (line - 1) * 2);
                colors.Add(pixel);
            }
        return colors;
    }

    [AvaloniaFact]
    public void Bars_are_drawn_in_the_colours_of_the_highlighting()
    {
        var (env, host, editor) = Open("catppuccin");
        using (env)
        {
            editor.SetContent("if (a) { b(); }\n\"a string of text here\"\n// a comment of some length\n");
            MinimapView minimap = editor.Minimap;
            using WriteableBitmap frame = Shots.Capture(host);
            Point origin = OriginOf(host, minimap);
            Color background = PixelAt(frame, (int)origin.X + 90, (int)origin.Y + 100);
            HashSet<Color> colors = BarColors(frame, origin, [1, 2, 3], 20);
            colors.RemoveWhere(color => Difference(color, background) < 12);
            Assert.True(colors.Count >= 3, "colours: " + colors.Count);
            // The string line and the comment line are not the same colour.
            Color stringColor = PixelAt(frame, (int)origin.X + 10, (int)origin.Y + 2);
            Color commentColor = PixelAt(frame, (int)origin.X + 10, (int)origin.Y + 4);
            Assert.True(Difference(stringColor, commentColor) > 20);
        }
    }

    [AvaloniaFact]
    public void Without_highlighting_all_bars_are_one_colour()
    {
        var (env, host, editor) = Open("catppuccin", options => options with { SyntaxHighlighting = false });
        using (env)
        {
            editor.SetContent("if (a) { b(); }\n\"a string of text here\"\n// a comment of some length\n");
            using WriteableBitmap frame = Shots.Capture(host);
            Point origin = OriginOf(host, editor.Minimap);
            Color background = PixelAt(frame, (int)origin.X + 90, (int)origin.Y + 100);
            HashSet<Color> colors = BarColors(frame, origin, [1, 2, 3], 14);
            colors.RemoveWhere(color => Difference(color, background) < 12);
            Assert.Single(colors);
        }
    }

    [AvaloniaFact]
    public void A_configuration_text_and_a_large_text_draw_grey_bars()
    {
        var env = new TestEnvironment("catppuccin", options => options with { Minimap = true });
        using (env)
        {
            var editor = new ScriptEditorControl(env.Services, ScriptEditorMode.Configuration);
            Window host = env.Show(new Window { Content = editor }, 700, 480);
            editor.SetContent("; a comment line\nkey=value\n");
            using WriteableBitmap frame = Shots.Capture(host);
            Point origin = OriginOf(host, editor.Minimap);
            Color background = PixelAt(frame, (int)origin.X + 90, (int)origin.Y + 100);
            HashSet<Color> colors = BarColors(frame, origin, [1, 2], 10);
            colors.RemoveWhere(color => Difference(color, background) < 12);
            Assert.Single(colors);
            Assert.Null(editor.Minimap.SyntaxColors);
        }
    }

    [AvaloniaFact]
    public void A_highlighter_that_fails_draws_grey_bars_and_does_not_throw()
    {
        var (env, host, editor) = Open("catppuccin");
        using (env)
        {
            editor.SetContent("if (a) { b(); }\n\"a string of text here\"\n");
            editor.Minimap.SyntaxColors = _ => throw new InvalidOperationException("bad theme");
            using WriteableBitmap frame = Shots.Capture(host);
            Point origin = OriginOf(host, editor.Minimap);
            Color background = PixelAt(frame, (int)origin.X + 90, (int)origin.Y + 100);
            HashSet<Color> colors = BarColors(frame, origin, [1, 2], 14);
            colors.RemoveWhere(color => Difference(color, background) < 12);
            Assert.Single(colors);
        }
    }

    [AvaloniaFact]
    public void The_coloured_runs_kept_are_the_lines_drawn_and_no_more()
    {
        var (env, host, editor) = Open();
        using (env)
        {
            Load(editor, Functions(600));
            using (Shots.Capture(host)) { }
            int fits = (int)(editor.Minimap.Bounds.Height / MinimapView.LineHeight) + 2;
            Assert.InRange(editor.Minimap.CachedLines, 1, fits);
            editor.Minimap.ScrollEditorTo(editor.Editor.ExtentHeight / 2);
            using (Shots.Capture(host)) { }
            Assert.InRange(editor.Minimap.CachedLines, 1, fits);
            editor.Minimap.ScrollEditorTo(editor.Editor.ExtentHeight);
            using (Shots.Capture(host)) { }
            Assert.InRange(editor.Minimap.CachedLines, 1, fits);
        }
    }

    [AvaloniaFact]
    public void Errors_and_warnings_are_marked_in_the_strip_over_the_whole_script_and_ticked_at_their_lines()
    {
        var (env, host, editor) = Open("catppuccin");
        using (env)
        {
            Load(editor, Lines(120));
            MinimapView minimap = editor.Minimap;
            minimap.Diagnostics = [On(editor, 30, DiagnosticSeverity.Error), On(editor, 90, DiagnosticSeverity.Warning)];
            using WriteableBitmap frame = Shots.Capture(host);
            Point origin = OriginOf(host, minimap);
            IReadOnlyList<MinimapMark> marks = minimap.Marks;
            Assert.Equal(2, marks.Count);
            // A script that fits the map is on the strip at the scale of its bars: a mark is level with the bar of its line.
            Assert.Equal(29 * 2 + 1, marks[0].Top + marks[0].Height / 2, 3);
            Assert.Equal(89 * 2 + 1, marks[1].Top + marks[1].Height / 2, 3);
            int strip = (int)(origin.X + minimap.Bounds.Width - 4);
            Assert.True(Difference(PixelAt(frame, strip, (int)(origin.Y + marks[0].Top) + 1), DiagnosticsRenderer.ErrorColor) < 12);
            Assert.True(Difference(PixelAt(frame, strip, (int)(origin.Y + marks[1].Top) + 1), DiagnosticsRenderer.WarningColor) < 12);
            // A short script is on the map from its top: a line is 2 pixels, and its tick is 3 pixels at the left of its bar.
            Assert.True(Difference(PixelAt(frame, (int)origin.X + 1, (int)origin.Y + 29 * 2), DiagnosticsRenderer.ErrorColor) < 12);
            Assert.True(Difference(PixelAt(frame, (int)origin.X + 1, (int)origin.Y + 89 * 2), DiagnosticsRenderer.WarningColor) < 12);
            Assert.False(Difference(PixelAt(frame, (int)origin.X + 1, (int)origin.Y + 50 * 2), DiagnosticsRenderer.ErrorColor) < 12);
        }
    }

    [AvaloniaFact]
    public void The_strip_shows_the_whole_script_even_when_the_map_shows_a_slice()
    {
        var (env, host, editor) = Open("catppuccin");
        using (env)
        {
            Load(editor, Lines(1200));
            MinimapView minimap = editor.Minimap;
            minimap.Diagnostics = [On(editor, 10, DiagnosticSeverity.Error), On(editor, 800, DiagnosticSeverity.Warning), On(editor, 1190, DiagnosticSeverity.Error)];
            editor.Minimap.ScrollEditorTo(editor.Editor.ExtentHeight / 2);
            using WriteableBitmap frame = Shots.Capture(host);
            Point origin = OriginOf(host, minimap);
            IReadOnlyList<MinimapMark> marks = minimap.Marks;
            Assert.Equal(3, marks.Count);
            double height = minimap.Bounds.Height;
            int lineCount = editor.Editor.Document.LineCount;
            Assert.Equal(9.5 / lineCount * height, marks[0].Top + marks[0].Height / 2, 3);
            Assert.Equal(799.5 / lineCount * height, marks[1].Top + marks[1].Height / 2, 3);
            Assert.True(marks[2].Top + marks[2].Height <= height + 0.001);
            int strip = (int)(origin.X + minimap.Bounds.Width - 4);
            Assert.True(Difference(PixelAt(frame, strip, (int)(origin.Y + marks[0].Top) + 1), DiagnosticsRenderer.ErrorColor) < 12);
            Assert.True(Difference(PixelAt(frame, strip, (int)(origin.Y + marks[1].Top) + 1), DiagnosticsRenderer.WarningColor) < 12);
        }
    }

    [AvaloniaFact]
    public void Pressing_a_mark_goes_to_its_line_and_opens_the_fold_that_hides_it()
    {
        var (env, host, editor) = Open(options: o => o with { ScriptFolding = true });
        using (env)
        {
            Load(editor, Functions(40));
            int line = 8 * 9 + 5;
            editor.Folding.FoldAll();
            Assert.True(editor.Folding.FoldedCount > 0);
            MinimapView minimap = editor.Minimap;
            minimap.Diagnostics = [On(editor, line, DiagnosticSeverity.Error)];
            using (Shots.Capture(host)) { }
            MinimapMark mark = Assert.Single(minimap.Marks);
            TestUi.MouseDown(minimap, new Point(minimap.Bounds.Width - 4, mark.Top + 1));
            TestUi.MouseUp(minimap, new Point(minimap.Bounds.Width - 4, mark.Top + 1));
            Assert.Equal(line, editor.CaretLine);
            var view = editor.Editor.TextArea.TextView;
            view.EnsureVisualLines();
            Assert.NotNull(view.GetVisualLine(line));
        }
    }

    [AvaloniaFact]
    public async Task Marks_set_by_hand_are_not_replaced_by_the_editors_own_analysis_while_time_passes()
    {
        var (env, host, editor) = Open();
        using (env)
        {
            Load(editor, Lines(600));
            editor.Minimap.Diagnostics = [On(editor, 5, DiagnosticSeverity.Error)];
            // Longer than the analysis delay: a timer that was left on would have run and replaced the marks by its own.
            await Task.Delay(EditorLimits.AnalysisDelayMilliseconds * 3);
            TestUi.Settle();
            Assert.Single(editor.Minimap.Marks);
            using (Shots.Capture(host)) { }
            Assert.Single(editor.Minimap.Marks);
        }
    }

    [AvaloniaFact]
    public void Pressing_elsewhere_scrolls_there_as_before_and_leaves_the_caret()
    {
        var (env, host, editor) = Open();
        using (env)
        {
            Load(editor, Lines(600));
            MinimapView minimap = editor.Minimap;
            minimap.Diagnostics = [On(editor, 5, DiagnosticSeverity.Error)];
            using (Shots.Capture(host)) { }
            int caret = editor.Editor.CaretOffset;
            TestUi.MouseDown(minimap, new Point(30, minimap.Bounds.Height * 0.75));
            TestUi.MouseUp(minimap, new Point(30, minimap.Bounds.Height * 0.75));
            Assert.True(editor.Editor.VerticalOffset > editor.Editor.ExtentHeight / 4);
            Assert.Equal(caret, editor.Editor.CaretOffset);
            // A press on the strip away from a mark scrolls too.
            editor.Minimap.ScrollEditorTo(0);
            TestUi.MouseDown(minimap, new Point(minimap.Bounds.Width - 4, minimap.Bounds.Height * 0.75));
            TestUi.MouseUp(minimap, new Point(minimap.Bounds.Width - 4, minimap.Bounds.Height * 0.75));
            Assert.True(editor.Editor.VerticalOffset > editor.Editor.ExtentHeight / 4);
            Assert.Equal(caret, editor.Editor.CaretOffset);
        }
    }

    [AvaloniaFact]
    public void The_tool_tip_of_a_mark_names_the_severity_and_the_first_message_and_the_count()
    {
        var (env, host, editor) = Open();
        using (env)
        {
            Load(editor, Lines(120));
            MinimapView minimap = editor.Minimap;
            minimap.Diagnostics =
            [
                On(editor, 40, DiagnosticSeverity.Warning, "careful"),
                On(editor, 70, DiagnosticSeverity.Error, "broken here"),
                On(editor, 70, DiagnosticSeverity.Error, "also broken"),
            ];
            using (Shots.Capture(host)) { }
            IReadOnlyList<MinimapMark> marks = minimap.Marks;
            Assert.Equal(2, marks.Count);
            double x = minimap.Bounds.Width - 4;
            string warning = Assert.IsType<string>(minimap.TipAt(new Point(x, marks[0].Top + 1)));
            Assert.Contains("Warning", warning);
            Assert.Contains("careful", warning);
            Assert.DoesNotContain("more", warning);
            string error = Assert.IsType<string>(minimap.TipAt(new Point(x, marks[1].Top + 1)));
            Assert.Contains("Error", error);
            Assert.Contains("broken here", error);
            Assert.Contains("1 more", error);
            Assert.Null(minimap.TipAt(new Point(x, marks[1].Top + 40)));
            Assert.Null(minimap.TipAt(new Point(20, marks[1].Top + 1)));
            // The pointer sets the tool tip of the control.
            Point inWindow = minimap.TranslatePoint(new Point(x, marks[1].Top + 1), host)!.Value;
            host.MouseMove(inWindow);
            TestUi.Settle();
            Assert.Equal(error, ToolTip.GetTip(minimap));
            host.MouseMove(minimap.TranslatePoint(new Point(20, 100), host)!.Value);
            TestUi.Settle();
            Assert.Null(ToolTip.GetTip(minimap));
        }
    }

    [AvaloniaFact]
    public async Task The_analysis_marks_the_strip_and_the_marks_go_when_the_diagnostics_are_off()
    {
        var (env, _, editor) = Open(analysis: true);
        using (env)
        {
            await ApiDefinitionCatalog.WhenLoadedAsync();
            editor.SetContent("function onCreated() {\n  if (a {\n  }\n}");
            await TestUi.WaitUntilAsync(() => editor.Minimap.Marks.Any(mark => mark.Severity == DiagnosticSeverity.Error), what: "a mark");
            env.SetOptions(options => options with { ScriptDiagnostics = false });
            Assert.Empty(editor.Minimap.Diagnostics);
            Assert.Empty(editor.Minimap.Marks);
        }
    }

    [AvaloniaFact]
    public void The_minimap_is_hidden_with_the_option_off()
    {
        var env = new TestEnvironment("catppuccin", options => options with { Minimap = false });
        using (env)
        {
            var editor = new ScriptEditorControl(env.Services, ScriptEditorMode.Script);
            env.Show(new Window { Content = editor }, 700, 480);
            Assert.False(editor.Minimap.IsVisible);
        }
    }

    // ---- marks that are easy to see ---------------------------------------------------------------------------------------------

    [AvaloniaFact]
    public void A_mark_is_a_wide_block_with_an_outline_and_the_line_has_a_tick_and_a_tint()
    {
        var (env, host, editor) = Open("catppuccin");
        using (env)
        {
            Load(editor, Lines(192));
            MinimapView minimap = editor.Minimap;
            minimap.Diagnostics = [On(editor, 60, DiagnosticSeverity.Error), On(editor, 120, DiagnosticSeverity.Warning)];
            using WriteableBitmap frame = Shots.Capture(host);
            Point origin = OriginOf(host, minimap);
            Assert.Equal(12, MinimapView.StripWidth);
            MinimapMark error = minimap.Marks[0];
            int row = (int)(origin.Y + error.Top + error.Height / 2);
            int right = (int)(origin.X + minimap.Bounds.Width);
            Color background = PixelAt(frame, (int)origin.X + 90, row + 60);
            // Ten pixels of the mark colour, inset one pixel from the strip's edges, with the editor's background around it.
            for (int x = right - 11; x <= right - 2; x++)
                Assert.True(Difference(PixelAt(frame, x, row), DiagnosticsRenderer.ErrorColor) < 12, "mark pixel " + x);
            Assert.True(Difference(PixelAt(frame, right - 12, row), background) < 6, "no outline");
            // The tick is five pixels wide and fills the bar's two pixel row.
            int barRow = (int)origin.Y + 59 * 2;
            for (int x = 0; x < 5; x++)
            {
                Assert.True(Difference(PixelAt(frame, (int)origin.X + x, barRow), DiagnosticsRenderer.ErrorColor) < 12, "tick pixel " + x);
                Assert.True(Difference(PixelAt(frame, (int)origin.X + x, barRow + 1), DiagnosticsRenderer.ErrorColor) < 12, "tick pixel " + x + " second row");
            }
            // A faint tint of the severity colour runs across the bar's row and not across the next one.
            Color tinted = PixelAt(frame, (int)origin.X + 90, barRow);
            Assert.True(tinted.R > background.R + 20, "the row is not tinted");
            Assert.True(Difference(PixelAt(frame, (int)origin.X + 90, barRow + 6), background) < 6);
            // The track of the strip shows between marks.
            Assert.True(Difference(PixelAt(frame, right - 6, row + 30), background) > 12);
        }
    }

    [AvaloniaFact]
    public void Marks_follow_an_edit_that_keeps_the_line_count_and_the_tool_tip_goes_with_a_mark()
    {
        var (env, host, editor) = Open("catppuccin");
        using (env)
        {
            Load(editor, "p\nq\nr\ns\n");
            MinimapView minimap = editor.Minimap;
            minimap.Diagnostics = [new Diagnostic(DiagnosticSeverity.Error, 4, 1, "on r")];
            using (Shots.Capture(host)) { }
            Assert.Equal(3, Assert.Single(minimap.Marks).FirstLine);
            editor.Editor.Document.Insert(0, "xxxxx");
            using (Shots.Capture(host)) { }
            Assert.Equal(1, Assert.Single(minimap.Marks).FirstLine);
            // The tool tip of a mark goes when the diagnostics are replaced.
            Point inWindow = minimap.TranslatePoint(new Point(minimap.Bounds.Width - 5, minimap.Marks[0].Top + 1), host)!.Value;
            host.MouseMove(inWindow);
            TestUi.Settle();
            Assert.NotNull(ToolTip.GetTip(minimap));
            minimap.Diagnostics = [];
            Assert.Null(ToolTip.GetTip(minimap));
        }
    }

    // ---- cache, theme, small scripts ----------------------------------------------------------------------------------------------

    [AvaloniaFact]
    public void An_edit_recolours_its_line_and_a_theme_change_recolours_the_bars()
    {
        var (env, host, editor) = Open("catppuccin");
        using (env)
        {
            Load(editor, "// a comment line of text\nif (a) { b(); }\n");
            using (Shots.Capture(host)) { }
            Point origin = OriginOf(host, editor.Minimap);
            using (WriteableBitmap before = Shots.Capture(host))
            {
                Color comment = PixelAt(before, (int)origin.X + 10, (int)origin.Y);
                // The comment becomes code: the first line is recoloured, not served from the cache.
                editor.Editor.Document.Replace(0, 2, string.Empty);
                using WriteableBitmap after = Shots.Capture(host);
                Assert.True(Difference(comment, PixelAt(after, (int)origin.X + 10, (int)origin.Y)) > 20, "the edited line kept its colour");
            }
            using WriteableBitmap dark = Shots.Capture(host);
            Color darkBar = PixelAt(dark, (int)origin.X + 3, (int)origin.Y + 2);
            env.SetOptions(options => options with { Theme = "light" });
            using WriteableBitmap light = Shots.Capture(host);
            Assert.True(Difference(darkBar, PixelAt(light, (int)origin.X + 3, (int)origin.Y + 2)) > 60, "the bars kept the old theme");
        }
    }

    [AvaloniaFact]
    public void A_script_that_fits_the_editor_has_no_box_and_a_one_line_script_draws()
    {
        var (env, host, editor) = Open();
        using (env)
        {
            Load(editor, "x = 1;");
            using (Shots.Capture(host)) { }
            Assert.False(editor.Minimap.MarkerVisible);
            editor.Minimap.Diagnostics = [new Diagnostic(DiagnosticSeverity.Error, 0, 1, "m")];
            using (Shots.Capture(host)) { }
            MinimapMark mark = Assert.Single(editor.Minimap.Marks);
            Assert.InRange(mark.Top, 0, 2);
            Load(editor, Lines(8));
            using (Shots.Capture(host)) { }
            Assert.False(editor.Minimap.MarkerVisible);
        }
    }

    // ---- the box follows folded lines -----------------------------------------------------------------------------------------------

    [AvaloniaFact]
    public void The_box_covers_the_lines_in_view_when_blocks_are_folded_and_a_fold_redraws_it()
    {
        var (env, host, editor) = Open(options: options => options with { ScriptFolding = true });
        using (env)
        {
            Load(editor, Functions(40));
            // Fold the first twenty functions only, so that the script's height no longer follows its line count.
            foreach (var section in editor.Folding.Sections.Where(section => editor.Editor.Document.GetLocation(section.StartOffset).Line <= 20 * 9)) section.IsFolded = true;
            TestUi.Settle();
            MinimapView minimap = editor.Minimap;
            using (Shots.Capture(host)) { }
            var view = editor.Editor.TextArea.TextView;
            double extent = editor.Editor.ExtentHeight;
            double page = editor.Editor.ViewportHeight;
            double total = editor.Editor.Document.LineCount * MinimapView.LineHeight;
            Assert.True(extent < editor.Editor.Document.LineCount * view.DefaultLineHeight - 100, "the folds did not shrink the text");
            // At the top the box covers the lines from the first to the last in view, at 2 pixels a line (not page / extent * total).
            int last = view.GetDocumentLineByVisualTop(page).LineNumber;
            Assert.Equal(0, minimap.MarkerTop, 1);
            Assert.InRange(minimap.MarkerHeight, last * 2 - 3, last * 2 + 3);
            Assert.True(Math.Abs(minimap.MarkerHeight - page / extent * total) > 20, "the box still follows the pixel ratio");
            // In the middle too: the box's top is level with the bar of the first line in view.
            minimap.ScrollEditorTo((extent - page) / 2);
            using (Shots.Capture(host)) { }
            double offset = editor.Editor.VerticalOffset;
            int first = view.GetDocumentLineByVisualTop(offset).LineNumber;
            int lastInView = view.GetDocumentLineByVisualTop(offset + page).LineNumber;
            double mapTop = offset / (extent - page) * Math.Max(0, total - minimap.Bounds.Height);
            Assert.InRange(minimap.MarkerTop, (first - 1) * 2 - mapTop - 2.5, (first - 1) * 2 - mapTop + 2.5);
            Assert.InRange(minimap.MarkerHeight, (lastInView - first + 1) * 2 - 3, (lastInView - first + 1) * 2 + 3);
            // Clicking centres the box even though lines are folded: it can only be as exact as a fold is tall (a folded block of nine lines is 18 pixels of map).
            foreach (double y in new[] { 120.0, 240.0, 360.0 })
            {
                TestUi.MouseDown(minimap, new Point(40, y));
                TestUi.MouseUp(minimap, new Point(40, y));
                using (Shots.Capture(host)) { }
                Assert.True(Math.Abs(minimap.MarkerTop + minimap.MarkerHeight / 2 - y) <= 10, "centre " + (minimap.MarkerTop + minimap.MarkerHeight / 2) + " for " + y);
            }
            // A fold toggled with the scroll offset unchanged redraws the minimap.
            minimap.ScrollEditorTo(0);
            using (Shots.Capture(host)) { }
            int drawn = minimap.DrawCount;
            var open = editor.Folding.Sections.First(section => section.IsFolded);
            open.IsFolded = false;
            using (Shots.Capture(host)) { }
            Assert.True(minimap.DrawCount > drawn, "a fold toggle did not redraw the minimap");
        }
    }

    // ---- one scale for the bars and the box -----------------------------------------------------------------------------------

    [AvaloniaFact]
    public void A_short_script_scrolled_to_the_end_has_its_box_over_the_last_lines()
    {
        var (env, host, editor) = Open(height: 560);
        using (env)
        {
            Load(editor, Lines(192));
            MinimapView minimap = editor.Minimap;
            double total = editor.Editor.Document.LineCount * MinimapView.LineHeight;
            Assert.True(minimap.Bounds.Height > total);
            using (Shots.Capture(host)) { }
            Assert.True(minimap.MarkerVisible);
            Assert.Equal(0, minimap.MarkerTop, 3);
            double expected = editor.Editor.ViewportHeight / editor.Editor.ExtentHeight * total;
            Assert.Equal(expected, minimap.MarkerHeight, 1);
            editor.Minimap.ScrollEditorTo(editor.Editor.ExtentHeight);
            using (Shots.Capture(host)) { }
            Assert.True(Math.Abs(minimap.MarkerTop + minimap.MarkerHeight - total) <= 1, "bottom " + (minimap.MarkerTop + minimap.MarkerHeight) + " of " + total);
            Assert.True(minimap.MarkerTop < total - 8);
        }
    }

    [AvaloniaFact]
    public void The_box_stays_inside_the_map_of_a_long_script_and_touches_both_edges()
    {
        var (env, host, editor) = Open();
        using (env)
        {
            Load(editor, Lines(5000));
            MinimapView minimap = editor.Minimap;
            double height = minimap.Bounds.Height;
            double range = editor.Editor.ExtentHeight - editor.Editor.ViewportHeight;
            string trace = "";
            for (int step = 0; step <= 20; step++)
            {
                editor.Minimap.ScrollEditorTo(range * step / 20);
                TestUi.Settle();
                trace += step + ":" + editor.Editor.VerticalOffset + "/" + editor.Editor.ExtentHeight + " ";
                using (Shots.Capture(host)) { }
                Assert.True(minimap.MarkerTop >= -0.001, "top " + minimap.MarkerTop);
                Assert.True(minimap.MarkerTop + minimap.MarkerHeight <= height + 0.001, "bottom " + (minimap.MarkerTop + minimap.MarkerHeight));
                if (step == 0) Assert.Equal(0, minimap.MarkerTop, 3);
                if (step == 20) Assert.True(Math.Abs(height - (minimap.MarkerTop + minimap.MarkerHeight)) < 1, trace + "bottom " + (minimap.MarkerTop + minimap.MarkerHeight) + " map " + height + " offset " + editor.Editor.VerticalOffset + " extent " + editor.Editor.ExtentHeight + " page " + editor.Editor.ViewportHeight + " range " + range);
            }
        }
    }

    [AvaloniaFact]
    public void Clicking_the_map_centres_the_box_on_the_pointer()
    {
        var (env, host, editor) = Open();
        using (env)
        {
            Load(editor, Lines(5000));
            MinimapView minimap = editor.Minimap;
            double height = minimap.Bounds.Height;
            using (Shots.Capture(host)) { }
            double half = minimap.MarkerHeight / 2;
            foreach (double y in new[] { half + 5, height * 0.3, height * 0.5, height * 0.8, height - half - 5 })
            {
                TestUi.MouseDown(minimap, new Point(40, y));
                TestUi.MouseUp(minimap, new Point(40, y));
                using (Shots.Capture(host)) { }
                Assert.True(Math.Abs(minimap.MarkerTop + minimap.MarkerHeight / 2 - y) <= 2, "centre " + (minimap.MarkerTop + minimap.MarkerHeight / 2) + " for " + y);
            }
        }
    }

    [Fact]
    public void The_box_geometry_is_one_scale_with_the_bars_and_its_inverse_scrolls_back()
    {
        // 192 lines fit a 490 pixel map: at the end the box is over the last lines (first line 162 of 192), not at the bottom of the map.
        (double top, double height) = MinimapView.BoxForLines(490, 384, 1, 162, 192);
        Assert.Equal(324, top, 3);
        Assert.Equal(60, height, 3);
        Assert.Equal(0, MinimapView.BoxForLines(490, 384, 0, 0, 30).Top, 3);
        // A long script: the map shows a slice from mapTop = progress * (total - map), and the box touches both edges.
        (top, height) = MinimapView.BoxForLines(480, 10000, 1, 4975, 5000);
        Assert.Equal(480, top + height, 3);
        Assert.Equal(0, MinimapView.BoxForLines(480, 10000, 0, 0, 25).Top, 3);
        // A small page gets the least box height; a tiny script is covered whole; nothing without a map.
        Assert.Equal(MinimapView.MinimumBoxHeight, MinimapView.BoxForLines(400, 10000, 0, 100, 101).Height, 3);
        Assert.Equal(6, MinimapView.BoxForLines(400, 6, 0, 0, 3).Height, 3);
        Assert.Equal((0, 0), MinimapView.BoxForLines(0, 100, 0, 0, 5));
    }

    [AvaloniaFact]
    public void Pictures_of_the_minimap()
    {
        foreach (string theme in new[] { "catppuccin", "light" })
        {
            var (env, host, editor) = Open(theme, height: 520);
            using (env)
            {
                Load(editor, Functions(14));
                int lines = editor.Editor.Document.LineCount;
                editor.Minimap.Diagnostics =
                [
                    On(editor, 12, DiagnosticSeverity.Error, "Missing ';'"),
                    On(editor, lines - 20, DiagnosticSeverity.Error, "Unexpected token"),
                    On(editor, 25, DiagnosticSeverity.Warning, "Unknown function"),
                    On(editor, 58, DiagnosticSeverity.Warning, "Unused variable"),
                    On(editor, 97, DiagnosticSeverity.Warning, "Condition always true"),
                ];
                editor.Minimap.ScrollEditorTo(editor.Editor.ExtentHeight / 2 - editor.Editor.ViewportHeight / 2);
                Shots.Save(host, "minimap-" + theme);
                editor.Minimap.ScrollEditorTo(editor.Editor.ExtentHeight);
                Shots.Save(host, "minimap-" + theme + "-end");
                // A long script: the map shows a slice, the box sits on the lines in view, the strip still has every mark.
                Load(editor, Functions(300));
                editor.Minimap.Diagnostics = [On(editor, 20, DiagnosticSeverity.Error), On(editor, 1400, DiagnosticSeverity.Warning), On(editor, 2600, DiagnosticSeverity.Error)];
                editor.Minimap.ScrollEditorTo(editor.Editor.ExtentHeight * 0.4);
                Shots.Save(host, "minimap-" + theme + "-long");
                // 192 lines on the map, and a 2000 line script, each with one error and two warnings.
                Load(editor, Lines(192));
                editor.Minimap.Diagnostics = [On(editor, 40, DiagnosticSeverity.Error, "e"), On(editor, 100, DiagnosticSeverity.Warning, "w"), On(editor, 150, DiagnosticSeverity.Warning, "w")];
                editor.Minimap.ScrollEditorTo(editor.Editor.ExtentHeight);
                Shots.Save(host, "minimap-" + theme + "-192");
                Load(editor, Lines(2000));
                editor.Minimap.Diagnostics = [On(editor, 100, DiagnosticSeverity.Error, "e"), On(editor, 700, DiagnosticSeverity.Warning, "w"), On(editor, 1500, DiagnosticSeverity.Warning, "w")];
                editor.Minimap.ScrollEditorTo(editor.Editor.ExtentHeight * 0.3);
                Shots.Save(host, "minimap-" + theme + "-2000");
            }
        }
    }
}
