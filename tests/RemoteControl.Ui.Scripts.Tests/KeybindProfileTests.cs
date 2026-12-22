using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RemoteControl.Core;
using RemoteControl.Ui.Common;
using RemoteControl.Ui.Shell;
using RemoteControl.Ui.TestKit;

namespace RemoteControl.Ui.Scripts.Tests;

/// <summary>The keybind profiles the user makes: what they inherit, how keys are given and taken, the window, and the editor that uses one.</summary>
public sealed class KeybindProfileTests
{
    private const RawInputModifiers Ctrl = RawInputModifiers.Control;
    private const RawInputModifiers Shift = RawInputModifiers.Shift;
    private const RawInputModifiers Alt = RawInputModifiers.Alt;

    private static KeybindProfile Profile(string from, params (string Keys, string Command)[] keys) => new("Mine", from, keys.ToDictionary(item => item.Keys, item => item.Command));

    private static Func<RcOptions, RcOptions> Using(params KeybindProfile[] profiles) =>
        options => options with { ScriptKeybinds = true, ScriptKeymap = profiles[0].OptionValue, ScriptKeyProfiles = KeybindProfiles.Write(profiles) };

    private static EditorCommand? CommandOf(KeybindProfile profile, string keys) =>
        Keymap.FromProfile(profile).Bindings.Where(binding => binding.Keys == keys).Select(binding => (EditorCommand?)binding.Command).SingleOrDefault();

    // ---- the profile -----------------------------------------------------------------------------------------------------

    [Fact]
    public void Every_command_is_listed_once_and_every_built_in_key_can_be_given()
    {
        Assert.Equal(Enum.GetValues<EditorCommand>().Order(), EditorCommands.All.Select(info => info.Command).Order());
        Assert.Equal(EditorCommands.All.Count, EditorCommands.All.Select(info => info.Title).Distinct().Count());
        foreach (Keymap map in Keymap.All.Values)
            foreach ((string keys, _) in map.Bindings) Assert.Equal(keys, ProfileEditing.Normalize(keys));
        Assert.Equal(Keymap.All.Keys.Order(), ProfileEditing.Bases.Select(item => item.Id).Where(id => id.Length > 0).Order());
    }

    [Theory]
    [InlineData("vscode")]
    [InlineData("jetbrains")]
    [InlineData("sublime")]
    [InlineData("nvim")]
    public void A_profile_without_changes_has_the_keys_it_inherits(string id)
    {
        Keymap map = Keymap.FromProfile(Profile(id));
        Assert.Equal(Keymap.All[id].Bindings.Order(), map.Bindings.Order());
        Assert.Equal(id == "nvim", map.HasModes);
    }

    [Fact]
    public void A_profile_can_start_with_nothing_or_with_an_editor_that_is_not_known()
    {
        Assert.Empty(Keymap.FromProfile(Profile("")).Bindings);
        Assert.Equal(("F5", EditorCommand.Find), Assert.Single(Keymap.FromProfile(Profile("emacs", ("F5", "Find"))).Bindings));
    }

    [Fact]
    public void A_key_that_is_given_leaves_the_command_that_had_it()
    {
        KeybindProfile profile = ProfileEditing.Bind(Profile("vscode"), "Alt+Up", EditorCommand.DeleteLines);
        Assert.Equal(EditorCommand.DeleteLines, CommandOf(profile, "Alt+Up"));
        Assert.Equal(EditorCommand.DeleteLines, CommandOf(profile, "Ctrl+Shift+K"));
        Assert.DoesNotContain(Keymap.FromProfile(profile).Bindings, binding => binding.Command == EditorCommand.MoveLinesUp);

        // Given back, nothing is left of the change; taken away, the inherited command has it again.
        Assert.Empty(ProfileEditing.Bind(profile, "Alt+Up", EditorCommand.MoveLinesUp).Keys);
        Assert.Equal(EditorCommand.MoveLinesUp, CommandOf(ProfileEditing.Unbind(profile, "Alt+Up"), "Alt+Up"));
    }

