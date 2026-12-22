using System.Diagnostics;
using System.Text;
using RemoteControl.Scripting.Semantics;

namespace RemoteControl.Scripting.Tests;

public sealed class ScriptModelMembersTests
{
    // The text without its "|" and the offset where the "|" was.
    private static (string Text, int Caret) Caret(string marked)
    {
        int caret = marked.IndexOf('|', StringComparison.Ordinal);
        Assert.True(caret >= 0, "the text has no caret");
        return (marked.Remove(caret, 1), caret);
    }

    private static string[] Names(IEnumerable<MemberInfo> members) => [.. members.Select(m => m.Name)];

    // The member of a scope as seen at the end of the text.
    private static MemberInfo Member(string text, string scope, string name)
    {
        ScriptModel model = ScriptModel.Build(text);
        MemberInfo? member = model.FindMember(scope, name, text.Length);
        Assert.NotNull(member);
        return member;
    }

    [Fact]
    public void Temp_is_per_function()
    {
        (string text, int caret) = Caret("function a(){temp.x=1;} function b(){temp.y=2;|}");

        ScriptModel model = ScriptModel.Build(text);

        Assert.Equal(["y"], Names(model.MembersVisibleAt("temp", caret)));
        Assert.Equal(["x"], Names(model.MembersVisibleAt("temp", text.IndexOf("temp.x", StringComparison.Ordinal))));
        Assert.Null(model.FindMember("temp", "x", caret));
        MemberInfo y = model.FindMember("temp", "y", caret)!;
        Assert.Equal(1, y.FunctionIndex);
        Assert.Equal("temp", y.Scope);
        Assert.Equal(string.Empty, y.OwnerKey);
        Assert.Equal(0, model.FindMember("temp", "x", text.IndexOf("temp.x", StringComparison.Ordinal))!.FunctionIndex);
    }

    [Fact]
    public void Script_level_temp_is_visible_at_script_level()
    {
        (string text, int caret) = Caret("temp.a = 1;\nfunction f() { temp.b = 2; }\ntemp.c = \"s\";\n|");

        ScriptModel model = ScriptModel.Build(text);

        Assert.Equal(["a", "c"], Names(model.MembersVisibleAt("temp", caret)));
        Assert.Equal(-1, model.FindMember("temp", "a", caret)!.FunctionIndex);
        Assert.Equal("string", model.FindMember("temp", "c", caret)!.Type);
        Assert.Equal(["b"], Names(model.MembersVisibleAt("temp", text.IndexOf("temp.b", StringComparison.Ordinal))));
        Assert.Null(model.FindMember("temp", "b", caret));
    }

    [Fact]
    public void This_members_follow_owner_scope()
    {
        string text =
            "this.a = 1;\n" +
            "with (findplayer(\"x\")) { this.b = 2; thiso.c = 3; }\n" +
            "function f() { this.d = 4; new GuiWindowCtrl(\"w\") { this.e = 5; } }\n";

        ScriptModel model = ScriptModel.Build(text);
        int script = text.Length;
        int inWith = text.IndexOf("this.b", StringComparison.Ordinal);
        int inFunction = text.IndexOf("this.d", StringComparison.Ordinal);
        int inGui = text.IndexOf("this.e", StringComparison.Ordinal);
        string withKey = model.ScopeAt(inWith).Key;
        string guiKey = model.ScopeAt(inGui).Key;

        // A function body is not an object of its own: "this" there is the script.
        Assert.Equal(["a", "c", "d"], Names(model.MembersVisibleAt("this", script)));
        Assert.Equal(["a", "c", "d"], Names(model.MembersVisibleAt("this", inFunction)));
        Assert.Equal(["b"], Names(model.MembersVisibleAt("this", inWith)));
        Assert.Equal(["e"], Names(model.MembersVisibleAt("this", inGui)));

        // "thiso" is always the script, and the script's "this".
        Assert.Equal(["a", "c", "d"], Names(model.MembersVisibleAt("thiso", inWith)));
        Assert.Equal(["a", "c", "d"], Names(model.MembersVisibleAt("thiso", inGui)));
        Assert.NotNull(model.FindMember("thiso", "a", inWith));
        Assert.NotNull(model.FindMember("this", "c", script));
        Assert.Null(model.FindMember("this", "a", inWith));
        Assert.Null(model.FindMember("thiso", "b", inWith));
        Assert.Null(model.FindMember("this", "b", script));

        Assert.Equal(withKey, model.FindMember("this", "b", inWith)!.OwnerKey);
        Assert.StartsWith("with:", withKey, StringComparison.Ordinal);
        Assert.Equal(guiKey, model.FindMember("this", "e", inGui)!.OwnerKey);
        Assert.StartsWith("gui:", guiKey, StringComparison.Ordinal);
        Assert.Equal("script", model.FindMember("this", "a", script)!.OwnerKey);
        Assert.Equal("script", model.FindMember("thiso", "c", script)!.OwnerKey);
        Assert.Equal(-1, model.FindMember("this", "d", script)!.FunctionIndex);
    }

