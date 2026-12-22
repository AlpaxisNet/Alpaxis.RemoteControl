using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using RemoteControl.Ui.TestKit;

namespace RemoteControl.Ui.Scripts.Tests;

/// <summary>
/// The Neovim keymap, as keys on a text. In the texts <c>|</c> is the caret; in the keys <c>\u001b</c> is Escape and
/// <c>\r</c> Enter.
/// </summary>
public sealed class VimModeTests
{
    private static (TestEnvironment Env, Window Host, ScriptEditorControl Editor) Open(string marked)
    {
        var env = new TestEnvironment(null, options => options with { ScriptKeybinds = true, ScriptKeymap = "nvim" });
        var editor = new ScriptEditorControl(env.Services, ScriptEditorMode.Script);
        Window host = env.Show(new Window { Content = editor }, 700, 480);
        editor.SetContent(marked.Replace("|", string.Empty, StringComparison.Ordinal));
        editor.FocusText();
        editor.SetCaret(marked.IndexOf('|', StringComparison.Ordinal));
        return (env, host, editor);
    }

    private static void Type(Window host, string keys)
    {
        foreach (Rune key in keys.EnumerateRunes())
        {
            if (key.Value == '\u001b') TestUi.PressKey(host, Key.Escape);
            else if (key.Value == '\r') TestUi.PressKey(host, Key.Enter);
            else TestUi.TypeText(host, key.ToString());
        }
    }

    private static string Shown(ScriptEditorControl editor) => editor.Text.Insert(editor.Editor.CaretOffset, "|");

