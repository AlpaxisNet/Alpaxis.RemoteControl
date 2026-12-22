using System.Text;
using RemoteControl.Scripting.Intelligence;
using RemoteControl.Scripting.Semantics;
using RemoteControl.Scripting.Server;

namespace RemoteControl.Scripting.Tests;

public sealed class ReceiverResolverTests
{
    // A source that knows every name but can read none of them, as for an account without rights.
    private sealed class LockedSource : IClassSource
    {
        public int Asked { get; private set; }

        public bool IsListLoaded => true;

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public ClassLookup FindClass(string name)
        {
            Asked++;
            return new ClassLookup(ClassState.Unreadable, name, null);
        }

        public ClassLookup FindWeapon(string name) => FindClass(name);

        public ClassLookup FindNpc(string name) => FindClass(name);
    }

    // A source that throws on every call.
    private sealed class ThrowingSource : IClassSource
    {
        public bool IsListLoaded => throw new InvalidOperationException("broken");

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public ClassLookup FindClass(string name) => throw new InvalidOperationException("broken");

        public ClassLookup FindWeapon(string name) => throw new InvalidOperationException("broken");

        public ClassLookup FindNpc(string name) => throw new InvalidOperationException("broken");
    }

    private static IntelligenceContext Context(string text, IClassSource? classes = null, ApiDefinitionSet? api = null) =>
        new(ScriptModel.Build(text), api ?? ApiDefinitionSet.BuiltInOnly, classes ?? NoClassSource.Instance, NoGameNames.Instance);

    // The text has a "|" right after the "." (or "::") whose receiver is asked.
    private static Receiver? At(string textWithCaret, IClassSource? classes = null, ApiDefinitionSet? api = null)
    {
        int caret = textWithCaret.IndexOf('|', StringComparison.Ordinal);
        Assert.True(caret > 0, "the text needs a caret marker after the dot");
        string text = textWithCaret.Remove(caret, 1);
        return ReceiverResolver.Resolve(Context(text, classes, api), caret - 1);
    }

    private static Receiver Known(string textWithCaret, IClassSource? classes = null, ApiDefinitionSet? api = null)
    {
        Receiver? receiver = At(textWithCaret, classes, api);
        Assert.NotNull(receiver);
        return receiver;
    }

    [Fact]
    public void The_object_of_an_imported_constructor_is_of_the_imported_class()
    {
        const string imports = "import class_gsorm.orm;\nimport class_gsorm.entity;\n";
        foreach (string text in new[]
        {
            imports + "function onCreated() { this.ORM = new ORM(\"players\"); this.ORM.| }",
            imports + "function onCreated() { this.ORM = new orm(\"players\"); }\nfunction later() { this.ORM.| }",
            imports + "function onCreated() { temp.o = new ORM(\"x\"); temp.o.| }",
            imports + "function onCreated() { new ORM(\"x\").| }",
        })
        {
            Receiver receiver = Known(text);
            Assert.Equal(ReceiverKind.Class, receiver.Kind);
            Assert.Equal("class_gsorm.orm", receiver.Name);
        }

        Assert.Equal("class_gsorm.entity", Known(imports + "function onCreated() { temp.e = new Entity(\"t\"); temp.e.| }").Name);

        // Without the import the name is only the name written (as before), and the class source is never asked here.
        Receiver plain = Known("function onCreated() { temp.o = new ORM(\"x\"); temp.o.| }");
        Assert.Equal(ReceiverKind.Class, plain.Kind);
        Assert.Equal("ORM", plain.Name);

        // A Gui control stays a Gui control.
        Assert.Equal(ReceiverKind.Gui, Known("//#CLIENTSIDE\nfunction onCreated() { temp.w = new GuiWindowCtrl(\"w\"); temp.w.| }").Kind);
    }