    [Fact]
    public void Other_scopes_are_shared_by_the_whole_side()
    {
        string text = "function a() { player.x = 1; clientr.y = 2; }\nfunction b() { serveroptions.z = \"s\"; level.w = 3; }\n";

        ScriptModel model = ScriptModel.Build(text);

        Assert.Equal(["x"], Names(model.MembersVisibleAt("player", text.Length)));
        Assert.Equal(["x"], Names(model.MembersVisibleAt("PLAYER", text.IndexOf("serveroptions", StringComparison.Ordinal))));
        Assert.Equal(["y"], Names(model.MembersVisibleAt("clientr", 0)));
        Assert.Equal(["z"], Names(model.MembersVisibleAt("serveroptions", 0)));
        Assert.Equal(["w"], Names(model.MembersVisibleAt("level", 0)));
        Assert.Empty(model.MembersVisibleAt("server", 0));
        Assert.Empty(model.MembersVisibleAt("notascope", 0));
        Assert.Equal(-1, model.FindMember("player", "x", 0)!.FunctionIndex);
    }

    [Theory]
    [InlineData("temp.v = \"text\";", "string", "")]
    [InlineData("temp.v = 'text';", "string", "")]
    [InlineData("temp.v = 12.5;", "number", "")]
    [InlineData("temp.v = 0x1F;", "number", "")]
    [InlineData("temp.v = true;", "bool", "")]
    [InlineData("temp.v = false;", "bool", "")]
    [InlineData("temp.v = null;", "nil", "")]
    [InlineData("temp.v = nil;", "nil", "")]
    [InlineData("temp.v = {1, 2};", "array", "")]
    [InlineData("temp.v = [1, 2];", "array", "")]
    [InlineData("temp.v = new GuiWindowCtrl(\"w\");", "GuiWindowCtrl", "")]
    [InlineData("temp.v = new TStaticVar();", "TStaticVar", "")]
    [InlineData("temp.v = findplayer(\"a\");", "player", "")]
    [InlineData("temp.v = findplayer2(\"a\");", "player", "")]
    [InlineData("temp.v = findplayerbyid(3);", "player", "")]
    [InlineData("temp.v = findplayerbycommunityname(\"c\");", "player", "")]
    // A list of players, not a player; and a name that only starts like a finder is not one.
    [InlineData("temp.v = findplayersbyguild(\"g\", \"\");", "player[]", "")]
    [InlineData("temp.v = findplayerfoo(\"a\");", "", "")]
    [InlineData("temp.v = findnpcfoo(\"a\");", "", "")]
    [InlineData("temp.v = findnpc(\"n\");", "npc", "n")]
    [InlineData("temp.v = findnpcbyname(\"n\");", "npc", "n")]
    [InlineData("temp.v = findnpcbyid(5);", "npc", "")]
    [InlineData("temp.v = FindNpc(\"N\");", "npc", "N")]
    [InlineData("temp.v = findweapon(\"-Sys/Main\");", "weapon", "-Sys/Main")]
    [InlineData("temp.v = findlevel(\"start.nw\");", "level", "start.nw")]
    [InlineData("temp.v = findnpc(\"a\" @ temp.b);", "npc", "")]
    [InlineData("temp.other = findlevel(\"l\"); temp.v = temp.other;", "level", "l")]
    [InlineData("this.other = 1; temp.v = this.other;", "number", "")]
    [InlineData("temp.v = 1; temp.v = \"s\";", "string", "")]
    [InlineData("temp.v = \"s\"; temp.v = 1;", "number", "")]
    [InlineData("temp.v = 1; temp.v = somecall();", "", "")]
    [InlineData("temp.v = findnpc(\"n\"); temp.v = somecall();", "", "")]
    [InlineData("temp.v = somecall(); temp.v = findnpc(\"n\");", "npc", "n")]
    [InlineData("temp.v = somecall();", "", "")]
    [InlineData("temp.v = 1 + 2;", "number", "")]
    [InlineData("temp.v := 1;", "number", "")]
    [InlineData("temp.v == 1;", "", "")]
    [InlineData("temp.v += 1;", "", "")]
    [InlineData("temp.v.w = 1;", "", "")]
    [InlineData("temp.v[0] = 1;", "", "")]
    [InlineData("temp.v = findplayer;", "", "")]
    public void Types_are_inferred(string statement, string type, string typeArgument)
    {
        MemberInfo member = Member(statement, "temp", "v");

        Assert.Equal(type, member.Type);
        Assert.Equal(typeArgument, member.TypeArgument);
    }