    [Fact]
    public void An_inherited_key_can_be_taken_out_and_given_again()
    {
        KeybindProfile profile = ProfileEditing.Unbind(Profile("vscode"), "Ctrl+D");
        Assert.Null(CommandOf(profile, "Ctrl+D"));
        Assert.Equal(EditorCommand.SelectNextOccurrence, CommandOf(ProfileEditing.Bind(profile, "Ctrl+D", EditorCommand.SelectNextOccurrence), "Ctrl+D"));
        Assert.Equal(EditorCommand.Duplicate, CommandOf(ProfileEditing.Bind(profile, "Ctrl+D", EditorCommand.Duplicate), "Ctrl+D"));
    }

    [Fact]
    public void The_first_key_of_a_pair_and_a_key_of_its_own_take_the_place_of_each_other()
    {
        KeybindProfile profile = Profile("vscode");
        Assert.True(ProfileEditing.Replaced(profile, "Ctrl+K", EditorCommand.DeleteLines).Count > 1);
        profile = ProfileEditing.Bind(profile, "Ctrl+K", EditorCommand.DeleteLines);
        Assert.Equal(EditorCommand.DeleteLines, CommandOf(profile, "Ctrl+K"));
        Assert.Null(CommandOf(profile, "Ctrl+K Ctrl+C"));

        profile = ProfileEditing.Bind(profile, "Ctrl+K Ctrl+X", EditorCommand.JoinLines);
        Assert.Null(CommandOf(profile, "Ctrl+K"));
        Assert.Equal(EditorCommand.JoinLines, CommandOf(profile, "Ctrl+K Ctrl+X"));
        Assert.Equal(EditorCommand.AddLineComment, CommandOf(profile, "Ctrl+K Ctrl+C"));
    }

    [Fact]
    public void The_keys_of_another_editor_are_added_where_nothing_is_yet()
    {
        KeybindProfile start = ProfileEditing.Unbind(ProfileEditing.Bind(Profile("vscode"), "Ctrl+J", EditorCommand.Save), "Ctrl+M");
        (KeybindProfile profile, int added) = ProfileEditing.AddFrom(start, "sublime");
        Assert.True(added > 0);
        Assert.Equal(EditorCommand.Save, CommandOf(profile, "Ctrl+J"));
        Assert.Equal(EditorCommand.SelectAllOccurrences, CommandOf(profile, "Ctrl+Shift+L"));
        Assert.Equal(EditorCommand.MoveLinesUp, CommandOf(profile, "Ctrl+Shift+Up"));
        Assert.Null(CommandOf(profile, "Ctrl+M"));
        Assert.Equal(0, ProfileEditing.AddFrom(profile, "sublime").Added);
    }

    [Fact]
    public void Every_two_editors_can_be_put_together()
    {
        foreach (string id in Keymap.All.Keys)
            foreach (string other in Keymap.All.Keys) Assert.NotNull(Keymap.FromProfile(ProfileEditing.AddFrom(Profile(id), other).Profile));
    }

    [Theory]
    [InlineData("A")]
    [InlineData("Shift+A")]
    [InlineData("Up")]
    [InlineData("Enter")]
    [InlineData("Ctrl+K A")]
    [InlineData("Ctrl+K Ctrl+A Ctrl+B")]
    [InlineData("Alt+F4")]
    [InlineData("Ctrl+")]
    [InlineData("")]
    public void A_key_that_is_needed_for_writing_changes_nothing(string keys)
    {
        Assert.Null(ProfileEditing.Normalize(keys));
        Assert.Empty(Keymap.FromProfile(Profile("", (keys, "Find"))).Bindings);
    }

    [Fact]
    public void Keys_written_by_hand_are_understood_and_unknown_commands_change_nothing()
    {
        KeybindProfile profile = Profile("vscode", ("Alt+Shift+Ctrl+P", "Find"), ("Alt+Up", "MakeCoffee"), ("Alt+Down", "3"));
        Assert.Equal(EditorCommand.Find, CommandOf(profile, "Ctrl+Shift+Alt+P"));
        Assert.Equal(EditorCommand.MoveLinesUp, CommandOf(profile, "Alt+Up"));
        Assert.Equal(EditorCommand.MoveLinesDown, CommandOf(profile, "Alt+Down"));
        Assert.DoesNotContain("Alt+Shift+Ctrl+P", ProfileEditing.Unbind(profile, "Ctrl+Shift+Alt+P").Keys.Keys);
    }