    [AvaloniaTheory]
    // Movements.
    [InlineData("|foo bar", "w", "foo |bar")]
    [InlineData("|foo.bar", "w", "foo|.bar")]
    [InlineData("|foo.bar baz", "W", "foo.bar |baz")]
    [InlineData("|foo bar", "e", "fo|o bar")]
    [InlineData("foo ba|r", "b", "foo |bar")]
    [InlineData("foo b|ar", "ge", "fo|o bar")]
    [InlineData("|a b c d", "2w", "a b |c d")]
    [InlineData("  a|b", "0", "|  ab")]
    [InlineData("  ab|c", "^", "  |abc")]
    [InlineData("|abc\nd", "$", "ab|c\nd")]
    [InlineData("|abc\nd", "llllll", "ab|c\nd")]
    [InlineData("ab|c\nd\nefg", "jj", "abc\nd\nef|g")]
    [InlineData("|a\nb\nc", "G", "a\nb\n|c")]
    [InlineData("a\nb\n|c", "gg", "|a\nb\nc")]
    [InlineData("|a\nb\nc", "2G", "a\n|b\nc")]
    [InlineData("|a, b, c", "f,", "a|, b, c")]
    [InlineData("|a, b, c", "f,;", "a, b|, c")]
    [InlineData("|a, b, c", "t,;", "a, |b, c")]
    [InlineData("a, b|, c", "F,", "a|, b, c")]
    [InlineData("|if (a) {}", "%", "if (a|) {}")]
    [InlineData("|a\nb\n\nc", "}", "a\nb\n|\nc")]
    [InlineData("a\n\nb\n|c", "{", "a\n|\nb\nc")]
    [InlineData("|foo bar foo", "*", "foo bar |foo")]
    [InlineData("|foo bar foo", "/BAR", "|foo bar foo")]
    [InlineData("|foo bar foo", "/bar\r", "foo |bar foo")]
    [InlineData("|a x\nb x\nc x", "/x\rn", "a x\nb |x\nc x")]
    [InlineData("|a x\nb x\nc x", "/x\rnN", "a |x\nb x\nc x")]
    [InlineData("a\nb\n|c", ":2\r", "a\n|b\nc")]
    // Deleting and changing.
    [InlineData("a|bc", "x", "a|c")]
    [InlineData("ab|c", "x", "a|b")]
    [InlineData("a|bcd", "2x", "a|d")]
    [InlineData("a|bc", "X", "|bc")]
    [InlineData("|foo bar", "dw", "|bar")]
    [InlineData("a |foo\nbar", "dw", "a| \nbar")]
    [InlineData("|a b c d", "d2w", "|c d")]
    [InlineData("|a b c d", "2dw", "|c d")]
    [InlineData("a\n|b\nc", "dd", "a\n|c")]
    [InlineData("a\nb\n|c", "dd", "a\n|b")]
    [InlineData("|a", "dd", "|")]
    [InlineData("|a\nb\nc", "2dd", "|c")]
    [InlineData("|a\nb\nc", "dj", "|c")]
    [InlineData("a|b c\nd", "D", "|a\nd")]
    [InlineData("a|b, c", "df,", "a| c")]
    [InlineData("a|b, c", "dt,", "a|, c")]
    [InlineData("|a\nb\n\nc", "d}", "|\nc")]
    [InlineData("f(|a, b)", "di(", "f(|)")]
    [InlineData("f(|a, b);", "da(", "f|;")]
    [InlineData("x = \"a |b\";", "di\"", "x = \"|\";")]
    [InlineData("f {\n  |a\n  b\n}", "di{", "f {\n|}")]
    [InlineData("foo b|ar baz", "diw", "foo | baz")]
    [InlineData("foo b|ar baz", "daw", "foo |baz")]
    [InlineData("|foo bar", "cwxy\u001b", "x|y bar")]
    [InlineData("  |a b\nc", "ccx\u001b", "  |x\nc")]
    [InlineData("a|b c", "Cx\u001b", "a|x")]
    [InlineData("|abc", "sx\u001b", "|xbc")]
    [InlineData("|abc", "rx", "|xbc")]
    [InlineData("|abc", "3rx", "xx|x")]
    [InlineData("|abc", "5rx", "|abc")]
    [InlineData("|aBc", "3~", "Ab|C")]
    [InlineData("|a\n  b\nc", "J", "a| b\nc")]
    [InlineData("|a\nb\nc", "3J", "a b| c")]
    [InlineData("|foo bar", "gUiw", "|FOO bar")]
    [InlineData("|Foo", "guu", "|foo")]
    // Inserting.
    [InlineData("a|b", "ix\u001b", "a|xb")]
    [InlineData("a|b", "ax\u001b", "ab|x")]
    [InlineData("  a|b", "Ix\u001b", "  |xab")]
    [InlineData("|ab", "Ax\u001b", "ab|x")]
    [InlineData("  |a\nb", "ox\u001b", "  a\n  |x\nb")]
    [InlineData("  |a", "Ox\u001b", "  |x\n  a")]
    [InlineData("|b", "3ix\u001b", "xx|xb")]
    [InlineData("|abc", "Rxy\u001b", "x|yc")]
    // Lines: indentation and comments.
    [InlineData("|a\nb", ">>", "  |a\nb")]
    [InlineData("|a\nb", ">j", "  |a\n  b")]
    [InlineData("    |a", "<<", "  |a")]
    [InlineData("  |a", "gcc", "  |// a")]
    [InlineData("  |// a", "gcc", "  |a")]
    [InlineData("|a\nb", "gcj", "|// a\n// b")]
    // Yank and put.
    [InlineData("|a\nb", "yyp", "a\n|a\nb")]
    [InlineData("a\n|b", "yyp", "a\nb\n|b")]
    [InlineData("a\n|b", "yyP", "a\n|b\nb")]
    [InlineData("|a\nb\nc", "ddp", "b\n|a\nc")]
    [InlineData("|ab", "xp", "b|a")]
    [InlineData("|foo bar", "yiw$p", "foo barfo|o")]
    [InlineData("|a", "yy2p", "a\n|a\na")]
    [InlineData("|a b", "yiww\"_dP", "a |b")]
    [InlineData("|a b", "\"qyiww\"qP", "a |ab")]
    // Again.
    [InlineData("|a b c", "dw.", "|c")]
    [InlineData("|a\nb\nc\nd", "dd2.", "|d")]
    [InlineData("|a a", "cwxy\u001bw.", "xy x|y")]
    [InlineData("|a\nb", "A;\u001bj.", "a;\nb|;")]
    [InlineData("|abcd\nefgh", "vldj.", "cd\n|gh")]
    // Visual mode.
    [InlineData("|abcd", "vld", "|cd")]
    [InlineData("|a\nb\nc", "Vjd", "|c")]
    [InlineData("|a\nb\nc", "Vj>", "  |a\n  b\nc")]
    [InlineData("|a\nb", "Vjgc", "|// a\n// b")]
    [InlineData("a b|c d", "viwcx\u001b", "a |x d")]
    [InlineData("|ab cd", "yiwwviwp", "ab a|b")]
    [InlineData("|abc", "vlU", "|ABc")]
    [InlineData("|abc", "vlrx", "|xxc")]
    [InlineData("ab|cd", "vhod", "a|d")]
    [InlineData("|abc", "vl\u001b", "a|bc")]
    [InlineData("|a\nb\nc", "VjJ", "|a b\nc")]
    // Undo.
    [InlineData("|a", "ihello\u001bu", "|a")]
    [InlineData("|foo bar", "cwhello\u001bu", "|foo bar")]
    [InlineData("|a\nb\nc", "dddduu", "|a\nb\nc")]
    [InlineData("|a b c", "dw.uu", "|a b c")]
    // Escape forgets what was begun.
    [InlineData("|a b", "d\u001bw", "a |b")]
    [InlineData("|a b", "2\u001bx", "| b")]
    public void Keys_do_what_vim_does(string before, string keys, string after)
    {
        var (env, host, editor) = Open(before);
        using (env)
        {
            Type(host, keys);
            Assert.Equal(after, Shown(editor));
        }
    }