    [Fact]
    public void The_last_assignment_wins_even_when_it_cannot_be_typed()
    {
        string text = "function f(x) { temp.pl = findplayer(x); temp.pl = temp.pl.account; temp.s = \"a\"; temp.s = temp.s @ \"b\"; }";

        ScriptModel model = ScriptModel.Build(text);
        int inside = text.IndexOf("temp.s", StringComparison.Ordinal);

        MemberInfo pl = model.FindMember("temp", "pl", inside)!;
        Assert.Equal(string.Empty, pl.Type);
        Assert.Equal(string.Empty, pl.TypeArgument);
        Assert.Empty(pl.Values);

        // "temp.s @ ..." starts with a copy of temp.s: the first token decides, so it stays a string, values and all.
        Assert.Equal("string", model.FindMember("temp", "s", inside)!.Type);
    }

    [Fact]
    public void An_unknown_assignment_clears_values()
    {
        string text = "temp.k = {\"a\", \"b\"}; temp.k = getlist(); this.(\"p\" @ temp.k) = 1;";

        ScriptModel model = ScriptModel.Build(text);

        MemberInfo k = model.FindMember("temp", "k", text.Length)!;
        Assert.Equal(string.Empty, k.Type);
        Assert.Empty(k.Values);
        Assert.Empty(model.MembersVisibleAt("this", text.Length));
    }

    [Fact]
    public void Calls_on_scope_words_are_not_members()
    {
        string text =
            "this.join(\"c\"); player.say(\"x\"); this.destroy(); player.setlevel2(\"a\", 1, 2); this.trigger(\"e\");\n" +
            "this.(\"dyn\")(); temp.f = 1; temp.f(); function g() { this.myFunction(); }\n";

        ScriptModel model = ScriptModel.Build(text);

        Assert.Empty(model.MembersVisibleAt("this", text.Length));
        Assert.Empty(model.MembersVisibleAt("player", text.Length));
        Assert.Equal(["f"], Names(model.Members));
        Assert.Equal("number", model.FindMember("temp", "f", text.Length)!.Type);
    }

    [Fact]
    public void A_parameter_gets_its_type_from_the_call_sites()
    {
        (string text, int caret) = Caret(
            "function f(a, b, c) { temp.v = b; temp.w = a;| }\n" +
            "function g() { f(1, \"x\"); f(\"y\", findplayer(\"p\"), new GuiButtonCtrl(\"q\")); temp.n = F(2); }\n");

        ScriptModel model = ScriptModel.Build(text);

        // The first call that shows a type wins.
        Assert.Equal("number", model.TypeOfParameter("a", caret));
        Assert.Equal("string", model.TypeOfParameter("B", caret));
        Assert.Equal("GuiButtonCtrl", model.TypeOfParameter("c", caret));
        Assert.Equal(string.Empty, model.TypeOfParameter("z", caret));
        Assert.Equal(string.Empty, model.TypeOfParameter("a", text.Length));
        Assert.Equal(string.Empty, model.TypeOfParameter("a", text.IndexOf("f(1", StringComparison.Ordinal)));

        // A parameter name on the right-hand side has the type of the parameter.
        Assert.Equal("string", model.FindMember("temp", "v", caret)!.Type);
        Assert.Equal("number", model.FindMember("temp", "w", caret)!.Type);
    }