    [Fact]
    public void Player_scope_resolves_to_player()
    {
        Receiver player = Known("function onCreated() { player.| }");
        Assert.Equal(ReceiverKind.Player, player.Kind);
        Assert.Equal("TServerPlayer", player.TypeName);
        Assert.Equal("player", player.Scope);

        Receiver upper = Known("PLAYER.|");
        Assert.Equal(ReceiverKind.Player, upper.Kind);

        Receiver level = Known("level.|");
        Assert.Equal(ReceiverKind.Level, level.Kind);
        Assert.Equal("TServerLevel", level.TypeName);

        foreach (string scope in new[] { "server", "serverr", "serveroptions", "SERVERR" })
        {
            Receiver server = Known(scope + ".|");
            Assert.Equal(ReceiverKind.Server, server.Kind);
            Assert.Equal(scope.ToLowerInvariant(), server.Scope);
        }

        foreach (string scope in new[] { "temp", "client", "clientr" })
        {
            Receiver variables = Known(scope + ".|");
            Assert.Equal(ReceiverKind.None, variables.Kind);
            Assert.Equal(scope, variables.Scope);
        }
    }

    [Fact]
    public void This_at_script_level_is_the_script_with_its_joins()
    {
        Receiver here = Known("join(\"Base\");\nimport Lib;\nfunction f() { join(\"Base\"); this.| }");
        Assert.Equal(ReceiverKind.This, here.Kind);
        Assert.Equal("this", here.Scope);
        Assert.Equal(["Base"], here.JoinedClasses);

        Receiver own = Known("join(\"A\");\nnew GuiWindowCtrl(\"w\") { join(\"B\"); thiso.| }");
        Assert.Equal(ReceiverKind.This, own.Kind);
        Assert.Equal("thiso", own.Scope);
        Assert.Equal(["A"], own.JoinedClasses);
    }

    [Fact]
    public void This_in_gui_block_is_the_gui_type()
    {
        Receiver gui = Known("//#CLIENTSIDE\nfunction onCreated() {\n  new GuiWindowCtrl(\"Main\") {\n    this.|\n  }\n}");
        Assert.Equal(ReceiverKind.Gui, gui.Kind);
        Assert.Equal("GuiWindowCtrl", gui.TypeName);
        Assert.Equal("this", gui.Scope);

        Receiver profile = Known("new GuiControlProfile(\"P\") { this.| }");
        Assert.Equal(ReceiverKind.GuiProfile, profile.Kind);

        Receiver ofControl = Known("new GuiTextCtrl(\"t\") { this.profile.| }");
        Assert.Equal(ReceiverKind.GuiProfile, ofControl.Kind);
        Assert.Equal("GuiControlProfile", ofControl.TypeName);

        Receiver joined = Known("new GuiButtonCtrl(\"b\") { join(\"Skin\"); this.| }");
        Assert.Equal(ReceiverKind.Joined, joined.Kind);
        Assert.Equal("GuiButtonCtrl", joined.TypeName);
        Assert.Equal(["Skin"], joined.JoinedClasses);
    }

    [Fact]
    public void With_expression_resolves()
    {
        Receiver player = Known("function f() { with (findplayer(\"Bob\")) { this.| } }");
        Assert.Equal(ReceiverKind.Player, player.Kind);
        Assert.Equal("Bob", player.Name);

        Receiver npc = Known("function f() { temp.n = findnpc(\"Shop\"); with (temp.n) { this.| } }");
        Assert.Equal(ReceiverKind.Npc, npc.Kind);
        Assert.Equal("Shop", npc.Name);

        Receiver nested = Known("with (findlevel(\"a.nw\")) { with (findweapon(\"Bow\")) { this.| } }");
        Assert.Equal(ReceiverKind.Weapon, nested.Kind);
        Assert.Equal("Bow", nested.Name);

        Receiver outer = Known("with (findlevel(\"a.nw\")) { with (findweapon(\"Bow\")) { } this.| }");
        Assert.Equal(ReceiverKind.Level, outer.Kind);

        Receiver ofThis = Known("new GuiTextCtrl(\"t\") { with (this) { this.| } }");
        Assert.Equal(ReceiverKind.Gui, ofThis.Kind);

        Receiver joined = Known("function f() { temp.o = new TStaticVar(); temp.o.join(\"Y\"); with (temp.o) { this.| } }");
        Assert.Equal(ReceiverKind.Joined, joined.Kind);
        Assert.Equal(["Y"], joined.JoinedClasses);

        Receiver unknown = Known("with (somecall()) { this.| }");
        Assert.Equal(ReceiverKind.None, unknown.Kind);
        Assert.Equal("this", unknown.Scope);
    }

