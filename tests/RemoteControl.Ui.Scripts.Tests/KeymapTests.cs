using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using RemoteControl.Core;
using RemoteControl.Ui.Shell;
using RemoteControl.Ui.TestKit;

namespace RemoteControl.Ui.Scripts.Tests;

/// <summary>The keys of other code editors (options <c>scriptkeybinds</c> and <c>scriptkeymap</c>) in the script editor.</summary>
public sealed class KeymapTests
{
    private const RawInputModifiers Ctrl = RawInputModifiers.Control;
    private const RawInputModifiers Shift = RawInputModifiers.Shift;
    private const RawInputModifiers Alt = RawInputModifiers.Alt;

    private static (TestEnvironment Env, Window Host, ScriptEditorControl Editor) Open(string? keymap, string text, int caret = 0, ScriptEditorMode mode = ScriptEditorMode.Script)
    {
        var env = new TestEnvironment(null, options => keymap is null ? options : options with { ScriptKeybinds = true, ScriptKeymap = keymap });
        var editor = new ScriptEditorControl(env.Services, mode);
        Window host = env.Show(new Window { Content = editor }, 700, 480);
        editor.SetContent(text);
        editor.FocusText();
        editor.SetCaret(caret);
        return (env, host, editor);
    }

    [AvaloniaFact]
    public void Keybinds_are_off_until_switched_on_and_go_away_again()
    {
        var (env, host, editor) = Open(null, "a\nb", 0);
        using (env)
        {
            Assert.False(RcOptions.Defaults.ScriptKeybinds);
            Assert.Null(editor.Keymap);
            TestUi.PressKey(host, Key.Down, Alt);
            Assert.Equal("a\nb", editor.Text);

            env.SetOptions(options => options with { ScriptKeybinds = true });
            Assert.Equal("vscode", editor.Keymap!.Id);
            editor.SetCaret(0);
            TestUi.PressKey(host, Key.Down, Alt);
            Assert.Equal("b\na", editor.Text);

            env.SetOptions(options => options with { ScriptKeymap = "nvim" });
            Assert.NotNull(editor.Vim);
            Assert.True(editor.Editor.TextArea.OverstrikeMode);
            env.SetOptions(options => options with { ScriptKeybinds = false });
            Assert.Null(editor.Keymap);
            Assert.Null(editor.Vim);
            Assert.Equal(string.Empty, editor.KeymapStatus);
            Assert.False(editor.Editor.TextArea.OverstrikeMode);
            editor.SetCaret(0);
            TestUi.TypeText(host, "x");
            Assert.Equal("xb\na", editor.Text);
        }
    }

    [AvaloniaFact]
    public void An_unknown_keymap_leaves_the_usual_keys()
    {
        var (env, _, editor) = Open("emacs", "a");
        using (env) Assert.Null(editor.Keymap);
    }

    [AvaloniaTheory]
    [InlineData("vscode", Key.Down, Alt)]
    [InlineData("jetbrains", Key.Down, Alt | Shift)]
    [InlineData("jetbrains", Key.Down, Ctrl | Shift)]
    [InlineData("sublime", Key.Down, Ctrl | Shift)]
    public void Each_keymap_moves_lines_with_its_own_key_in_one_undo_step(string keymap, Key key, RawInputModifiers modifiers)
    {
        var (env, host, editor) = Open(keymap, "one\ntwo\nthree", 1);
        using (env)
        {
            TestUi.PressKey(host, key, modifiers);
            Assert.Equal("two\none\nthree", editor.Text);
            Assert.Equal(5, editor.Editor.CaretOffset);
            TestUi.PressKey(host, key, modifiers);
            Assert.Equal("two\nthree\none", editor.Text);
            TestUi.PressKey(host, Key.Z, Ctrl);
            Assert.Equal("two\none\nthree", editor.Text);
        }
    }

    [AvaloniaFact]
    public void Ctrl_d_is_the_command_of_the_chosen_editor()
    {
        var (env, host, editor) = Open("jetbrains", "word word", 1);
        using (env)
        {
            TestUi.PressKey(host, Key.D, Ctrl);
            Assert.Equal("word word\nword word", editor.Text);
            env.SetOptions(options => options with { ScriptKeymap = "sublime" });
            editor.SetCaret(1);
            TestUi.PressKey(host, Key.D, Ctrl);
            TestUi.PressKey(host, Key.D, Ctrl);
            Assert.Equal(1, editor.Carets.Count);
        }
    }

    [AvaloniaTheory]
    [InlineData(Key.OemQuestion, null)]
    [InlineData(Key.AbntC1, null)]
    [InlineData(Key.Divide, null)]
    [InlineData(Key.D7, "/")]
    public void The_slash_comments_on_every_keyboard_layout(Key key, string? symbol)
    {
        var (env, host, editor) = Open("vscode", "  a;\n  b;", 3);
        using (env)
        {
            host.KeyPress(key, Ctrl, PhysicalKey.None, symbol);
            Assert.Equal("  // a;\n  b;", editor.Text);
            host.KeyPress(key, Ctrl, PhysicalKey.None, symbol);
            Assert.Equal("  a;\n  b;", editor.Text);
        }
    }

    [AvaloniaFact]
    public void A_configuration_text_is_commented_with_its_own_mark()
    {
        var (env, host, editor) = Open("vscode", "key=value", 0, ScriptEditorMode.Configuration);
        using (env)
        {
            TestUi.PressKey(host, Key.OemQuestion, Ctrl);
            Assert.Equal("# key=value", editor.Text);
        }
    }

