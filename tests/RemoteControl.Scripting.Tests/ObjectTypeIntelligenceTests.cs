using RemoteControl.Scripting.Intelligence;
using RemoteControl.Scripting.Semantics;

namespace RemoteControl.Scripting.Tests;

/// <summary>The objects that come out of lists, Gui controls, sockets and particle emitters: what the editor offers after them.</summary>
public sealed class ObjectTypeIntelligenceTests
{
    private const string Client = "//#CLIENTSIDE\n";

    // The API source writes some members with their type and help in the name.
    private static readonly ApiDefinitionSet Api = ApiDefinitionSet.Create(
    [
        new ApiDefinition("TSocket.error - string", "property"),
        new ApiDefinition("TSocket.enablessl - boolean - enables SSL on the connection", "property"),
        new ApiDefinition("TSocket.connecttoservice", "function", ["service"]),
    ]);

    private static CompletionItem[] Items(string body, bool client = false, bool whole = false, IClassSource? classes = null)
    {
        string text = (client ? Client : string.Empty) + (whole ? body : "function onCreated() { " + body + " }");
        int caret = text.IndexOf('|', StringComparison.Ordinal);
        var context = new IntelligenceContext(ScriptModel.Build(text.Remove(caret, 1)), Api, classes ?? NoClassSource.Instance, NoGameNames.Instance);
        return ScriptIntelligence.Complete(context, caret, CompletionTrigger.UserRequested)?.Items.ToArray() ?? [];
    }

    private static string[] Names(string body, bool client = false, bool whole = false) =>
        Items(body, client, whole).Select(item => item.InsertText).ToArray();

    [Theory]
    [InlineData("level.players[0].|", "account")]
    [InlineData("allplayers[0].|", "account")]
    [InlineData("players[temp.i + 1].|", "account")]
    [InlineData("findnearestplayers(1, 2)[0].|", "account")]
    [InlineData("level.findareaplayers(1, 2, 3, 4)[0].|", "account")]
    [InlineData("findplayersbyguild(\"a\")[0].|", "account")]
    [InlineData("findnearestplayer(1, 2).|", "account")]
    [InlineData("findrc(\"a\").|", "account")]
    [InlineData("with (level.players[0]) { this.| }", "account")]
    [InlineData("for (temp.p: level.players) { temp.p.| }", "account")]
    [InlineData("for (temp.p : allplayers) { temp.p.| }", "account")]
    [InlineData("for (temp.p: findnearestplayers(1, 2)) { temp.p.| }", "account")]
    [InlineData("temp.list = level.players; for (temp.p: temp.list) { temp.p.| }", "account")]
    [InlineData("temp.p = level.players[0]; temp.p.|", "account")]
    [InlineData("temp.list = allplayers; temp.list[0].|", "account")]
    [InlineData("level.npcs[0].|", "hurtdx")]
    [InlineData("npcs[0].|", "hurtdx")]
    [InlineData("findareanpcs(1, 2, 3, 4)[0].|", "hurtdx")]
    [InlineData("putnpc2(1, 2, \"\").|", "hurtdx")]
    [InlineData("level.putnpc2(1, 2, \"\").|", "hurtdx")]
    [InlineData("temp.n = level.putnpc2(1, 2, \"\"); temp.n.|", "hurtdx")]
    [InlineData("findplayer(\"a\").level.players[0].|", "account")]
    [InlineData("temp.l = findplayer(\"a\").level; temp.l.|", "putnpc2")]
    [InlineData("temp.p = player; temp.p.|", "account")]
    public void An_element_of_a_list_is_what_the_list_holds(string body, string member) => Assert.Contains(member, Names(body));

    [Fact]
    public void A_member_typed_in_one_function_is_known_in_another() =>
        Assert.Contains("account", Names("function onCreated() { this.p = level.players[0]; } function onTimeout() { this.p.| }", whole: true));

    [Theory]
    [InlineData("level.players.|")]
    [InlineData("temp.list = allplayers; temp.list.|")]
    public void A_list_itself_is_an_array(string body)
    {
        string[] names = Names(body);
        Assert.Contains("size", names);
        Assert.DoesNotContain("account", names);
    }

    [Theory]
    [InlineData("getnearestplayers(1, 2)[0].|")] // indices, not players
    [InlineData("level.getareanpcs(1, 2, 3, 4)[0].|")]
    [InlineData("temp.n = findplayer(\"a\").account; temp.n.|")]
    [InlineData("temp.b = level.players[0] == player; temp.b.|")]
    [InlineData("temp.list = {1, 2}; temp.list[0].|")]
    public void What_is_not_a_player_gets_no_player_members(string body) => Assert.DoesNotContain("account", Names(body));

    [Fact]
    public void A_parameter_hides_the_list_of_the_same_name() =>
        Assert.DoesNotContain("account", Names("function f(players) { players[0].| }", whole: true));

