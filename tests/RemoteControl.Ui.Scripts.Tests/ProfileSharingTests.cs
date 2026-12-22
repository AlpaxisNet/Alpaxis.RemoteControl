using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using RemoteControl.Core;
using RemoteControl.Ui.Common;
using RemoteControl.Ui.Shell;
using RemoteControl.Ui.TestKit;

namespace RemoteControl.Ui.Scripts.Tests;

/// <summary>Keybind profiles given to others as text, and what is taken from a text that anyone may have written.</summary>
public sealed class ProfileSharingTests
{
    private static KeybindProfile Mine { get; } = new("Mine", "vscode", new Dictionary<string, string> { ["Ctrl+Shift+\\"] = "Save", ["Ctrl+`"] = "Format", ["Ctrl+D"] = "", ["Ctrl+K Ctrl+P"] = "Find" });

    private static string Text(string keys, string name = "Mine", string from = "vscode") => "{\"name\":\"" + name + "\",\"base\":\"" + from + "\",\"keys\":{" + keys + "}}";

    [Fact]
    public void A_profile_comes_back_as_it_was_shared()
    {
        string text = ProfileSharing.Export(Mine);
        Assert.StartsWith("```json\n{", text, StringComparison.Ordinal);
        foreach (string pasted in new[] { text, "look at my keys: " + text + " nice?", text.Replace("```json\n", "", StringComparison.Ordinal).Replace("\n```", "", StringComparison.Ordinal), text.Replace("\n", "\r\n", StringComparison.Ordinal) })
        {
            ProfileImport import = ProfileSharing.Import(pasted);
            Assert.Equal(string.Empty, import.Message);
            Assert.Equal(("Mine", "vscode"), (import.Profile!.Name, import.Profile.Base));
            Assert.Equal(Mine.Keys, import.Profile.Keys);
        }
    }

    [Theory]
    [InlineData("hello")]
    [InlineData("{}")]
    [InlineData("}{")]
    [InlineData("{\"name\":\"Mine\"}")]
    [InlineData("{\"name\":5,\"base\":\"\",\"keys\":{}}")]
    [InlineData("{\"name\":\"a\",\"base\":\"\",\"keys\":[]}")]
    [InlineData("{\"name\":\"a\",\"base\":\"vscode\",\"keys\":{\"F5\":\"Find\"")]
    [InlineData("{\"name\":\"\\ud800\",\"base\":\"vscode\",\"keys\":{}}")]
    [InlineData("{\"name\":\"a\",\"base\":\"emacs\",\"keys\":{}}")]
    public void A_text_that_is_no_profile_says_why(string text)
    {
        ProfileImport import = ProfileSharing.Import(text);
        Assert.Null(import.Profile);
        Assert.NotEmpty(import.Message);
    }

    [Fact]
    public void Only_what_is_known_is_taken_from_it()
    {
        ProfileImport import = ProfileSharing.Import(Text("\"Alt+Ctrl+P\":\"Find\",\"A\":\"DeleteLines\",\"F5\":\"FormatDisk\",\"F6\":7,\"F7\":\"3\",\"F8\":\"Save\""));
        Assert.Equal(["Ctrl+Alt+P", "F8"], import.Profile!.Keys.Keys);
        Assert.Contains("A (DeleteLines), F5 (FormatDisk), F6 and 1 more", import.Message, StringComparison.Ordinal);
        Assert.Null(ProfileSharing.Import(Text(string.Join(',', Enumerable.Range(0, 2000).Select(i => "\"F" + i + "\":\"Find\"")))).Profile);
        Assert.Null(ProfileSharing.Import(new string(' ', 200_000) + Text("")).Profile);
    }