    [AvaloniaFact]
    public void Two_keys_make_one_command_and_a_wrong_second_key_does_nothing()
    {
        var (env, host, editor) = Open("vscode", "a", 0);
        using (env)
        {
            TestUi.PressKey(host, Key.K, Ctrl);
            Assert.Equal("Ctrl+K ...", editor.KeymapStatus);
            TestUi.PressKey(host, Key.C, Ctrl);
            Assert.Equal("// a", editor.Text);
            Assert.Equal(string.Empty, editor.KeymapStatus);
            TestUi.PressKey(host, Key.K, Ctrl);
            TestUi.PressKey(host, Key.D, Ctrl);
            Assert.Equal(string.Empty, editor.KeymapStatus);
            Assert.Equal(string.Empty, editor.SelectedText);
        }
    }

    [AvaloniaFact]
    public void A_command_works_at_every_caret()
    {
        var (env, host, editor) = Open("vscode", "a\nx\nb\ny", 0);
        using (env)
        {
            editor.Carets.Add(4, 4);
            TestUi.PressKey(host, Key.Down, Alt);
            Assert.Equal("x\na\ny\nb", editor.Text);
            Assert.Equal(1, editor.Carets.Count);
            TestUi.TypeText(host, "z");
            Assert.Equal("x\nza\ny\nzb", editor.Text);
        }
    }

    [AvaloniaFact]
    public void A_text_that_cannot_be_changed_stays_as_it_is()
    {
        var (env, host, editor) = Open("vscode", "a\nb", 0);
        using (env)
        {
            editor.IsReadOnly = true;
            TestUi.PressKey(host, Key.Down, Alt);
            TestUi.PressKey(host, Key.K, Ctrl | Shift);
            TestUi.PressKey(host, Key.OemQuestion, Ctrl);
            Assert.Equal("a\nb", editor.Text);
        }
    }

    [AvaloniaFact]
    public void The_selection_grows_and_shrinks_again()
    {
        var (env, host, editor) = Open("jetbrains", "f(ab, c);", 3);
        using (env)
        {
            TestUi.PressKey(host, Key.W, Ctrl);
            Assert.Equal("ab", editor.SelectedText);
            TestUi.PressKey(host, Key.W, Ctrl);
            Assert.Equal("ab, c", editor.SelectedText);
            TestUi.PressKey(host, Key.W, Ctrl | Shift);
            Assert.Equal("ab", editor.SelectedText);
            TestUi.PressKey(host, Key.W, Ctrl | Shift);
            Assert.Equal(string.Empty, editor.SelectedText);
            Assert.Equal(3, editor.Editor.CaretOffset);
        }
    }

    [AvaloniaFact]
    public void Alt_down_goes_to_the_next_function_with_the_jetbrains_keys()
    {
        const string text = "function onCreated() {\n}\nfunction onTimeout() {\n}\n";
        var (env, host, editor) = Open("jetbrains", text, 0);
        using (env)
        {
            TestUi.PressKey(host, Key.Down, Alt);
            Assert.Equal(text.IndexOf("onCreated", StringComparison.Ordinal), editor.Editor.CaretOffset);
            TestUi.PressKey(host, Key.Down, Alt);
            Assert.Equal(text.IndexOf("onTimeout", StringComparison.Ordinal), editor.Editor.CaretOffset);
            TestUi.PressKey(host, Key.Up, Alt);
            Assert.Equal(text.IndexOf("onCreated", StringComparison.Ordinal), editor.Editor.CaretOffset);
        }
    }

    [AvaloniaFact]
    public void F3_finds_again_from_the_text_and_from_the_find_bar()
    {
        var (env, host, editor) = Open("sublime", "ab x ab x ab", 0);
        using (env)
        {
            TestUi.PressKey(host, Key.F, Ctrl);
            Assert.True(editor.IsFindOpen);
            editor.FindBox.Text = "ab";
            TestUi.PressKey(host, Key.F3);
            Assert.Equal(0, editor.Editor.SelectionStart);
            TestUi.PressKey(host, Key.F3);
            Assert.Equal(5, editor.Editor.SelectionStart);
            // A command for the text does nothing in the find bar.
            TestUi.PressKey(host, Key.K, Ctrl | Shift);
            Assert.Equal("ab x ab x ab", editor.Text);
            editor.HideFind();
            TestUi.PressKey(host, Key.F3, Shift);
            Assert.Equal(0, editor.Editor.SelectionStart);
        }
    }

    [AvaloniaTheory]
    [InlineData("vscode")]
    [InlineData("jetbrains")]
    [InlineData("sublime")]
    public void Every_binding_runs_without_failing(string keymap)
    {
        var (env, _, editor) = Open(keymap, "function f() {\n  if (a) {\n    b(\"c\");\n  }\n}\n", 20);
        using (env)
        {
            Assert.NotEmpty(editor.Keymap!.Bindings);
            foreach ((_, EditorCommand command) in editor.Keymap.Bindings)
            {
                editor.RunCommand(command);
                TestUi.Settle();
            }
        }
    }

    [AvaloniaFact]
    public void The_window_shows_the_mode_beside_the_line()
    {
        using TestSession test = Helpers.Session(options: options => options with { ScriptKeybinds = true, ScriptKeymap = "nvim" });
        EditorWindow window = Helpers.OpenEditor(test, new ScriptRequest(ScriptKind.Class, "sample"));
        TextBlock line = TestUi.Find<TextBlock>(window, "LineStatus");
        Assert.Equal("Line: 1   -- NORMAL --", line.Text);
        test.Environment.SetOptions(options => options with { ScriptKeybinds = false });
        Assert.Equal("Line: 1", line.Text);
    }
}