    [Fact]
    public void A_parameter_types_the_member_that_holds_it()
    {
        (string text, int caret) = Caret("function show(p) { temp.pl = p; temp.pl.|; }\nfunction onCreated() { show(findplayer(\"a\")); }");

        ScriptModel model = ScriptModel.Build(text);

        Assert.Equal("player", model.TypeOfParameter("p", caret));
        Assert.Equal("player", model.FindMember("temp", "pl", caret)!.Type);
    }

    [Fact]
    public void Member_copy_copies_type()
    {
        string text =
            "temp.a = findnpc(\"n\");\n" +
            "temp.b = temp.a;\n" +
            "this.c = temp.B;\n" +
            "temp.s = \"v\";\n" +
            "temp.t = temp.s;\n" +
            "temp.list = {\"x\", \"y\"};\n" +
            "client.copy = temp.list;\n";

        ScriptModel model = ScriptModel.Build(text);

        MemberInfo b = model.FindMember("temp", "b", text.Length)!;
        Assert.Equal("npc", b.Type);
        Assert.Equal("n", b.TypeArgument);
        Assert.Equal("npc", model.FindMember("this", "c", text.Length)!.Type);
        MemberInfo t = model.FindMember("temp", "t", text.Length)!;
        Assert.Equal("string", t.Type);
        Assert.Equal(["v"], t.Values);
        MemberInfo copy = model.FindMember("client", "copy", text.Length)!;
        Assert.Equal("array", copy.Type);
        Assert.Equal(["x", "y"], copy.Values);
    }

    [Fact]
    public void Literal_values_are_kept_with_limits()
    {
        var many = new StringBuilder("temp.many = {");
        for (int i = 0; i < 200; i++)
        {
            many.Append('"').Append("v").Append(i).Append("\", ");
        }

        many.Append("};\n");
        string text = many +
            "temp.long = \"" + new string('x', 513) + "\";\n" +
            "temp.edge = \"" + new string('y', 512) + "\";\n" +
            "temp.escaped = \"a\\\"b\\\\c\\nd\";\n" +
            "temp.mixed = {\"a\", 1, {\"nested\"}, \"a\", foo, \"b\"};\n";

        ScriptModel model = ScriptModel.Build(text);

        IReadOnlyList<string> values = model.FindMember("temp", "many", text.Length)!.Values;
        Assert.Equal(128, values.Count);
        Assert.Equal("v0", values[0]);
        Assert.Equal("v127", values[127]);
        Assert.Empty(model.FindMember("temp", "long", text.Length)!.Values);
        Assert.Equal("string", model.FindMember("temp", "long", text.Length)!.Type);
        Assert.Equal([new string('y', 512)], model.FindMember("temp", "edge", text.Length)!.Values);
        Assert.Equal(["a\"b\\c\nd"], model.FindMember("temp", "escaped", text.Length)!.Values);
        Assert.Equal(["a", "b"], model.FindMember("temp", "mixed", text.Length)!.Values);
    }

    [Fact]
    public void Dynamic_names_with_concatenation()
    {
        string text =
            "temp.(\"a\" @ \"b\") = 1;\n" +
            "temp.k = {\"x\", \"y\"};\n" +
            "this.(\"p_\" @ temp.k) = \"s\";\n" +
            "temp.(\"c\" SPC \"d\") = 2;\n" +
            "temp.(unknown @ \"e\") = 3;\n" +
            "temp.(\"f\" @ temp.missing) = 4;\n" +
            "temp.(\"g\" @ 1) = 5;\n" +
            "temp.(\"h\");\n" +
            "temp.(\"stat\") = 6; temp.stat = 7;\n";

        ScriptModel model = ScriptModel.Build(text);
        int end = text.Length;

        MemberInfo ab = model.FindMember("temp", "ab", end)!;
        Assert.True(ab.Dynamic);
        Assert.Equal("number", ab.Type);
        Assert.Equal(["p_x", "p_y"], Names(model.MembersVisibleAt("this", end)));
        Assert.All(model.MembersVisibleAt("this", end), m => Assert.True(m.Dynamic));
        Assert.All(model.MembersVisibleAt("this", end), m => Assert.Equal("string", m.Type));
        Assert.NotNull(model.FindMember("temp", "c d", end));
        Assert.NotNull(model.FindMember("temp", "g1", end));
        Assert.NotNull(model.FindMember("temp", "h", end));
        Assert.False(model.FindMember("temp", "k", end)!.Dynamic);

        // Written once by its plain name, a member is no longer only dynamic.
        Assert.False(model.FindMember("temp", "stat", end)!.Dynamic);

        // A part that is neither a literal nor a known member with values makes no name.
        Assert.Equal(
            ["ab", "k", "c d", "missing", "g1", "h", "stat"],
            Names(model.MembersVisibleAt("temp", end)));
    }