    // ---- the editor ------------------------------------------------------------------------------------------------------

    private static (TestEnvironment Env, Window Host, ScriptEditorControl Editor) Open(string text, params KeybindProfile[] profiles)
    {
        var env = new TestEnvironment(null, Using(profiles));
        var editor = new ScriptEditorControl(env.Services, ScriptEditorMode.Script);
        Window host = env.Show(new Window { Content = editor }, 700, 480);
        editor.SetContent(text);
        editor.FocusText();
        editor.SetCaret(0);
        return (env, host, editor);
    }

    [AvaloniaFact]
    public void The_editor_uses_the_profile_and_follows_its_changes()
    {
        var (env, host, editor) = Open("one\ntwo\nthree", Profile("vscode", ("F6", "DeleteLines")));
        using (env)
        {
            TestUi.PressKey(host, Key.Down, Alt);
            Assert.Equal("two\none\nthree", editor.Text);
            TestUi.PressKey(host, Key.F6);
            Assert.Equal("two\nthree", editor.Text);

            Keymap before = editor.Keymap!;
            env.SetOptions(options => options with { ScriptFontSize = options.ScriptFontSize + 1 });
            Assert.Same(before, editor.Keymap);
            env.SetOptions(Using(Profile("vscode", ("F6", "UpperCase"))));
            editor.Editor.Select(0, 3);
            TestUi.PressKey(host, Key.F6);
            Assert.Equal("TWO\nthree", editor.Text);

            env.SetOptions(options => options with { ScriptKeymap = "custom:Gone" });
            Assert.Null(editor.Keymap);
        }
    }

    [AvaloniaFact]
    public void The_keys_of_a_profile_work_on_top_of_the_neovim_modes()
    {
        var (env, host, editor) = Open("one\ntwo\nthree", Profile("nvim", ("Alt+Down", "MoveLinesDown"), ("Ctrl+D", "Duplicate"), ("Ctrl+K Ctrl+L", "SelectLines"), ("F7", "UpperCase")));
        using (env)
        {
            Assert.NotNull(editor.Vim);
            TestUi.PressKey(host, Key.Down, Alt);
            Assert.Equal("two\none\nthree", editor.Text);
            TestUi.TypeText(host, "dd");
            Assert.Equal("two\nthree", editor.Text);
            editor.SetCaret(0);
            TestUi.PressKey(host, Key.D, Ctrl);
            Assert.Equal("two\ntwo\nthree", editor.Text);

            // A pair waits, and what it selects is visual mode, which the next operator takes.
            editor.SetCaret(0);
            TestUi.PressKey(host, Key.K, Ctrl);
            Assert.Equal("Ctrl+K ...", editor.KeymapStatus);
            TestUi.PressKey(host, Key.L, Ctrl);
            Assert.Contains("VISUAL", editor.KeymapStatus, StringComparison.Ordinal);
            TestUi.TypeText(host, "d");
            Assert.Equal("two\nthree", editor.Text);
            Assert.Contains("NORMAL", editor.KeymapStatus, StringComparison.Ordinal);

            // While a search is typed the keys belong to it; in insert mode those of the profile work as well.
            TestUi.TypeText(host, "/th");
            TestUi.PressKey(host, Key.F7);
            Assert.Equal("/th", editor.KeymapStatus);
            TestUi.PressKey(host, Key.Escape);
            TestUi.TypeText(host, "i");
            TestUi.PressKey(host, Key.D, Ctrl);
            Assert.Contains("INSERT", editor.KeymapStatus, StringComparison.Ordinal);
            Assert.Equal(3, editor.Editor.Document.LineCount);
        }
    }

