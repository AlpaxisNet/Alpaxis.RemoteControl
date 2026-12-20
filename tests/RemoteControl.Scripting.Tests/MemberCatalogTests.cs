using RemoteControl.Scripting.Server;

namespace RemoteControl.Scripting.Tests;

public sealed class MemberCatalogTests
{
    [Fact]
    public void GuiControl_members_include_width_and_show()
    {
        Assert.Contains(GuiCatalog.ControlMembers, member => member.Name == "width" && member.Kind == ServerMemberKind.Property);
        Assert.Contains(GuiCatalog.ControlMembers, member => member.Name == "show" && member.Kind == ServerMemberKind.Function);
        Assert.All(GuiCatalog.ControlMembers, member => Assert.Equal("GuiControl", member.Receiver));
    }

    [Fact]
    public void GuiControl_profile_property_has_the_profile_type()
    {
        ServerMember profile = Assert.Single(GuiCatalog.ControlMembers, member => member.Name == "profile");
        Assert.Equal("GuiControlProfile", profile.Returns);
    }

    [Fact]
    public void Profile_members_include_fontColor_with_type()
    {
        ServerMember fontColor = Assert.Single(GuiCatalog.ProfileMembers, member => member.Name == "fontColor");
        Assert.Equal("array", fontColor.Returns);
        Assert.Equal(ServerMemberKind.Property, fontColor.Kind);
        Assert.Equal("GuiControlProfile", fontColor.Receiver);
    }

    [Fact]
    public void Profile_members_cover_the_servers_52_entries_once_each()
    {
        Assert.Equal(52, GuiCatalog.ProfileMembers.Count);
        Assert.Equal(52, GuiCatalog.ProfileMembers.Select(member => member.Name.ToLowerInvariant()).Distinct().Count());
        ServerMember width = Assert.Single(GuiCatalog.ProfileMembers, member => member.Name == "getTextWidth");
        Assert.Equal(ServerMemberKind.Function, width.Kind);
        Assert.Equal("integer", width.Returns);
        Assert.Equal(["text"], width.Parameters);
    }

    [Fact]
    public void IsControlType_knows_window_and_not_player()
    {
        Assert.True(GuiCatalog.IsControlType("GuiWindowCtrl"));
        Assert.True(GuiCatalog.IsControlType("guitextctrl"));
        Assert.True(GuiCatalog.IsControlType("GuiControl"));
        Assert.False(GuiCatalog.IsControlType("TServerPlayer"));
        Assert.False(GuiCatalog.IsControlType("GuiNoSuchCtrl"));
        Assert.False(GuiCatalog.IsControlType(""));
        Assert.False(GuiCatalog.IsControlType(null!));
    }

    [Fact]
    public void ApiDefinitionSet_MembersOf_returns_dotted_members()
    {
        ApiDefinitionSet set = ApiDefinitionSet.Create(
        [
            new ApiDefinition("GuiWindowCtrl.title", "property"),
            new ApiDefinition("GuiWindowCtrl.canClose", "property", returns: "boolean"),
            new ApiDefinition("GuiWindowCtrlExtra.other", "property"),
            new ApiDefinition("GuiTextCtrl.text", "property"),
        ]);

        IReadOnlyList<ApiDefinition> members = set.MembersOf("guiwindowctrl");

        Assert.Equal(["canClose", "title"], members.Select(member => member.Name).ToArray());
        Assert.Equal("boolean", members[0].Returns);
        Assert.Equal("property", members[0].Type);
        Assert.Empty(set.MembersOf("NoSuchType"));
        Assert.Empty(set.MembersOf(""));
        Assert.Empty(set.MembersOf(null!));
    }
}