    [Fact]
    public void Variable_with_new_gui_resolves_to_gui()
    {
        Receiver gui = Known("//#CLIENTSIDE\nfunction f() { temp.w = new GuiWindowCtrl(\"a\"); temp.w.| }");
        Assert.Equal(ReceiverKind.Gui, gui.Kind);
        Assert.Equal("GuiWindowCtrl", gui.TypeName);
        Assert.Equal(string.Empty, gui.Scope);

        Receiver profile = Known("function f() { temp.w = new GuiTextCtrl(\"a\"); temp.w.profile.| }");
        Assert.Equal(ReceiverKind.GuiProfile, profile.Kind);

        Receiver profileObject = Known("this.p = new GuiControlProfile(\"P\"); this.p.|");
        Assert.Equal(ReceiverKind.GuiProfile, profileObject.Kind);

        var api = ApiDefinitionSet.Create([new ApiDefinition("GuiFancyCtrl.glow", "property")]);
        Receiver fromApi = Known("temp.w = new GuiFancyCtrl(\"a\"); temp.w.|", api: api);
        Assert.Equal(ReceiverKind.Gui, fromApi.Kind);
        Assert.Equal("GuiFancyCtrl", fromApi.TypeName);

        Receiver classObject = Known("temp.o = new MyClass(); temp.o.|");
        Assert.Equal(ReceiverKind.Class, classObject.Kind);
        Assert.Equal("MyClass", classObject.TypeName);
        Assert.Equal("MyClass", classObject.Name);

        Receiver direct = Known("temp.x = new GuiWindowCtrl(\"a\").|");
        Assert.Equal(ReceiverKind.Gui, direct.Kind);
    }

    [Fact]
    public void Finder_call_resolves()
    {
        Receiver player = Known("findplayer(\"Bob\").|");
        Assert.Equal(ReceiverKind.Player, player.Kind);
        Assert.Equal("Bob", player.Name);
        Assert.Equal(ReceiverKind.Player, Known("findPlayerByCommunityName(temp.n).|").Kind);
        Assert.Equal(string.Empty, Known("findplayer2(temp.n).|").Name);

        Receiver npc = Known("findnpc(\"Shop\").|");
        Assert.Equal(ReceiverKind.Npc, npc.Kind);
        Assert.Equal("TServerNPC", npc.TypeName);
        Assert.Equal("Shop", npc.Name);

        Receiver weapon = Known("FINDWEAPON('Bow').|");
        Assert.Equal(ReceiverKind.Weapon, weapon.Kind);
        Assert.Equal("Bow", weapon.Name);

        Receiver level = Known("findlevel(\"a.nw\").|");
        Assert.Equal(ReceiverKind.Level, level.Kind);
        Assert.Equal("a.nw", level.Name);

        Receiver ofVariable = Known("function f() { temp.p = findplayer(\"Bob\"); temp.p.| }");
        Assert.Equal(ReceiverKind.Player, ofVariable.Kind);

        Receiver npcVariable = Known("this.n = findnpc(\"Shop\"); this.n.|");
        Assert.Equal(ReceiverKind.Npc, npcVariable.Kind);
        Assert.Equal("Shop", npcVariable.Name);

        Receiver levelOfPlayer = Known("player.level.|");
        Assert.Equal(ReceiverKind.Level, levelOfPlayer.Kind);

        Assert.Equal(ReceiverKind.String, Known("player.account.|").Kind);
        Assert.Equal(ReceiverKind.None, Known("player.x.|").Kind);
        // A list of the players of a guild: an array, whether the call or a variable that holds it comes before the dot.
        Assert.Equal(ReceiverKind.Array, Known("findplayersbyguild(\"g\", \"\").|").Kind);
        Assert.Equal(ReceiverKind.Array, Known("function f() { temp.g = findplayersbyguild(\"g\", \"\"); temp.g.| }").Kind);
        Assert.Equal(ReceiverKind.None, Known("somecall(\"Bob\").|").Kind);
    }

    [Fact]
    public void Parameter_receiver_resolves_from_the_call_sites()
    {
        Receiver parameter = Known("function f(p) { p.| }\nfunction g() { f(findplayer(\"x\")); }");
        Assert.Equal(ReceiverKind.Player, parameter.Kind);

        Assert.Equal(ReceiverKind.None, Known("function f(p) { p.| }").Kind);
    }

