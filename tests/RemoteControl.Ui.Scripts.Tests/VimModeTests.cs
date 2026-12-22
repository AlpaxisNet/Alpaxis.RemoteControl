using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using RemoteControl.Ui.TestKit;

namespace RemoteControl.Ui.Scripts.Tests;

/// <summary>
/// The Neovim keymap, as keys on a text. In the texts <c>|</c> is the caret; in the keys <c>\u001b</c> is Escape and
/// <c>\r</c> Enter, <c>\b</c> Backspace and <c>\u0016</c> Ctrl+V.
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
            else if (key.Value == '\b') TestUi.PressKey(host, Key.Back);
            else if (key.Value == '\u0016') TestUi.PressKey(host, Key.V, RawInputModifiers.Control);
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
    // Visual block mode.
    [InlineData("|abc\ndef\nghi", "\u0016jld", "|c\nf\nghi")]
    [InlineData("ab|c\ndef", "\u0016jhd", "|a\nd")]
    [InlineData("a|bcd\nx\nefgh", "\u0016jjld", "a|d\nx\neh")]
    [InlineData("a|b\ncdef\ngh", "\u0016jj$d", "|a\nc\ng")]
    [InlineData("a|bcd\nefgh", "\u0016jD", "|a\ne")]
    [InlineData("|a\nb\nc", "\u0016jjI// \u001b", "|// a\n// b\n// c")]
    [InlineData("a|b\n\ncd", "\u0016jjIx\u001b", "a|xb\n\ncxd")]
    [InlineData("|ab\nc\n\ndef", "\u0016jjjlAx\u001b", "|abx\nc x\n  x\ndexf")]
    [InlineData("|ab\nc\n\ndef", "\u0016jjj$A;\u001b", "|ab;\nc;\n;\ndef;")]
    [InlineData("|abc\nabc", "\u0016jlcxy\u001b", "x|yc\nxyc")]
    [InlineData("|a\nb", "\u0016jIxy\b\u001b", "|xa\nxb")]
    [InlineData("|abc\nabc", "\u0016jlrx", "|xxc\nxxc")]
    [InlineData("|abc\nabc", "\u0016jlU", "|ABc\nABc")]
    [InlineData("|aBc\nabc", "\u0016jl~", "|Abc\nABc")]
    [InlineData("|abc\nabc", "\u0016jlg~", "|ABc\nABc", false)]
    [InlineData("a|b\ncd", "\u0016j>", "a|  b\nc  d")]
    [InlineData("a|   b\nc d", "\u0016j<", "a| b\ncd")]
    [InlineData("|ab\ncd\nef", "\u0016jyP", "|aab\nccd\nef")]
    [InlineData("|ab\ncd", "\u0016jy$p", "ab|a\ncdc")]
    [InlineData("|ab\ncd\ne", "\u0016jlyGp", "ab\ncd\ne|ab\n cd")]
    [InlineData("|ab\ncd", "\u0016jy2P", "|aaab\ncccd")]
    [InlineData("|x abc\ny abc", "yiww\u0016jp", "x |xbc\ny xbc")]
    [InlineData("a|bcd\nabcd", "\u0016jlod", "a|d\nad")]
    [InlineData("|abcd\nabcd", "\u0016jlOld", "a|cd\nacd", false)]
    [InlineData("|a\nb\nc", "\u0016jJ", "|a b\nc", false)]
    [InlineData("|a\nb\nc", "\u0016jgc", "|// a\n// b\nc")]
    [InlineData("|abc\nabc\nabc\nabc", "\u0016jldjj.", "c\nc\n|c\nc")]
    [InlineData("|a\nb\nc\nd", "\u0016jI- \u001bjj.", "- a\n- b\n|- c\n- d")]
    [InlineData("|abc\nabc", "\u0016jld\u001bu", "|abc\nabc")]
    [InlineData("|abc\nabc", "\u0016jIxy\u001bu", "|abc\nabc")]
    [InlineData("|abc\nabc", "v\u0016jd", "|bc\nbc")]
    [InlineData("|abc\nabc\nx", "\u0016jlVd", "|x")]
    [InlineData("|abc\nabc", "\u0016j\u0016x", "abc\n|bc")]
    [InlineData("|abc\nabc", "\u0016jl\u001bggxgvd", "|\nc")]
    // Macros.
    [InlineData("|a\nb\nc", "qaA;\u001bjq@a@@", "a;\nb;\nc|;")]
    [InlineData("|a\nb\nc\nd", "qaA;\u001bjq2@a", "a;\nb;\nc;\n|d")]
    [InlineData("|a\nb\nc", "qaA;\u001bjq99@a", "a;\nb;\nc|;")]
    [InlineData("|a\nb\nc", "qqqqqI-\u001bj@qq@q", "-a\n-b\n|-c")]
    [InlineData("|abc", "qaxqqAxq@a", "|")]
    [InlineData("|a\nb\nc", "qaA;\u001bjq@aux", "a;\n\nc", false)]
    [InlineData("|a a\na a", "qa:s/a/b/g\rjq@a", "b b\n|b b")]
    [InlineData("|foo\nbar", "qacwxy\b\u001bjq@a", "x\n|x")]
    [InlineData("|a", "@z", "|a")]
    // Marks.
    [InlineData("a|b\nc\nd", "maG`ax", "|a\nc\nd")]
    [InlineData("  a|b\nc", "maG'ax", "  |b\nc")]
    [InlineData("|a\nb\nc\nd", "jmajd'a", "a\n|d")]
    [InlineData("a|bcd", "ma$d`a", "a|d")]
    [InlineData("a|b\nc\nd", "Gx''x", "|b\nc\n")]
    [InlineData("a|b\nc\nd", "maggOx\u001b`ax", "x\n|a\nc\nd")]
    [InlineData("|a\nb", "x`zx", "|\nb")]
    // Lines and :s.
    [InlineData("a\nb\n|c", ":1\r", "|a\nb\nc")]
    [InlineData("|a\nb\nc", ":$\r", "a\nb\n|c")]
    [InlineData("|a\nb\nc", ":+2\r", "a\nb\n|c")]
    [InlineData("|a\nb\nc", ":$-1\r", "a\n|b\nc")]
    [InlineData("a |a\na", ":s/a/b/\r", "|b a\na")]
    [InlineData("|a a\na a", ":%s/a/bb/g\r", "bb bb\n|bb bb")]
    [InlineData("|a\na\na", ":2,3s/a/b/\r", "a\nb\n|b")]
    [InlineData("|a\na\na", ":.,+1s/a/b/\r", "b\n|b\na")]
    [InlineData("|a\na\na", "jmaj:'a,$s/a/b/\r", "a\nb\n|b")]
    [InlineData("|a\na\na", "Vj:s/a/b/\r", "b\n|b\na")]
    [InlineData("|a\na\na", "\u0016j:s/a/b/\r", "b\n|b\na")]
    [InlineData("|a\na\na", ":s/a/b/\rj:s\rj@:", "b\nb\n|b")]
    [InlineData("|Foo.x fooox", "/foo.\r:s//y/\r", "|yx fooox")]
    [InlineData("|a a\na a", ":%s/a/b/g\ru", "|a a\na a")]
    [InlineData("|a a a a", ":s/a/b/gc\rynyq", "b a |b a", false)]
    [InlineData("|a a a a", ":s/a/bb/gc\rna", "a bb bb |bb", false)]
    [InlineData("|a a a", ":s/a/b/gc\ryyyu", "|a a a", false)]
    [InlineData("|a a a", ":s/a/b/gc\rl", "|b a a")]
    [InlineData("|a a a", ":s/a/b/gc\r\u001bx", "| a a")]
    [InlineData("|a", ":%s/z/b/\r", "|a")]
    [InlineData("|a\nb", ":%s/\\n/, /\r", "a, |b", false)]
    // Undo.
    [InlineData("|a", "ihello\u001bu", "|a")]
    [InlineData("|foo bar", "cwhello\u001bu", "|foo bar")]
    [InlineData("|a\nb\nc", "dddduu", "|a\nb\nc")]
    [InlineData("|a b c", "dw.uu", "|a b c")]
    // Escape forgets what was begun.
    [InlineData("|a b", "d\u001bw", "a |b")]
    [InlineData("|a b", "2\u001bx", "| b")]
    public void Keys_do_what_vim_does(string before, string keys, string after, bool caret = true)
    {
        var (env, host, editor) = Open(before);
        using (env)
        {
            Type(host, keys);
            // Some cases are only about the text.
            Assert.Equal(caret ? after : after.Replace("|", string.Empty, StringComparison.Ordinal), caret ? Shown(editor) : editor.Text);
        }
    }

    [AvaloniaFact]
    public void Text_beside_a_block_appears_on_every_line_while_it_is_typed()
    {
        var (env, host, editor) = Open("|ab\nab\nab");
        using (env)
        {
            Type(host, "\u0016jjl");
            Assert.Equal("-- VISUAL BLOCK --", editor.KeymapStatus);
            Assert.Equal(2, editor.Carets.Count);
            Shots.Save(host, "vim-block");
            Type(host, "I// x");
            Assert.Equal("// xab\n// xab\n// xab", editor.Text);
            TestUi.PressKey(host, Key.W, RawInputModifiers.Control);
            Assert.Equal("// ab\n// ab\n// ab", editor.Text);
            Type(host, "\u001b");
            Assert.Equal(0, editor.Carets.Count);
        }
    }

    [AvaloniaFact]
    public async Task Ctrl_v_pastes_while_inserting_and_ctrl_shift_v_in_every_mode()
    {
        var (env, host, editor) = Open("|ab");
        using (env)
        {
            await RemoteControl.Ui.Common.ClipboardHelper.SetTextAsync(editor, "xy");
            TestUi.PressKey(host, Key.V, RawInputModifiers.Control | RawInputModifiers.Shift);
            await TestUi.WaitUntilAsync(() => editor.Text == "xyab");
            Type(host, "\u001b0i\u0016");
            await TestUi.WaitUntilAsync(() => editor.Text == "xyxyab");
        }
    }

    [AvaloniaFact]
    public void A_tab_counts_for_the_columns_it_takes()
    {
        var (env, host, editor) = Open("\ta|b\n    ab".Replace("    ", "  ", StringComparison.Ordinal));
        using (env)
        {
            Assert.Equal(2, editor.Editor.Options.IndentationSize);
            Type(host, "\u0016jd");
            Assert.Equal("\ta\n  a", editor.Text);
        }
    }

    [AvaloniaFact]
    public void A_macro_shows_that_it_is_recorded_and_works_in_another_script()
    {
        var (env, host, editor) = Open("|a\nb");
        using (env)
        {
            Type(host, "qw");
            Assert.Equal("-- NORMAL --  recording @w", editor.KeymapStatus);
            Type(host, "A(");
            TestUi.PressKey(host, Key.Left);
            Type(host, "x\u001bq");
            Assert.Equal("-- NORMAL --", editor.KeymapStatus);
            string first = editor.Text.Split('\n')[0];
            Type(host, "j@w");
            Assert.Equal(first.Replace('a', 'b'), editor.Text.Split('\n')[1]);
            Type(host, "u");
            Assert.Equal(first + "\nb", editor.Text);
        }
        var (env2, host2, editor2) = Open("|c");
        using (env2)
        {
            Type(host2, "@w");
            Assert.Equal('c', editor2.Text[0]);
            Assert.True(editor2.Text.Length > 1);
        }
    }

    [AvaloniaFact]
    public void A_macro_that_never_ends_is_stopped_and_taken_back_with_one_undo()
    {
        var (env, host, editor) = Open("|a");
        using (env)
        {
            Type(host, "qeqqeix\u001b@eq");
            Assert.Equal("xa", editor.Text);
            Type(host, "@e");
            Assert.Contains("stopped", editor.NavigationStatus, StringComparison.Ordinal);
            Assert.True(editor.Text.Length > 10);
            Type(host, "u");
            Assert.Equal("xa", editor.Text);
        }
    }

    [AvaloniaFact]
    public void Substitution_says_what_it_did_and_asks_when_told_to()
    {
        var (env, host, editor) = Open("|a a\na");
        using (env)
        {
            Type(host, ":%s/a/b/gn\r");
            Assert.Equal("3 matches on 2 lines", editor.NavigationStatus);
            Assert.Equal("a a\na", editor.Text);
            Type(host, ":%s/a/b/gc\r");
            Assert.Equal("Replace with \"b\"? y n a q l", editor.KeymapStatus);
            Shots.Save(host, "vim-confirm");
            Type(host, "zyn");
            Assert.Equal("b a\na", editor.Text);
            Type(host, "y");
            Assert.Equal("2 substitutions", editor.NavigationStatus);
            Assert.Equal("b a\nb", editor.Text);
            Assert.Equal("-- NORMAL --", editor.KeymapStatus);
            Type(host, ":%s/zz/b/\r");
            Assert.Contains("not found", editor.NavigationStatus, StringComparison.Ordinal);
            Type(host, ":'xs/a/b/\r");
            Assert.Contains("no mark x", editor.NavigationStatus, StringComparison.Ordinal);
            Type(host, ":set\r");
            Assert.Contains(":", editor.NavigationStatus, StringComparison.Ordinal);
            editor.IsReadOnly = true;
            Type(host, ":%s/b/a/g\r");
            Assert.Equal("b a\nb", editor.Text);
        }
    }

    [AvaloniaFact]
    public void Thousands_of_lines_are_substituted_and_selected_as_a_block()
    {
        var (env, host, editor) = Open("|" + string.Concat(Enumerable.Repeat("a b\n", 5000)));
        using (env)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Type(host, ":%s/a/x/\r");
            Assert.Equal(5000, editor.Text.Count(c => c == 'x'));
            Type(host, "gg\u0016Gd");
            Assert.DoesNotContain("x", editor.Text, StringComparison.Ordinal);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), "took " + watch.Elapsed);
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