    [Fact]
    public void The_name_can_be_shown_and_is_free()
    {
        Assert.Equal("ab", ProfileSharing.Import(Text("", "\\u202ea\\u0000\\nb ")).Profile!.Name);
        Assert.Equal("Imported keybinds", ProfileSharing.Import(Text("", " \\u200b ")).Profile!.Name);
        string longest = ProfileSharing.Import(Text("", new string('x', 500))).Profile!.Name;
        Assert.Equal(KeybindProfiles.MaximumNameLength, longest.Length);
        KeybindProfile[] profiles = [Mine, Mine with { Name = "mine 2" }, Mine with { Name = longest }];
        Assert.Equal("Mine 3", ProfileSharing.FreeName("Mine", profiles));
        Assert.Equal("Yours", ProfileSharing.FreeName("Yours", profiles));
        Assert.Null(KeybindProfiles.NameProblem(ProfileSharing.FreeName(longest, profiles), profiles));
    }

    private static void Press(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        TestUi.Settle();
    }

    [AvaloniaFact]
    public async Task A_copied_profile_is_offered_and_imported_under_a_free_name()
    {
        using TestSession test = Helpers.Session(options: options => options with { ScriptKeyProfiles = KeybindProfiles.Write([Mine]) });
        var window = Helpers.Open<KeybindProfilesWindow>(test, ToolIds.KeybindProfiles);
        Press(TestUi.Find<Button>(window, "CopyButton"));
        await TestUi.WaitUntilAsync(() => TestUi.Find<TextBlock>(window, "StatusText").Text is { Length: > 0 });
        Assert.Equal(ProfileSharing.Export(Mine), await ClipboardHelper.GetTextAsync(window));

        Press(TestUi.Find<Button>(window, "ImportButton"));
        var dialog = await Helpers.FindWindowAsync<ImportProfileDialog>();
        var name = TestUi.Find<TextBox>(dialog, "ImportName");
        await TestUi.WaitUntilAsync(() => name.Text == "Mine 2");
        Assert.Contains("VS Code, with 4 changes", TestUi.Find<TextBlock>(dialog, "ImportFound").Text, StringComparison.Ordinal);
        Shots.Save(dialog, "keybind-profiles-import");
        name.Text = "mine";
        TestUi.Settle();
        Assert.False(TestUi.Find<Button>(dialog, "ImportAccept").IsEnabled);
        name.Text = "Theirs";
        TestUi.Settle();
        Press(TestUi.Find<Button>(dialog, "ImportAccept"));
        await TestUi.WaitUntilAsync(() => window.Profile?.Name == "Theirs");
        IReadOnlyList<KeybindProfile> saved = KeybindProfiles.Parse(test.Environment.Options.ScriptKeyProfiles);
        Assert.Equal(["Mine", "Theirs"], saved.Select(profile => profile.Name));
        Assert.Equal(Mine.Keys, saved[1].Keys);
        Assert.Equal("custom:Theirs", test.Environment.Options.ScriptKeymap);
        Assert.True(test.Environment.Options.ScriptKeybinds);
        Shots.Save(window, "keybind-profiles-share");
    }

    [AvaloniaFact]
    public async Task A_text_that_is_no_profile_cannot_be_imported()
    {
        using TestSession test = Helpers.Session();
        var window = Helpers.Open<KeybindProfilesWindow>(test, ToolIds.KeybindProfiles);
        Assert.False(TestUi.Find<Button>(window, "CopyButton").IsEnabled);
        await ClipboardHelper.SetTextAsync(window, "a password");
        Press(TestUi.Find<Button>(window, "ImportButton"));
        var dialog = await Helpers.FindWindowAsync<ImportProfileDialog>();
        var text = TestUi.Find<TextBox>(dialog, "ImportText");
        Assert.True(string.IsNullOrEmpty(text.Text));
        text.Text = "{\"name\":\"Mine\",\"base\":\"vscode\",\"keys\":{\"F5\"";
        TestUi.Settle();
        Assert.False(TestUi.Find<Button>(dialog, "ImportAccept").IsEnabled);
        Assert.True(TestUi.Find<TextBlock>(dialog, "ImportProblem").IsVisible);
        Shots.Save(dialog, "keybind-profiles-import-damaged");
        Press(TestUi.Find<Button>(dialog, "ImportCancel"));
        Assert.Empty(test.Environment.Options.ScriptKeyProfiles);
    }
}
