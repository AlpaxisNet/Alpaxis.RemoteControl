namespace RemoteControl.Core.Tests;

public sealed class KeybindProfilesTests
{
    private static KeybindProfile Profile(string name, string from, params (string Keys, string Command)[] keys) =>
        new(name, from, keys.ToDictionary(item => item.Keys, item => item.Command));

    [Fact]
    public void Profiles_are_written_as_one_line_and_read_back()
    {
        KeybindProfile[] profiles = [Profile("Meu \"perfil\" ção", "vscode", ("Ctrl++", "Unfold"), ("Ctrl+Shift+\\", ""), ("Ctrl+K Ctrl+C", "AddLineComment")), Profile("Empty", "")];
        string written = KeybindProfiles.Write(profiles);
        Assert.DoesNotContain('\n', written);
        Assert.Contains("Ctrl++", written, StringComparison.Ordinal);
        IReadOnlyList<KeybindProfile> read = KeybindProfiles.Parse(written);
        Assert.Equal(["Meu \"perfil\" ção", "Empty"], read.Select(profile => profile.Name));
        Assert.Equal(["vscode", ""], read.Select(profile => profile.Base));
        Assert.Equal(profiles[0].Keys, read[0].Keys);
        Assert.Empty(read[1].Keys);
        Assert.Equal(string.Empty, KeybindProfiles.Write([]));
    }

    [Theory]
    [InlineData("")]
    [InlineData("nonsense")]
    [InlineData("{}")]
    [InlineData("[1, null, [], {\"base\":\"vscode\"}, {\"name\":\"  \"}]")]
    public void A_damaged_value_has_no_profiles(string value) => Assert.Empty(KeybindProfiles.Parse(value));

    [Fact]
    public void What_is_no_profile_is_left_out_and_the_rest_stays()
    {
        IReadOnlyList<KeybindProfile> read = KeybindProfiles.Parse("[{\"name\":\"a\",\"base\":5,\"keys\":{\"F5\":\"Find\",\"F6\":7}},{\"name\":\"A\"},{\"name\":\"b\",\"keys\":[]}]");
        Assert.Equal(["a", "b"], read.Select(profile => profile.Name));
        Assert.Equal(string.Empty, read[0].Base);
        Assert.Equal("Find", Assert.Single(read[0].Keys).Value);
    }

    [Fact]
    public void The_options_keep_profiles_and_choose_one_by_its_name()
    {
        using var install = new TestInstall();
        var store = new OptionsStore(install.Paths);
        store.Load();
        KeybindProfile mine = Profile("Mine", "sublime", ("F5", "Find"));
        store.Update(options => options with { ScriptKeyProfiles = KeybindProfiles.Write([Profile("Other", ""), mine]), ScriptKeymap = mine.OptionValue });

        var again = new OptionsStore(install.Paths);
        again.Load();
        Assert.Equal("custom:Mine", again.Current.ScriptKeymap);
        Assert.Equal("sublime", KeybindProfiles.Chosen(again.Current)!.Base);
        Assert.Null(KeybindProfiles.Chosen(again.Current with { ScriptKeymap = "custom:Gone" }));
        Assert.Null(KeybindProfiles.Chosen(again.Current with { ScriptKeymap = "vscode" }));
    }

    [Fact]
    public void A_name_is_needed_and_is_used_once()
    {
        KeybindProfile[] others = [Profile("Mine", "")];
        Assert.Null(KeybindProfiles.NameProblem("Yours", others));
        Assert.NotNull(KeybindProfiles.NameProblem("", others));
        Assert.NotNull(KeybindProfiles.NameProblem("mine", others));
        Assert.NotNull(KeybindProfiles.NameProblem("a\nb", others));
        Assert.NotNull(KeybindProfiles.NameProblem(new string('x', KeybindProfiles.MaximumNameLength + 1), others));
    }
}