    [Fact]
    public void String_literal_resolves()
    {
        Receiver quoted = Known("(\"Bob\").|");
        Assert.Equal(ReceiverKind.String, quoted.Kind);
        Assert.Equal("string", quoted.TypeName);
        Assert.Equal("Bob", quoted.Name);

        Assert.Equal(ReceiverKind.String, Known("temp.a = \"x\".|").Kind);

        Receiver variable = Known("function f() { temp.s = \"Shop\"; temp.s.| }");
        Assert.Equal(ReceiverKind.String, variable.Kind);
        Assert.Equal("Shop", variable.Name);

        Receiver array = Known("function f() { temp.a = {\"a\", \"b\"}; temp.a.| }");
        Assert.Equal(ReceiverKind.Array, array.Kind);
        Assert.Equal(ReceiverKind.Array, Known("temp.n = {1, 2}.|").Kind);
    }

    [Fact]
    public void Class_static_resolves()
    {
        Receiver statics = Known("temp.a = MyClass::|");
        Assert.Equal(ReceiverKind.ClassStatic, statics.Kind);
        Assert.Equal("MyClass", statics.Name);
        Assert.Equal("MyClass", statics.TypeName);

        // The offset of the second colon works too, and so does a name being typed after it.
        string text = "MyClass::fo";
        Receiver? second = ReceiverResolver.Resolve(Context(text), 8);
        Assert.Equal(ReceiverKind.ClassStatic, second?.Kind);
        Assert.Equal(ReceiverKind.ClassStatic, ReceiverResolver.Resolve(Context(text), 7)?.Kind);

        Assert.Null(At("a :|"));
    }

    [Fact]
    public void Join_on_variable_resolves_to_joined()
    {
        Receiver joined = Known("function f() { temp.o = new TStaticVar(); temp.o.join(\"Y\"); temp.o.join(\"y\"); temp.O.| }");
        Assert.Equal(ReceiverKind.Joined, joined.Kind);
        Assert.Equal("TStaticVar", joined.TypeName);
        Assert.Equal(["Y"], joined.JoinedClasses);

        // A join belongs to the function it was written in.
        Receiver other = Known("function f() { temp.o.join(\"Y\"); }\nfunction g() { temp.o.| }");
        Assert.NotEqual(ReceiverKind.Joined, other.Kind);

        Receiver npc = Known("this.n = findnpc(\"Shop\"); this.n.join(\"Extra\"); this.n.|");
        Assert.Equal(ReceiverKind.Joined, npc.Kind);
        Assert.Equal("TServerNPC", npc.TypeName);
        Assert.Equal("Shop", npc.Name);

        // An import is not a join of the receiver.
        Assert.Empty(Known("import Lib;\nthis.|").JoinedClasses);
    }

    [Fact]
    public void Numbers_resolve_to_none()
    {
        foreach (string text in new[]
        {
            "function f() { temp.n = 3; temp.n.| }",
            "function f() { temp.b = true; temp.b.| }",
            "function f() { temp.b = FALSE; temp.b.| }",
            "function f() { temp.z = null; temp.z.| }",
            "function f() { temp.z = nil; temp.z.| }",
            "true.|",
            "player.x.y.|",
            "temp.unknown.|",
            "somecall().|",
            "temp.a[0].|",
        })
        {
            Receiver receiver = Known(text);
            Assert.Equal(ReceiverKind.None, receiver.Kind);
            Assert.Equal(string.Empty, receiver.Scope);
        }

        // A dot that is part of a number, or is in a comment or a string, has no receiver.
        Assert.Null(ReceiverResolver.Resolve(Context("temp.a = 1.5;"), 10));
        Assert.Null(At("// player.|"));
        Assert.Null(At("/* player.| */"));
        Assert.Null(At("temp.a = \"player.|\";"));
        Assert.Null(At("temp.a = \"player.|"));
        Assert.Null(At("temp.a = .|"));
    }

    [Fact]
    public void Dynamic_receiver_with_one_type_resolves()
    {
        Receiver one = Known("function f() { temp.a = findplayer(\"x\"); temp.(\"a\").| }");
        Assert.Equal(ReceiverKind.Player, one.Kind);

        Receiver both = Known(
            "function f() { temp.w1 = new GuiTextCtrl(\"a\"); temp.w2 = new GuiTextCtrl(\"b\"); temp.k = {\"1\", \"2\"};\n" +
            "for (temp.i : temp.k) {} temp.(\"w\" @ temp.k).| }");
        Assert.Equal(ReceiverKind.Gui, both.Kind);
        Assert.Equal("GuiTextCtrl", both.TypeName);
    }