    [AvaloniaFact]
    public void The_status_shows_the_mode_and_the_keys_begun()
    {
        var (env, host, editor) = Open("|abc def");
        using (env)
        {
            Assert.Equal("-- NORMAL --", editor.KeymapStatus);
            Type(host, "2d");
            Assert.Equal("-- NORMAL --  2d", editor.KeymapStatus);
            Type(host, "\u001bv");
            Assert.Equal("-- VISUAL --", editor.KeymapStatus);
            Type(host, "V");
            Assert.Equal("-- VISUAL LINE --", editor.KeymapStatus);
            Type(host, "\u001bi");
            Assert.Equal("-- INSERT --", editor.KeymapStatus);
            Assert.False(editor.Editor.TextArea.OverstrikeMode);
            Type(host, "\u001b:wx");
            Assert.Equal(":wx", editor.KeymapStatus);
            TestUi.PressKey(host, Key.Back);
            Assert.Equal(":w", editor.KeymapStatus);
        }
    }

    [AvaloniaFact]
    public void The_command_line_saves_and_closes()
    {
        var (env, host, editor) = Open("|a");
        using (env)
        {
            int saves = 0;
            var closes = new List<bool>();
            editor.SaveRequested += (_, _) => saves++;
            editor.CloseRequested += (_, save) => closes.Add(save);
            Type(host, ":w\r");
            Assert.Equal(1, saves);
            Type(host, ":q\r:wq\r");
            Assert.Equal([false, true], closes);
            Type(host, ":nothing\r");
            Assert.Contains("nothing", editor.NavigationStatus);
            Assert.Equal("a", editor.Text);
        }
    }

    [AvaloniaFact]
    public void Redo_brings_a_whole_insertion_back()
    {
        var (env, host, editor) = Open("|a");
        using (env)
        {
            Type(host, "ihello\u001bu");
            Assert.Equal("a", editor.Text);
            TestUi.PressKey(host, Key.R, RawInputModifiers.Control);
            Assert.Equal("helloa", editor.Text);
        }
    }

    [AvaloniaFact]
    public void Undo_never_goes_past_an_insertion_whose_start_is_gone()
    {
        var (env, host, editor) = Open("|a");
        using (env)
        {
            Type(host, "x");
            Type(host, "ib\u001b");
            // Undone past its start in insert mode, then typed anew.
            Type(host, "ic");
            TestUi.PressKey(host, Key.Z, RawInputModifiers.Control);
            TestUi.PressKey(host, Key.Z, RawInputModifiers.Control);
            Type(host, "de\u001bu");
            Assert.Equal("d", editor.Text);
        }
    }

    [AvaloniaFact]
    public void A_mouse_selection_is_taken_as_visual_mode_but_a_shown_place_is_not()
    {
        var (env, host, editor) = Open("|abc def");
        using (env)
        {
            editor.Editor.Select(4, 2);
            editor.Editor.CaretOffset = 6;
            Type(host, "d");
            Assert.Equal("abc f", editor.Text);

            editor.Select(0, 3);
            Type(host, "x");
            Assert.Equal("bc f", editor.Text);
        }
    }

    [AvaloniaFact]
    public void A_text_that_cannot_be_changed_can_still_be_read_and_yanked()
    {
        var (env, host, editor) = Open("|a\nb");
        using (env)
        {
            editor.IsReadOnly = true;
            Type(host, "ddxihJjyy");
            Assert.Equal("a\nb", editor.Text);
            Assert.Equal("-- NORMAL --", editor.KeymapStatus);
            Assert.Equal(2, editor.CaretLine);
            editor.IsReadOnly = false;
            Type(host, "p");
            Assert.Equal("a\nb\nb", editor.Text);
        }
    }

    [AvaloniaFact]
    public void Down_steps_over_a_folded_block()
    {
        var env = new TestEnvironment(null, options => options with { ScriptKeybinds = true, ScriptKeymap = "nvim", ScriptFolding = true });
        using (env)
        {
            var editor = new ScriptEditorControl(env.Services, ScriptEditorMode.Script);
            Window host = env.Show(new Window { Content = editor }, 700, 480);
            editor.SetContent("function f() {\n  a;\n  b;\n}\nc;");
            editor.FocusText();
            editor.UpdateFoldsNow();
            Type(host, "zc");
            Assert.Equal(1, editor.Folding.FoldedCount);
            Type(host, "j");
            Assert.Equal(5, editor.CaretLine);
            Type(host, "k");
            Assert.Equal(1, editor.CaretLine);
            Assert.Equal(1, editor.Folding.FoldedCount);
            Type(host, "zo");
            Assert.Equal(0, editor.Folding.FoldedCount);
        }
    }

    [AvaloniaFact]
    public void Ctrl_s_and_half_a_page_down_work_in_normal_mode()
    {
        var (env, host, editor) = Open("|a" + string.Concat(Enumerable.Repeat("\nb", 200)));
        using (env)
        {
            int saves = 0;
            editor.SaveRequested += (_, _) => saves++;
            TestUi.PressKey(host, Key.S, RawInputModifiers.Control);
            Assert.Equal(1, saves);
            TestUi.PressKey(host, Key.D, RawInputModifiers.Control);
            int line = editor.CaretLine;
            Assert.True(line > 5);
            TestUi.PressKey(host, Key.U, RawInputModifiers.Control);
            Assert.Equal(1, editor.CaretLine);
        }
    }
}