    [Fact]
    public void Dynamic_names_are_capped()
    {
        var values = string.Join(", ", Enumerable.Range(0, 100).Select(i => "\"" + i + "\""));
        string text = $"temp.a = {{{values}}};\ntemp.b = {{{values}}};\nthis.(temp.a @ \"_\" @ temp.b) = 1;\n";

        ScriptModel model = ScriptModel.Build(text);

        IReadOnlyList<MemberInfo> members = model.MembersVisibleAt("this", text.Length);
        Assert.Equal(128, members.Count);
        Assert.Equal("0_0", members[0].Name);
        Assert.All(members, m => Assert.True(m.Dynamic));
    }

    [Fact]
    public void Foreach_variable_gets_values()
    {
        string text =
            "temp.list = {\"a\", \"b\"};\n" +
            "for (temp.s : temp.list) { }\n" +
            "foreach (this.t : temp.list) { }\n" +
            "for (temp.u : temp.nothing) { }\n" +
            "for (temp.i = 0; temp.i < 3; temp.i++) { }\n";

        ScriptModel model = ScriptModel.Build(text);

        MemberInfo s = model.FindMember("temp", "s", text.Length)!;
        Assert.Equal("string", s.Type);
        Assert.Equal(["a", "b"], s.Values);
        MemberInfo t = model.FindMember("this", "t", text.Length)!;
        Assert.Equal("string", t.Type);
        Assert.Equal(["a", "b"], t.Values);
        Assert.Equal(string.Empty, model.FindMember("temp", "u", text.Length)!.Type);
        Assert.Equal("number", model.FindMember("temp", "i", text.Length)!.Type);
    }

    [Fact]
    public void Case_insensitive_names()
    {
        string text = "function onCreated() {\n temp.Value = 1;\n temp.value = \"s\";\n temp.Σ = 3;\n temp.ς = 4;\n TEMP.Other = 5;\n}";

        ScriptModel model = ScriptModel.Build(text);
        int inside = text.IndexOf("temp.Σ", StringComparison.Ordinal);

        Assert.Equal(["Value", "Σ", "ς", "Other"], Names(model.MembersVisibleAt("temp", inside)));
        MemberInfo value = model.FindMember("TEMP", "VALUE", inside)!;
        Assert.Equal("Value", value.Name);
        Assert.Equal("string", value.Type);
        Assert.NotNull(model.FindMember("temp", "other", inside));
        Assert.Equal(4, model.Members.Count);
    }

    [Theory]
    [InlineData("temp", true)]
    [InlineData("THIS", true)]
    [InlineData("thiso", true)]
    [InlineData("player", true)]
    [InlineData("client", true)]
    [InlineData("clientr", true)]
    [InlineData("server", true)]
    [InlineData("serverr", true)]
    [InlineData("serveroptions", true)]
    [InlineData("level", true)]
    [InlineData("npc", false)]
    [InlineData("", false)]
    [InlineData("temps", false)]
    public void Variable_scopes(string word, bool expected) => Assert.Equal(expected, ScriptModel.IsVariableScope(word));

    [Fact]
    public void A_scope_word_after_a_dot_is_not_a_scope()
    {
        string text = "temp.a.temp.b = 1; obj.this.c = 2;";

        ScriptModel model = ScriptModel.Build(text);

        Assert.Equal(["a"], Names(model.MembersVisibleAt("temp", text.Length)));
        Assert.Empty(model.MembersVisibleAt("this", text.Length));
    }