    [AvaloniaFact]
    public void Save_undo_completion_and_close_can_have_keys()
    {
        var (env, host, editor) = Open("ab", Profile("", ("F5", "Save"), ("F6", "Undo"), ("F7", "Close"), ("F8", "DeleteLines"), ("F9", "ShowCompletion")));
        using (env)
        {
            int saves = 0, closes = 0;
            editor.SaveRequested += (_, _) => saves++;
            editor.CloseRequested += (_, save) => closes += save ? 100 : 1;
            TestUi.HoldKey(host, Key.F5);
            TestUi.HoldKey(host, Key.F5);
            Assert.Equal(1, saves);
            TestUi.ReleaseKey(host, Key.F5);
            TestUi.PressKey(host, Key.F5);
            Assert.Equal(2, saves);
            TestUi.PressKey(host, Key.F8);
            Assert.Equal(string.Empty, editor.Text);
            TestUi.PressKey(host, Key.F6);
            Assert.Equal("ab", editor.Text);
            TestUi.PressKey(host, Key.F7);
            Assert.Equal(1, closes);
            TestUi.PressKey(host, Key.F9);
        }
    }

    // ---- the window ------------------------------------------------------------------------------------------------------

    private static void Press(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        TestUi.Settle();
    }

    private static void Click(MenuItem item)
    {
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        TestUi.Settle();
    }

    private static IReadOnlyList<MenuItem> Menu(KeybindProfilesWindow window, string button) =>
        ((MenuFlyout)TestUi.Find<Button>(window, button).Flyout!).Items.OfType<MenuItem>().ToArray();

    private static string[] Chips(KeybindProfilesWindow window, EditorCommand command) =>
        ((Grid)TestUi.Find<Button>(window, "Add" + command).Parent!).GetVisualDescendants().OfType<Border>().Where(border => border.Classes.Contains("key")).Select(border => (string)border.Tag!).ToArray();

    private static KeybindProfile Saved(TestSession test) => Assert.Single(KeybindProfiles.Parse(test.Environment.Options.ScriptKeyProfiles));

    [AvaloniaFact]
    public async Task A_profile_is_made_from_an_editor_and_is_in_use_at_once()
    {
        using TestSession test = Helpers.Session();
        var window = Helpers.Open<KeybindProfilesWindow>(test, ToolIds.KeybindProfiles);
        Assert.True(TestUi.Find<StackPanel>(window, "EmptyPanel").IsVisible);
        Shots.Save(window, "keybind-profiles-empty");

        Press(TestUi.Find<Button>(window, "FirstButton"));
        var dialog = await Helpers.FindWindowAsync<NewProfileDialog>();
        TestUi.Find<TextBox>(dialog, "ProfileName").Text = "  ";
        Press(TestUi.Find<Button>(dialog, "ProfileCreate"));
        Assert.True(TestUi.Find<TextBlock>(dialog, "ProfileProblem").IsVisible);
        TestUi.Find<TextBox>(dialog, "ProfileName").Text = "Mine";
        var start = TestUi.Find<ComboBox>(dialog, "ProfileStart");
        Assert.Equal(["Nothing", "VS Code", "JetBrains", "Sublime Text", "Neovim"], start.Items.OfType<ComboBoxItem>().Select(item => (string)item.Content!));
        Assert.Equal(1, start.SelectedIndex);
        start.SelectedIndex = 3;
        Shots.Save(dialog, "keybind-profiles-new");
        Press(TestUi.Find<Button>(dialog, "ProfileCreate"));
        await TestUi.WaitUntilAsync(() => window.Profile is not null);

        Assert.Equal("sublime", Saved(test).Base);
        Assert.True(test.Environment.Options.ScriptKeybinds);
        Assert.Equal("custom:Mine", test.Environment.Options.ScriptKeymap);
        Assert.True(TestUi.Find<CheckBox>(window, "UseBox").IsChecked);
        Assert.Equal(["Ctrl+Shift+Up"], Chips(window, EditorCommand.MoveLinesUp));
        TestUi.Find<CheckBox>(window, "UseBox").IsChecked = false;
        TestUi.Settle();
        Assert.False(test.Environment.Options.ScriptKeybinds);
    }