    [Theory]
    [InlineData("temp.t = new GuiTreeViewCtrl(\"T\"); temp.t.|", "expandondoubleclick")]
    [InlineData("temp.t = new GuiTreeViewCtrl(\"T\"); temp.t.|", "addnodebypath")]
    [InlineData("temp.t = new GuiTreeViewCtrl(\"T\"); temp.t.|", "canMove")]
    [InlineData("new GuiTreeViewCtrl(\"T\") { | }", "expandondoubleclick")]
    [InlineData("temp.t = new GuiTreeViewCtrl(\"T\"); temp.n = temp.t.addnodebypath(\"a/b\", \"/\"); temp.n.|", "addnode")]
    [InlineData("temp.t = new GuiTreeViewCtrl(\"T\"); temp.t.getselectednode().|", "addnode")]
    [InlineData("temp.t = new GuiTreeViewCtrl(\"T\"); temp.t.getselectednode().parent.|", "addnode")]
    [InlineData("temp.l = new GuiTextListCtrl(\"L\"); temp.l.|", "clearrows")]
    [InlineData("temp.l = new GuiTextListCtrl(\"L\"); with (temp.l.addrow(0, \"a\")) { this.| }", "sortvalue")]
    [InlineData("temp.l = new GuiPopUpMenuCtrl(\"L\"); temp.l.addrow(0, \"a\").|", "sortvalue")]
    [InlineData("temp.w = new GuiWindowCtrl(\"W\"); temp.w.parent.|", "canMove")]
    [InlineData("temp.w = new GuiWindowCtrl(\"W\"); temp.w.getParent().|", "canMove")]
    [InlineData("temp.w = new GuiWindowCtrl(\"W\"); temp.w.controls[0].|", "canMove")]
    [InlineData("temp.w = new GuiWindowCtrl(\"W\"); temp.w.createanimation().|", "transition")]
    [InlineData("temp.w = new GuiWindowCtrl(\"W\"); temp.w.profile.|", "fontColor")]
    [InlineData("temp.i = new GuiShowImgCtrl(\"I\"); temp.i.|", "rotation")]
    public void A_Gui_control_and_what_it_returns_have_their_members(string body, string member) => Assert.Contains(member, Names(body, client: true));