    public static TheoryData<string> UnfinishedInputs() =>
    [
        "",
        "temp.x =",
        "temp.x = ",
        "temp.",
        "temp",
        "temp.(",
        "temp.(\"a\" @",
        "temp.(\"a\" @ ) = 1;",
        "temp.(\"a\") =",
        "temp.() = 1;",
        "this.x = new",
        "this.x = new;",
        "for (temp.s :",
        "for (temp.s : ) {}",
        "foreach (temp.s : temp.list",
        "temp.x = {",
        "temp.x = {\"a\",",
        "temp.x = [}",
        "temp.x = \"abc",
        "temp.x = findnpc(",
        "temp.x = findnpc(\"a",
        "f(",
        "function f(a) { f(",
        "function f(a, b) { temp.x = a; } f(,,,);",
        "function f(a) { temp.x = a; } f(1, 2, 3);",
        "@",
        "temp.x = @",
        "with (temp.x) { this.",
        "new GuiWindowCtrl(\"a\") { this.x = ",
        "}}}) temp.x = 1; ((({",
        "temp.x = \uD800;",
        "temp.(\"\uD83D\") = 1;",
        "//#CLIENTSIDE\ntemp.x = ",
    ];

    [Theory]
    [MemberData(nameof(UnfinishedInputs))]
    public void Unfinished_assignments_do_not_throw(string text)
    {
        ScriptModel model = ScriptModel.Build(text);

        foreach (string scope in new[] { "temp", "this", "thiso", "player", "nothing" })
        {
            for (int offset = -1; offset <= text.Length + 1; offset++)
            {
                IReadOnlyList<MemberInfo> visible = model.MembersVisibleAt(scope, offset);
                Assert.NotNull(visible);
                foreach (MemberInfo member in visible)
                {
                    Assert.Same(member, model.FindMember(scope, member.Name, offset));
                }

                Assert.NotNull(model.TypeOfParameter("a", offset));
                Assert.Null(model.FindMember(scope, "never", offset));
            }
        }
    }

    [Fact]
    public void Unfinished_assignments_still_give_what_is_known()
    {
        Assert.Equal(["abc"], Member("temp.x = \"abc", "temp", "x").Values);
        Assert.Equal("npc", Member("temp.x = findnpc(\"a", "temp", "x").Type);
        Assert.Equal("a", Member("temp.x = findnpc(\"a", "temp", "x").TypeArgument);
        Assert.Equal("array", Member("temp.x = {\"a\",", "temp", "x").Type);
        Assert.Equal(string.Empty, Member("temp.x =", "temp", "x").Type);
        Assert.Equal(string.Empty, Member("this.x = new", "this", "x").Type);
    }

    [Fact]
    public void Side_split()
    {
        string text = "this.a = 1;\nfunction f() { temp.s = 1; player.p = 1; }\n//#CLIENTSIDE\nthis.a = \"s\";\nfunction g() { temp.c = 1; player.q = 1; }\n";

        ScriptModel model = ScriptModel.Build(text);
        int server = text.IndexOf("temp.s", StringComparison.Ordinal);
        int client = text.IndexOf("temp.c", StringComparison.Ordinal);

        Assert.Equal(ScriptSide.Server, model.FindMember("temp", "s", server)!.Side);
        Assert.Equal(ScriptSide.Client, model.FindMember("temp", "c", client)!.Side);
        Assert.Equal(["p"], Names(model.MembersVisibleAt("player", server)));
        Assert.Equal(["q"], Names(model.MembersVisibleAt("player", client)));
        Assert.Equal(ScriptSide.Client, model.FindMember("player", "q", client)!.Side);

        // The same name on both sides is two members, each with its own type.
        Assert.Equal("number", model.FindMember("this", "a", server)!.Type);
        Assert.Equal("string", model.FindMember("this", "a", client)!.Type);
        Assert.Equal(2, model.Members.Count(m => m.Name == "a"));
        Assert.All(model.Members.Where(m => m.Name is "c" or "q" || (m.Name == "a" && m.Type == "string")), m => Assert.Equal(ScriptSide.Client, m.Side));
    }

    [Fact]
    public void Members_are_listed_in_the_order_first_written()
    {
        string text = "temp.b = 1; this.a = 2; temp.B = 3; player.c = 4;";

        ScriptModel model = ScriptModel.Build(text);

        Assert.Equal(["b", "a", "c"], Names(model.Members));
    }