    [AvaloniaFact]
    public async Task Keys_are_picked_from_the_editors_pressed_and_removed()
    {
        using TestSession test = Helpers.Session(options: Using(Profile("vscode")));
        var window = Helpers.Open<KeybindProfilesWindow>(test, ToolIds.KeybindProfiles);
        MenuItem[] choices = Menu(window, "AddMoveLinesUp").ToArray();
        Assert.Equal(["Press a key...", "JetBrains:  Shift+Alt+Up", "JetBrains:  Ctrl+Shift+Up", "Sublime Text:  Ctrl+Shift+Up"], choices.Select(item => (string)item.Header!));
        // Shift+Alt+Up copies lines in VS Code: it goes from there to the command it is given to.
        Click(choices[1]);
        Assert.Equal(["Alt+Up", "Shift+Alt+Up"], Chips(window, EditorCommand.MoveLinesUp));
        Assert.Empty(Chips(window, EditorCommand.CopyLinesUp));
        Assert.Contains("Copy lines up", TestUi.Find<TextBlock>(window, "StatusText").Text, StringComparison.Ordinal);

        Click(Menu(window, "AddFormat")[0]);
        var capture = await Helpers.FindWindowAsync<KeyCaptureDialog>();
        TestUi.PressKey(capture, Key.A);
        Assert.Equal(string.Empty, capture.Keys);
        TestUi.PressKey(capture, Key.D, Ctrl);
        Assert.Contains("Select the next occurrence", TestUi.Find<TextBlock>(capture, "CaptureMessage").Text, StringComparison.Ordinal);
        Shots.Save(capture, "keybind-profiles-press");
        TestUi.PressKey(capture, Key.Back);
        TestUi.PressKey(capture, Key.K, Ctrl);
        TestUi.PressKey(capture, Key.P, Ctrl | Shift);
        Assert.Equal("Ctrl+K Ctrl+Shift+P", capture.Keys);
        TestUi.PressKey(capture, Key.Enter);
        await TestUi.WaitUntilAsync(() => Saved(test).Keys.Count == 2);
        Assert.Contains("Ctrl+K Ctrl+Shift+P", Chips(window, EditorCommand.Format));
        Shots.Save(window, "keybind-profiles");

        Press(TestUi.FindAll<Button>(window).Single(button => button.Classes.Contains("remove") && (string)button.Tag! == "Alt+Up"));
        Assert.Equal(["Shift+Alt+Up"], Chips(window, EditorCommand.MoveLinesUp));
        Press(TestUi.FindAll<Button>(window).Single(button => button.Classes.Contains("remove") && (string)button.Tag! == "Shift+Alt+Up"));
        Assert.Empty(Chips(window, EditorCommand.MoveLinesUp));
        Assert.Equal(["Shift+Alt+Up"], Chips(window, EditorCommand.CopyLinesUp));

        Press(TestUi.Find<Button>(window, "ResetButton"));
        await TestUi.WaitUntilAsync(() => RcWindow.OpenWindows.OfType<RcDialog>().Any());
        TestUi.FindDialog().Accept();
        await TestUi.WaitUntilAsync(() => Saved(test).Keys.Count == 0);
        Assert.Equal(["Alt+Up"], Chips(window, EditorCommand.MoveLinesUp));
    }

    [AvaloniaFact]
    public void The_list_stays_where_it_is_when_a_key_changes()
    {
        using TestSession test = Helpers.Session(options: Using(Profile("vscode")));
        var window = Helpers.Open<KeybindProfilesWindow>(test, ToolIds.KeybindProfiles);
        var scroll = TestUi.Find<ScrollViewer>(window, "Scroll");
        scroll.Offset = new Avalonia.Vector(0, 700);
        TestUi.Settle();
        Button remove = TestUi.FindAll<Button>(window).Single(button => button.Classes.Contains("remove") && (string)button.Tag! == "Ctrl+H");
        TestUi.Click(remove);
        Assert.Empty(Chips(window, EditorCommand.Replace));
        Assert.Equal(700, scroll.Offset.Y);
        TestUi.Click(TestUi.Find<Button>(window, "AddReplace"));
        Click(Menu(window, "AddReplace").First(item => ((string)item.Header!).StartsWith("JetBrains", StringComparison.Ordinal)));
        Assert.Equal(["Ctrl+R"], Chips(window, EditorCommand.Replace));
        Assert.Equal(700, scroll.Offset.Y);
    }