    [Fact]
    public void Dynamic_receiver_with_different_types_is_none()
    {
        Receiver mixed = Known(
            "function f() { temp.w1 = new GuiTextCtrl(\"a\"); temp.w2 = 5; temp.k = {\"1\", \"2\"}; temp.(\"w\" @ temp.k).| }");
        Assert.Equal(ReceiverKind.None, mixed.Kind);

        Receiver players = Known(
            "function f() { temp.w1 = findplayer(\"a\"); temp.w2 = findnpc(\"b\"); temp.(\"w\" @ \"1\").| temp.(\"w\" @ \"2\"); }");
        Assert.Equal(ReceiverKind.Player, players.Kind);

        Assert.Equal(ReceiverKind.None, Known("function f() { temp.(\"w\" @ somecall()).| }").Kind);
        Assert.Equal(ReceiverKind.None, Known("function f() { temp.(\"w\").| }").Kind);
    }

    [Fact]
    public void An_assignment_being_typed_does_not_clear_the_type_at_the_caret()
    {
        // The second assignment is not finished: its right-hand side is the receiver itself.
        Receiver mid = Known("function f() {\n  temp.v = findplayer(\"x\");\n  temp.v = temp.v.|\n}");
        Assert.Equal(ReceiverKind.Player, mid.Kind);

        Receiver nextLine = Known("function f() {\n  temp.v = new GuiTextCtrl(\"a\");\n  temp.v = \n  temp.v.|\n}");
        Assert.Equal(ReceiverKind.Gui, nextLine.Kind);

        // A finished assignment that cannot be typed still wins.
        Receiver finished = Known("function f() { temp.v = findplayer(\"x\"); temp.v = somecall(); temp.v.| }");
        Assert.Equal(ReceiverKind.None, finished.Kind);

        // Another function's assignment is not this one's.
        Receiver otherFunction = Known("function g() { temp.v = findplayer(\"x\"); }\nfunction f() { temp.v = temp.v.| }");
        Assert.Equal(ReceiverKind.None, otherFunction.Kind);
    }

    [Fact]
    public void An_unfinished_statement_of_its_own_is_not_taken_for_the_one_being_typed()
    {
        // No ";" after "somecall()" yet: it is still the last assignment before the chain, and it cannot be typed.
        Receiver noSemicolon = Known("function f() {\n  temp.v = findplayer(\"x\");\n  temp.v = somecall()\n  temp.v.|\n}");
        Assert.Equal(ReceiverKind.None, noSemicolon.Kind);

        // A "}" ends a statement too.
        Receiver afterBlock = Known("function f() {\n  temp.v = findplayer(\"x\");\n  if (a) { temp.v = getfoo() }\n  temp.v.|\n}");
        Assert.Equal(ReceiverKind.None, afterBlock.Kind);

        // The last assignment wins even when it cannot be typed (the model's own example).
        Receiver account = Known("function f() { temp.pl = findplayer(x); temp.pl = temp.pl.account; temp.pl.| }");
        Assert.Equal(ReceiverKind.None, account.Kind);

        // The chain that continues the right-hand side being typed still keeps the earlier type.
        Assert.Equal(ReceiverKind.Player, Known("function f() { temp.v = findplayer(\"x\"); temp.v = temp.v.| }").Kind);
        Assert.Equal(ReceiverKind.Player, Known("function f() { temp.v = findplayer(\"x\"); temp.v = !temp.v.| }").Kind);
        Assert.Equal(ReceiverKind.Player, Known("function f() { temp.v = findplayer(\"x\"); temp.v = g(1, temp.v.| }").Kind);
        Assert.Equal(ReceiverKind.Player, Known("function f() { temp.v = findplayer(\"x\"); temp.v = g(temp.v.| }").Kind);
        Assert.Equal(ReceiverKind.Player, Known("function f() {\n  temp.v = findplayer(\"x\");\n  temp.v = \n  temp.v.|\n}").Kind);
    }

