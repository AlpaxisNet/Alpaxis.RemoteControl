using RemoteControl.Scripting.Server;

namespace RemoteControl.Scripting.Tests;

public sealed class AlpaxisDefinitionsTests
{
    private static readonly ApiDefinitionSet Set = ApiDefinitionSet.CreateWithAlpaxis([new ApiDefinition("alpha", "function")]);

    [Theory]
    [InlineData("gamepadbutton")]
    [InlineData("getmicrogain")]
    [InlineData("setvoicewords")]
    [InlineData("onVoiceWord")]
    [InlineData("onGamepadButton")]
    [InlineData("setshadowcaster")]
    [InlineData("get3DObjectAtMouse")]
    [InlineData("texel")]
    public void New_global_definitions_are_found(string name) => Assert.NotNull(Set.Find(name));

    [Theory]
    [InlineData("Shader", "pass")]
    [InlineData("Light", "radius")]
    [InlineData("ParticleSystem", "burst")]
    [InlineData("GuiHtmlCtrl", "loadhtml")]
    [InlineData("GameObject", "movetype")]
    [InlineData("Sky", "fogColor")]
    [InlineData("ActionMap", "bind")]
    public void New_members_are_listed_under_their_type(string type, string member) =>
        Assert.Contains(Set.MembersOf(type), definition => definition.Name.Equals(member, StringComparison.OrdinalIgnoreCase));

    [Fact]
    public void Without_a_loaded_source_only_the_built_ins_are_present() => Assert.Null(ApiDefinitionSet.BuiltInOnly.Find("gamepadbutton"));

    [Fact]
    public void The_source_own_entry_wins()
    {
        ApiDefinitionSet set = ApiDefinitionSet.CreateWithAlpaxis([new ApiDefinition("gamepadcount", "function", null, "void", "clientside", "from the source")]);
        Assert.Equal("from the source", set.Find("gamepadcount")!.Description);
    }

    [Fact]
    public void Gui_html_control_is_a_control_type() => Assert.True(GuiCatalog.IsControlType("GuiHtmlCtrl"));

    [Fact]
    public void Optional_parameters_do_not_raise_the_minimum()
    {
        ApiDefinition bloom = Assert.IsType<ApiDefinition>(Set.Find("bloom"));
        ApiFunctionSignature signature = ApiFunctionSignature.FromParameters(bloom.Name, bloom.Parameters);
        Assert.Equal(1, signature.MinimumParameters);
        Assert.Equal(2, signature.MaximumParameters);
    }

    [Fact]
    public void Server_side_voice_and_discord_members_exist()
    {
        Assert.Contains(ServerCatalog.MembersOf("TServerPlayer"), member => member.Name == "voicerange");
        Assert.Contains(ServerCatalog.MembersOf("TServerPlayer"), member => member.Name == "savevoice" && member.Kind == ServerMemberKind.Function);
        Assert.Contains(ServerCatalog.Globals, member => member.Name == "findrc");
        Assert.Contains(ServerCatalog.Events, member => member.Name == "onStartedTalking");
        Assert.Contains(ServerCatalog.MembersOf("TDiscordBot"), member => member.Name == "sendmessage");
        Assert.Contains("TDiscordBot", ServerCatalog.Receivers);
    }

    [Fact]
    public void No_alpaxis_definition_duplicates_another()
    {
        var names = ApiDefinitionSet.AlpaxisDefinitions.Select(definition => definition.SearchName).ToList();
        Assert.Equal(names.Count, names.Distinct().Count());
    }
}
