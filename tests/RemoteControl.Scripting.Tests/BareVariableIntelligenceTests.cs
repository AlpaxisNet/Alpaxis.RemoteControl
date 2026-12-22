using RemoteControl.Scripting.Intelligence;
using RemoteControl.Scripting.Semantics;

namespace RemoteControl.Scripting.Tests;

/// <summary>Variables written without a scope (<c>for (pl: players)</c>): what the editor offers after them.</summary>
public sealed class BareVariableIntelligenceTests
{
    private const string Client = "//#CLIENTSIDE\n";

    private static string[] Names(string body, bool client = false, bool whole = false)
    {
        string text = (client ? Client : string.Empty) + (whole ? body : "function onCreated() { " + body + " }");
        int caret = text.IndexOf('|', StringComparison.Ordinal);
        var context = new IntelligenceContext(
            ScriptModel.Build(text.Remove(caret, 1)), ApiDefinitionSet.Create([]), NoClassSource.Instance, NoGameNames.Instance);
        return ScriptIntelligence.Complete(context, caret, CompletionTrigger.UserRequested)?.Items.Select(item => item.InsertText).ToArray() ?? [];
    }

    [Theory]
    [InlineData("for (pl: players) { pl.| }", "account")]
    [InlineData("for (pl : allplayers) { with (pl) { this.| } }", "account")]
    [InlineData("for (pl: players) { temp.q = pl; temp.q.| }", "account")]
    [InlineData("for (pl: players) { temp.l = pl.level; temp.l.| }", "putnpc2")]
    [InlineData("foreach (n : npcs) { n.| }", "hurtdx")]
    [InlineData("p = findplayer(\"a\"); p.|", "account")]
    [InlineData("P = findplayer(\"a\"); p.|", "account")]
    [InlineData("p = findplayer(\"a\"); q = p; q.|", "account")]
    [InlineData("p = findplayer(\"a\"); p = p.|", "account")]
    [InlineData("list = level.players; list[0].|", "account")]
    [InlineData("list = level.players; for (p: list) { p.| }", "account")]
    [InlineData("p = findplayer(\"a\"); p.level.|", "putnpc2")]
    [InlineData("s = new TSocket(\"S\"); s.|", "bind")]
    [InlineData("r = requesturl(\"a\"); r.|", "fulldata")]
    public void A_variable_without_a_scope_is_what_it_was_given(string body, string member) => Assert.Contains(member, Names(body));

    [Theory]
    [InlineData("for (pl: players) { pl.| }", "isignored")]
    [InlineData("img = findimg(200); img.|", "rotation")]
    [InlineData("with (findimg(200)) { p = findplayer(\"a\"); p.| }", "isignored")]
    [InlineData("d = new TDrawingPanel(\"P\"); d.|", "drawline")]
    public void It_works_on_the_client_too(string body, string member) => Assert.Contains(member, Names(body, client: true));

    [Theory]
    [InlineData("temp.p = findplayer(\"a\"); p.|")] // the name is looked for in temp, then in the script's object
    [InlineData("this.p = findplayer(\"a\"); p.|")]
    [InlineData("temp.p = 1; p = findplayer(\"a\"); temp.p.|")]
    public void The_name_alone_reaches_the_variables_of_temp_and_this(string body) => Assert.Contains("account", Names(body));

    [Fact]
    public void One_given_in_another_function_is_known() =>
        Assert.Contains("account", Names("function onCreated() { p = findplayer(\"a\"); } function onTimeout() { p.| }", whole: true));

    [Fact]
    public void The_same_name_in_another_function_may_be_something_else()
    {
        const string first = "function onCreated() { for (p: players) { p.| } } function onTimeout() { for (p: npcs) { p.x = 1; } }";
        const string second = "function onCreated() { for (p: players) { p.x = 1; } } function onTimeout() { for (p: npcs) { p.| } }";
        Assert.Contains("account", Names(first, whole: true));
        Assert.DoesNotContain("hurtdx", Names(first, whole: true));
        Assert.Contains("hurtdx", Names(second, whole: true));
    }

    [Theory]
    [InlineData("unknown.|")]
    [InlineData("b = findplayer(\"a\") == player; b.|")]
    [InlineData("temp.b = findplayer(\"a\") == player; temp.b.|")]
    [InlineData("p = findplayer(\"a\"); q = p == 1; q.|")]
    [InlineData("p = findplayer(\"a\"); p = somecall(); p.|")]
    public void One_that_is_not_known_gets_no_members_of_a_player(string body) => Assert.DoesNotContain("account", Names(body));

    [Fact]
    public void A_parameter_hides_a_variable_of_the_same_name() =>
        Assert.DoesNotContain("account", Names("function onCreated() { p = findplayer(\"a\"); } function show(p) { p.| }", whole: true));

    [Fact]
    public void The_two_sides_do_not_share_them() =>
        Assert.DoesNotContain("account", Names("function onCreated() { p = findplayer(\"a\"); }\n" + Client + "function onCreated() { p.| }", whole: true));

    [Fact]
    public void A_property_of_a_control_is_no_variable() =>
        Assert.DoesNotContain("account", Names("new GuiTextCtrl(\"T\") { p = findplayer(\"a\"); } p.|"));

    [Fact]
    public void They_are_not_listed_among_the_members_of_a_scope()
    {
        ScriptModel model = ScriptModel.Build("function onCreated() { p = findplayer(\"a\"); temp.x = 1; }");
        Assert.Equal(["x"], model.Members.Select(member => member.Name));
    }
}