    [Fact]
    public void Server_members_follow_the_receiver_and_the_side()
    {
        Receiver player = Known("player.|");
        IReadOnlyList<ServerMember> server = ReceiverResolver.ServerMembers(player, ScriptSide.Server);
        Assert.Contains(server, member => member.Name == "account");
        Assert.Contains(server, member => member.Name == "join");
        Assert.DoesNotContain(server, member => member.Receiver.Length == 0);
        Assert.Equal(server.Count, server.Select(member => member.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains(ReceiverResolver.ServerMembers(player, ScriptSide.Client), member => member.Name == "account");
        Assert.DoesNotContain(ReceiverResolver.ServerMembers(player, ScriptSide.Client), member => member.Name == "join");

        Assert.Contains(ReceiverResolver.ServerMembers(Known("findnpc(\"a\").|"), ScriptSide.Server), member => member.Receiver == "TServerNPC");
        Assert.Contains(ReceiverResolver.ServerMembers(Known("level.|"), ScriptSide.Server), member => member.Receiver == "TServerLevel");

        Receiver text = Known("(\"a\").|");
        Assert.Contains(ReceiverResolver.ServerMembers(text, ScriptSide.Client), member => member.Name == "length");
        Assert.Contains(ReceiverResolver.ServerMembers(text, ScriptSide.Server), member => member.Name == "length");
        Assert.Contains(ReceiverResolver.ServerMembers(Known("temp.a = {1}.|"), ScriptSide.Client), member => member.Name == "size");

        Receiver gui = Known("new GuiWindowCtrl(\"w\") { this.| }");
        Assert.Contains(ReceiverResolver.ServerMembers(gui, ScriptSide.Client), member => member.Name == "width");
        Assert.Contains(ReceiverResolver.ServerMembers(Known("new GuiTextCtrl(\"t\") { this.profile.| }"), ScriptSide.Client),
            member => member.Name == "fontColor");

        Receiver joinedGui = Known("new GuiButtonCtrl(\"b\") { join(\"Skin\"); this.| }");
        Assert.Contains(ReceiverResolver.ServerMembers(joinedGui, ScriptSide.Client), member => member.Name == "width");

        Assert.Empty(ReceiverResolver.ServerMembers(Known("server.|"), ScriptSide.Server));
        Assert.Empty(ReceiverResolver.ServerMembers(Known("MyClass::|"), ScriptSide.Server));
        Assert.Empty(ReceiverResolver.ServerMembers(Known("temp.n = 3; temp.n.|"), ScriptSide.Server));
        Assert.Empty(ReceiverResolver.ServerMembers(null!, ScriptSide.Server));
    }

    [Fact]
    public void A_class_that_cannot_be_read_gives_no_members_and_no_claim()
    {
        var locked = new LockedSource();
        Receiver joined = Known("function f() { temp.o.join(\"Secret\"); temp.o.| }", locked);
        Assert.Equal(ReceiverKind.Joined, joined.Kind);
        Assert.Empty(ReceiverResolver.ServerMembers(joined, ScriptSide.Server));

        var walk = new ClassWalk(locked, CancellationToken.None);
        Assert.Empty(walk.Functions(joined.JoinedClasses.Select(name => (name, true)), ScriptSide.Server));
        Assert.False(walk.IsComplete);

        Receiver statics = Known("Secret::|", locked);
        Assert.Equal(ReceiverKind.ClassStatic, statics.Kind);
        Assert.Empty(ReceiverResolver.ServerMembers(statics, ScriptSide.Server));

        // The resolver itself never asks the source, so a source that throws changes nothing.
        Receiver withBroken = Known("function f() { temp.o.join(\"Secret\"); temp.o.| }", new ThrowingSource());
        Assert.Equal(joined.Kind, withBroken.Kind);
        Assert.Equal(joined.JoinedClasses, withBroken.JoinedClasses);
        Assert.Equal(1, locked.Asked); // only the walk asked, once: resolving never does
    }

    [Fact]
    public void Unfinished_code_does_not_throw_at_any_offset()
    {
        string[] texts =
        [
            string.Empty, ".", "::", ":", "player.", "this.", "temp.(", "temp.(\"a\" @", "with (", "with (findplayer(", "new GuiX() {",
            "new GuiX() { this.", "findplayer(\"x\".", "\"abc", "/* this.", "a::", "::b", "temp.a = {1, 2.", "temp.(\"a\").(\"b\").",
            ")))).", "]]]].", "}}}}.", "((((.", "with (this) { with (this) { with (this) { with (this) { with (this) { this.",
            "function f(a) { a.", "join(\"x\"); this.", "temp.v = temp.v.", "x = éè.", "temp.😀.", "\r\nplayer.\r\n",
        ];
        foreach (string text in texts)
        {
            IntelligenceContext context = Context(text);
            for (int offset = -1; offset <= text.Length + 1; offset++)
            {
                _ = ReceiverResolver.Resolve(context, offset);
                _ = ReceiverResolver.ThisAt(context, offset);
            }
        }

        Assert.Null(ReceiverResolver.Resolve(null!, 0));
        Assert.Null(ReceiverResolver.ThisAt(null!, 0));
        var empty = new IntelligenceContext(ScriptModel.Build("player."), null!, null!, null!);
        Assert.Equal(ReceiverKind.Player, ReceiverResolver.Resolve(empty, 6)?.Kind);
    }

    [Fact]
    public void Hostile_texts_are_bounded()
    {
        // Ten thousand nested "with (this) {": the resolution of "this" stops at its limit.
        var nested = new StringBuilder();
        for (int i = 0; i < 10_000; i++)
        {
            nested.Append("with (this) {");
        }

        nested.Append("this.");
        IntelligenceContext deep = Context(nested.ToString());
        Assert.NotNull(ReceiverResolver.Resolve(deep, nested.Length - 1));

        // A receiver chain far longer than any that is followed.
        string chain = "player" + string.Concat(Enumerable.Repeat(".x", 50_000)) + ".";
        Assert.Equal(ReceiverKind.None, ReceiverResolver.Resolve(Context(chain), chain.Length - 1)?.Kind);

        // Brackets that never close before a dot.
        string open = new string('(', 200_000) + "player.";
        Assert.NotNull(ReceiverResolver.Resolve(Context(open), open.Length - 1));

        // A large text is not analysed.
        string large = new string(' ', EditorLimits.LargeContentBytes) + "player.";
        Assert.Null(ReceiverResolver.Resolve(Context(large), large.Length - 1));

        // Many joins and assignments: each resolution stays quick.
        var many = new StringBuilder("function f() {\n");
        for (int i = 0; i < 20_000; i++)
        {
            many.Append("temp.o.join(\"C").Append(i).Append("\"); temp.v = 1;\n");
        }

        many.Append("temp.v = temp.v.");
        IntelligenceContext wide = Context(many.ToString());
        IntelligenceContext wideJoined = Context(many + "x; temp.o.");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Receiver? receiver = ReceiverResolver.Resolve(wide, many.Length - 1);
        Receiver? joined = ReceiverResolver.Resolve(wideJoined, many.Length + 9);
        watch.Stop();
        Assert.Equal(ReceiverKind.None, receiver?.Kind);
        Assert.Equal(ReceiverKind.Joined, joined?.Kind);
        Assert.True(joined!.JoinedClasses.Count <= 64);
        // A bound against a quadratic search back through 20,000 statements, not a speed measure: 10 s so that a slow, busy CI runner does not fail it.
        Assert.True(watch.ElapsedMilliseconds < 10_000, $"took {watch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void No_game_names_is_empty()
    {
        Assert.Empty(NoGameNames.Instance.Players);
        Assert.Empty(NoGameNames.Instance.Weapons);
        Assert.Empty(NoGameNames.Instance.Npcs);
        Assert.Empty(NoGameNames.Instance.Levels);
        Assert.Same(NoGameNames.Instance, NoGameNames.Instance);
    }

    [Fact]
    public void A_class_whose_name_starts_with_Gui_gets_no_control_members()
    {
        // "new GuiHelpers()" makes an object of a class (or of a template), not a Gui control: the control members are not its own.
        Receiver helpers = Known("temp.h = new GuiHelpers();\ntemp.h.|");
        Assert.Equal(ReceiverKind.Class, helpers.Kind);
        Assert.DoesNotContain(ReceiverResolver.ServerMembers(helpers, ScriptSide.Client), member => member.Name == "extent");
        Assert.DoesNotContain(ReceiverResolver.ServerMembers(helpers, ScriptSide.Server), member => member.Name == "extent");

        Receiver window = Known("temp.w = new GuiWindowCtrl();\ntemp.w.|");
        Assert.Contains(ReceiverResolver.ServerMembers(window, ScriptSide.Client), member => member.Name == "extent");
    }
}