    [Fact]
    public void Large_content_has_no_members()
    {
        var text = new StringBuilder();
        while (text.Length < EditorLimits.LargeContentBytes)
        {
            text.Append("temp.a = 1;\n");
        }

        ScriptModel model = ScriptModel.Build(text.ToString());

        Assert.Empty(model.Members);
        Assert.Empty(model.MembersVisibleAt("temp", 0));
    }

    [Fact]
    public void Large_text_is_not_slow()
    {
        var text = new StringBuilder("this.keys = {\"a\", \"b\", \"c\", \"d\"};\n");
        int index = 0;
        while (text.Length < EditorLimits.LargeContentBytes - 400)
        {
            text.Append("function f").Append(index).Append("(p, q) {\n")
                .Append("  temp.x = findplayer(\"p\"); this.(\"k\" @ this.keys @ this.keys) = p;\n")
                .Append("  with (temp.x) { this.y = new GuiWindowCtrl(\"w\"); for (temp.s : this.keys) {} }\n")
                .Append("  f0(1, \"two\"); temp.z = q; player.m").Append(index % 500).Append(" = temp.z;\n}\n");
            index++;
        }

        string script = text.ToString();
        Assert.False(EditorLimits.IsLargeContent(script));

        // This guards against a quadratic or worse blow-up on a text just under the large-content limit, not against a
        // slow machine: building the model takes about 0.3 s on a developer machine, a blow-up takes minutes. The bound is
        // 10 s because a shared CI runner under load was seen taking 2 s, and the warm-up keeps the one-time JIT cost
        // of the first build out of the measurement.
        ScriptModel.Build("function warm() { temp.x = 1; }");
        var watch = Stopwatch.StartNew();
        ScriptModel model = ScriptModel.Build(script);
        watch.Stop();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"took {watch.Elapsed}");
        Assert.Equal("number", model.TypeOfParameter("p", script.IndexOf("temp.x", StringComparison.Ordinal)));
        Assert.Equal(500, model.MembersVisibleAt("player", 0).Count);
        Assert.Equal(16, model.MembersVisibleAt("this", script.Length).Count(m => m.Dynamic));
    }

    public static TheoryData<string> HostileTexts()
    {
        var values = "{" + string.Join(", ", Enumerable.Range(0, 128).Select(i => "\"" + new string('v', 200) + i + "\"")) + "}";
        var combinations = new StringBuilder("this.l = " + values + ";\n");
        while (combinations.Length < EditorLimits.LargeContentBytes - 200)
        {
            combinations.Append("this.(this.l @ this.l @ this.l @ this.l) = this.l;\n");
        }

        var nested = new StringBuilder();
        for (int i = 0; i < 10_000; i++)
        {
            nested.Append("with (a) { ");
        }

        nested.Append(new string('}', 10_000));
        while (nested.Length < EditorLimits.LargeContentBytes - 200)
        {
            nested.Append("this.a = this.b; temp.c = 1;\n");
        }

        var unclosed = new StringBuilder();
        while (unclosed.Length < EditorLimits.LargeContentBytes - 200)
        {
            unclosed.Append("temp.x = {f((findnpc(\"");
        }

        return [combinations.ToString(), nested.ToString(), unclosed.ToString()];
    }

    [Theory]
    [MemberData(nameof(HostileTexts))]
    public void Hostile_texts_are_bounded(string text)
    {
        // A bound against runaway work (these texts are built to make unbounded code run for minutes or forever), kept
        // at 10 s so that a slow, busy CI runner does not fail it; the warm-up keeps the first build's JIT cost out.
        ScriptModel.Build("function warm() { temp.x = 1; }");
        var watch = Stopwatch.StartNew();
        ScriptModel model = ScriptModel.Build(text);
        watch.Stop();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"took {watch.Elapsed}");
        Assert.True(model.Members.Count <= 65_536);
        Assert.All(model.Members, m => Assert.True(m.Values.Count <= 128 && m.Values.All(v => v.Length <= 512)));
    }

    [Fact]
    public void Cancellation_stops_the_build()
    {
        using var source = new CancellationTokenSource();
        source.Cancel();

        Assert.Throws<OperationCanceledException>(() => ScriptModel.Build("temp.a = 1;", source.Token));
    }
}