    [AvaloniaFact]
    public void Escape_leaves_the_key_as_it_was()
    {
        using TestSession test = Helpers.Session(options: Using(Profile("vscode")));
        var window = Helpers.Open<KeybindProfilesWindow>(test, ToolIds.KeybindProfiles);
        Click(Menu(window, "AddFormat")[0]);
        var capture = Helpers.FindWindow<KeyCaptureDialog>();
        TestUi.PressKey(capture, Key.F9);
        TestUi.PressKey(capture, Key.Escape);
        Assert.True(capture.IsClosed);
        Assert.Empty(Saved(test).Keys);
    }

    [AvaloniaFact]
    public void The_list_is_searched_and_the_base_and_the_keys_of_an_editor_are_changed()
    {
        using TestSession test = Helpers.Session(options: Using(Profile("vscode", ("F6", "DeleteLines"))));
        var window = Helpers.Open<KeybindProfilesWindow>(test, ToolIds.KeybindProfiles);
        var search = TestUi.Find<TextBox>(window, "SearchBox");
        search.Text = "comment";
        TestUi.Settle();
        Assert.Null(TestUi.TryFind<Button>(window, "AddMoveLinesUp"));
        Assert.NotNull(TestUi.TryFind<Button>(window, "AddToggleBlockComment"));
        search.Text = "f6";
        TestUi.Settle();
        Assert.NotNull(TestUi.TryFind<Button>(window, "AddDeleteLines"));
        search.Text = string.Empty;
        TestUi.Settle();

        var bases = TestUi.Find<ComboBox>(window, "BaseBox");
        Assert.False(TestUi.Find<TextBlock>(window, "ModesText").IsVisible);
        bases.SelectedIndex = 4;
        TestUi.Settle();
        Assert.True(TestUi.Find<TextBlock>(window, "ModesText").IsVisible);
        Assert.Equal(["F6"], Chips(window, EditorCommand.DeleteLines));
        Assert.Equal("nvim", Saved(test).Base);

        IReadOnlyList<MenuItem> editors = Menu(window, "AddFromButton");
        Assert.Equal(["VS Code", "JetBrains", "Sublime Text"], editors.Select(item => (string)item.Header!));
        Click(editors[1]);
        Assert.Equal(["F6", "Ctrl+Y"], Chips(window, EditorCommand.DeleteLines));
    }

    [AvaloniaFact]
    public async Task A_profile_is_renamed_copied_and_deleted()
    {
        using TestSession test = Helpers.Session(options: Using(Profile("jetbrains", ("F6", "DeleteLines"))));
        var window = Helpers.Open<KeybindProfilesWindow>(test, ToolIds.KeybindProfiles);
        Press(TestUi.Find<Button>(window, "RenameButton"));
        RcDialog prompt = TestUi.FindDialog();
        TestUi.Find<TextBox>(prompt, Dialogs.InputName).Text = "Better";
        prompt.Accept();
        await TestUi.WaitUntilAsync(() => Saved(test).Name == "Better");
        Assert.Equal("custom:Better", test.Environment.Options.ScriptKeymap);

        Press(TestUi.Find<Button>(window, "NewButton"));
        var dialog = await Helpers.FindWindowAsync<NewProfileDialog>();
        var start = TestUi.Find<ComboBox>(dialog, "ProfileStart");
        start.SelectedIndex = start.Items.Count - 1;
        TestUi.Find<TextBox>(dialog, "ProfileName").Text = "better";
        Press(TestUi.Find<Button>(dialog, "ProfileCreate"));
        Assert.False(dialog.IsClosed);
        TestUi.Find<TextBox>(dialog, "ProfileName").Text = "Copy";
        Press(TestUi.Find<Button>(dialog, "ProfileCreate"));
        await TestUi.WaitUntilAsync(() => window.Profile?.Name == "Copy");
        Assert.Equal("DeleteLines", window.Profile!.Keys["F6"]);

        Press(TestUi.Find<Button>(window, "DeleteButton"));
        TestUi.FindDialog().Accept();
        await TestUi.WaitUntilAsync(() => window.Profile?.Name == "Better");
        Assert.Equal("Better", Saved(test).Name);
        Assert.Equal("jetbrains", test.Environment.Options.ScriptKeymap);
        Assert.True(test.Environment.Options.ScriptKeybinds);
    }
}