    [Fact]
    public void A_control_offers_only_its_own_kind()
    {
        Assert.DoesNotContain("addnodebypath", Names("temp.w = new GuiWindowCtrl(\"W\"); temp.w.|", client: true));
        string[] names = Names("temp.t = new GuiTreeViewCtrl(\"T\"); temp.t.|", client: true);
        Assert.Equal(names.Length, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_socket_has_its_members_on_both_sides(bool client)
    {
        string[] names = Names("temp.s = new TSocket(\"S\"); temp.s.|", client);
        foreach (string member in new[] { "connect", "send", "bind", "close", "error", "enablessl", "packagedelimiter" }) Assert.Contains(member, names);
        Assert.All(names, name => Assert.DoesNotContain(' ', name));
        Assert.Equal(names.Length, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains("send", Names("temp.s = new TSocket(\"S\"); temp.s.parent.|", client));
    }

    [Fact]
    public void The_API_adds_what_the_tables_do_not_have() =>
        Assert.Contains("connecttoservice", Names("temp.s = new TSocket(\"S\"); temp.s.|", client: true));

    [Fact]
    public void A_name_of_the_API_that_carries_its_type_and_help_is_split()
    {
        ApiDefinition member = Assert.Single(Api.MembersOf("TSocket"), definition => definition.Name == "enablessl");
        Assert.Equal("boolean", member.Returns);
        Assert.Equal("enables SSL on the connection", member.Description);
        Assert.Equal("string", Assert.Single(Api.MembersOf("TSocket"), definition => definition.Name == "error").Returns);
    }

    [Theory]
    [InlineData("findimg(200).emitter.|", "maxparticles")]
    [InlineData("with (findimg(200)) { with (this.emitter) { | } }", "maxparticles")]
    [InlineData("with (findimg(200).emitter) { this.| }", "addlocalmodifier")]
    [InlineData("temp.e = findimg(200).emitter; temp.e.|", "maxparticles")]
    [InlineData("findimg(200).emitter.dropemitter.|", "maxparticles")]
    [InlineData("findimg(200).emitter.particle.|", "lifetime")]
    [InlineData("findimg(200).emitter.addlocalmodifier(\"once\", 0, 0, \"x\", \"replace\", 1, 1).|", "addmod")]
    [InlineData("temp.m = findimg(200).emitter.addglobalmodifier(\"once\", 0, 0, \"x\", \"replace\", 1, 1); temp.m.|", "addmod")]
    public void A_particle_emitter_and_its_parts_have_their_members(string body, string member) => Assert.Contains(member, Names(body, client: true));

    [Theory]
    [InlineData("requesturl(\"a\").|", "fulldata", true)]
    [InlineData("requesturl(\"a\").|", "fulldata", false)]
    [InlineData("temp.r = requesthttp(\"a\", 80, \"b\"); temp.r.|", "returncode", true)]
    [InlineData("this.req = requesturl(\"a\"); with (this.req) { | }", "returncode", false)]
    [InlineData("gethttprequests()[0].|", "fulldata", true)]
    [InlineData("for (temp.r: gethttprequests()) { temp.r.| }", "fulldata", false)]
    [InlineData("requestsql(\"a\", true).|", "rows", false)]
    [InlineData("temp.r = requestsql2(\"d\", \"a\", true); temp.r.|", "lastinsertid", false)]
    [InlineData("temp.r = requestcurl(\"a\"); temp.r.|", "postdata", false)]
    [InlineData("temp.r = new TCURLRequest(\"a\"); temp.r.|", "sendrequest", false)]
    public void A_web_or_SQL_request_has_its_members(string body, string member, bool client) => Assert.Contains(member, Names(body, client));

    [Theory]
    [InlineData("temp.p = new TDrawingPanel(\"P\"); temp.p.|", "drawline", true)]
    [InlineData("temp.p = new TDrawingPanel(\"P\"); temp.p.|", "setsize", false)]
    [InlineData("temp.p = new TDrawingPanel(\"P\"); temp.p.profile.|", "fontColor", true)]
    [InlineData("temp.t = new GuiTilesCtrl(\"T\"); temp.t.loadtilemap(\"a\", \"b\").|", "findimagemap", true)]
    [InlineData("temp.t = new GuiTilesCtrl(\"T\"); temp.t.tilemap.|", "findimagemap", true)]
    [InlineData("level.tilemap.findimagemap(\"a\").|", "imagename", true)]
    [InlineData("level.tilemap.findanimation(\"a\").|", "animationtime", true)]
    [InlineData("level.tilemap.layers[0].|", "sortmode", true)]
    [InlineData("level.tilelayers[0].|", "updateboard", true)]
    public void A_drawing_panel_and_a_tile_map_have_their_members(string body, string member, bool client) => Assert.Contains(member, Names(body, client));

    [Fact]
    public void A_drawing_panel_has_the_functions_of_its_side_only()
    {
        Assert.DoesNotContain("drawline", Names("temp.p = new TDrawingPanel(\"P\"); temp.p.|"));
        Assert.DoesNotContain("setsize", Names("temp.p = new TDrawingPanel(\"P\"); temp.p.|", client: true));
    }

    [Theory]
    [InlineData("player.|", "swimming")]
    [InlineData("player.|", "account")]
    [InlineData("player.|", "bodyimg")]
    [InlineData("player.|", "layer")]
    [InlineData("with (player) { this.| }", "swimming")]
    [InlineData("temp.p = player; temp.p.|", "swimming")]
    [InlineData("findplayer(\"a\").|", "account")]
    [InlineData("players[0].|", "account")]
    [InlineData("for (temp.p: players) { temp.p.| }", "isignored")]
    [InlineData("player.level.|", "putexplosion")]
    [InlineData("level.|", "putexplosion")]
    [InlineData("findlevel(\"a\").|", "tiletype")]
    [InlineData("level.links[0].|", "destlevel")]
    [InlineData("level.signs[0].|", "text")]
    [InlineData("level.projectiles[0].fromplayer.|", "account")]
    [InlineData("level.horses[0].|", "bushes")]
    [InlineData("npcs[0].|", "peltwithbush")]
    [InlineData("findnpcbyid(1).timer|", "timereverywhere")]
    [InlineData("level.findareanpcs(1, 2, 3, 4)[0].|", "peltwithbush")]
    [InlineData("player.weapon.|", "isweapon")]
    [InlineData("player.weapons[0].|", "isweapon")]
    [InlineData("weapons[0].|", "isweapon")]
    [InlineData("findweapon(\"a\").|", "isweapon")]
    public void The_objects_of_the_client_have_the_members_of_the_client(string body, string member) => Assert.Contains(member, Names(body, client: true));

    [Theory]
    [InlineData("findplayer(\"a\").|", "swimming")] // only the player of this client has it
    [InlineData("players[0].|", "swimming")]
    [InlineData("player.|", "addweapon")] // a function of the server
    [InlineData("level.|", "putnpc2")]
    [InlineData("level.tilemap.loadtilemap(\"a\", \"b\").|", "findimagemap")] // of a map it returns nothing
    public void The_client_is_not_offered_what_it_does_not_have(string body, string member) => Assert.DoesNotContain(member, Names(body, client: true));

    [Theory]
    [InlineData("player.|", "swimming")]
    [InlineData("level.|", "hitcompu")]
    public void The_server_is_not_offered_what_only_the_client_has(string body, string member) => Assert.DoesNotContain(member, Names(body));

    [Fact]
    public void The_hover_of_a_client_member_names_its_class()
    {
        const string text = Client + "function onCreated() { player.swimming = true; }";
        var context = new IntelligenceContext(ScriptModel.Build(text), Api, NoClassSource.Instance, NoGameNames.Instance);
        HoverContent? hover = ScriptIntelligence.Hover(context, text.IndexOf("swimming", StringComparison.Ordinal) + 2);
        Assert.NotNull(hover);
        Assert.Contains(hover.Blocks, block => block.Text.Contains("TPlayer", StringComparison.Ordinal));
    }
}
