using RemoteControl.Scripting.Intelligence;
using RemoteControl.Scripting.Semantics;

namespace RemoteControl.Scripting.Tests;

public sealed class NavigationTests
{
    // Classes, weapons and NPCs by name, read from their texts the way the editor reads any script. A locked name is in the list
    // but its text never comes; a loading one was asked and has not arrived; an empty one answers Readable without a summary
    // (against the contract); a defaulted one answers default(ClassLookup). Every name asked is recorded. A hostile source answers
    // Readable for every name, unsafe ones included, so that a name asked that should not have been would give a definition.
    private sealed class FakeClassSource(bool listLoaded = true, bool hostile = false) : IClassSource
    {
        private readonly Dictionary<string, ClassSummary> _classes = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ClassSummary> _weapons = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ClassSummary> _npcs = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _locked = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _loading = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _empty = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _defaulted = new(StringComparer.OrdinalIgnoreCase);

        public List<string> Asked { get; } = [];

        public bool IsListLoaded => listLoaded;

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public FakeClassSource Add(string name, string text)
        {
            _classes[name] = ClassSummary.From(name, ScriptModel.Build(text));
            return this;
        }

        public FakeClassSource Weapon(string name, string text)
        {
            _weapons[name] = ClassSummary.From(name, ScriptModel.Build(text));
            return this;
        }

        public FakeClassSource Npc(string name, string text)
        {
            _npcs[name] = ClassSummary.From(name, ScriptModel.Build(text));
            return this;
        }

        public FakeClassSource Locked(string name) => With(_locked, name);

        public FakeClassSource Loading(string name) => With(_loading, name);

        public FakeClassSource Empty(string name) => With(_empty, name);

        public FakeClassSource Defaulted(string name) => With(_defaulted, name);

        public ClassLookup FindClass(string name) => Find(_classes, name);

        public ClassLookup FindWeapon(string name) => Find(_weapons, name);

        public ClassLookup FindNpc(string name) => Find(_npcs, name);

        private FakeClassSource With(HashSet<string> set, string name)
        {
            set.Add(name);
            return this;
        }

        private ClassLookup Find(Dictionary<string, ClassSummary> scripts, string name)
        {
            Asked.Add(name);
            if (hostile)
            {
                return new ClassLookup(ClassState.Readable, name, ClassSummary.From(name, ScriptModel.Build("public function hello() {}\npublic function fire() {}\npublic function " + "Ctor() {}")));
            }

            if (_defaulted.Contains(name))
            {
                return default;
            }

            if (_loading.Contains(name))
            {
                return new ClassLookup(ClassState.Loading, name, null);
            }

            if (_empty.Contains(name))
            {
                return new ClassLookup(ClassState.Readable, name, null);
            }

            if (_locked.Contains(name))
            {
                return new ClassLookup(ClassState.Unreadable, name, null);
            }

            if (scripts.TryGetValue(name, out ClassSummary? summary))
            {
                return new ClassLookup(ClassState.Readable, summary.Name, summary);
            }

            return new ClassLookup(listLoaded ? ClassState.Missing : ClassState.Unreadable, name, null);
        }
    }

    private const string UtilsText = "// Tools for everyone.\npublic function hello(who) { }\nfunction secret() { }\npublic function Utils(size) { }\n";

    private static IntelligenceContext Context(string text, IClassSource? classes = null) =>
        new(ScriptModel.Build(text), ApiDefinitionSet.BuiltInOnly, classes ?? NoClassSource.Instance, NoGameNames.Instance);

    // The text without its marker, and the offset the marker stands at.
    private static (string Text, int Offset) Split(string textWithMarker)
    {
        int offset = textWithMarker.IndexOf('|', StringComparison.Ordinal);
        Assert.True(offset >= 0, "the text needs a marker");
        return (textWithMarker.Remove(offset, 1), offset);
    }

    private static DefinitionTarget? Definition(string textWithMarker, IClassSource? classes = null)
    {
        (string text, int offset) = Split(textWithMarker);
        return Navigation.Definition(Context(text, classes), offset);
    }

    // The text a same-script definition points at.
    private static string Named(string textWithMarker, IClassSource? classes = null)
    {
        (string text, int offset) = Split(textWithMarker);
        DefinitionTarget? target = Navigation.Definition(Context(text, classes), offset);
        Assert.NotNull(target);
        Assert.Equal(DefinitionKind.ScriptSymbol, target.Kind);
        Assert.Equal(string.Empty, target.ScriptName);
        return text.Substring(target.Offset, target.Length);
    }

    [Fact]
    public void Definition_of_local_function()
    {
        const string text = "function hello(a) { }\nfunction onCreated() {\n  hello(1);\n  this.hello(2);\n}\n";
        int declaration = text.IndexOf("hello", StringComparison.Ordinal);
        int use = text.IndexOf("hello(1)", StringComparison.Ordinal);
        foreach (int offset in new[] { use, use + 2, use + 5, text.IndexOf("hello(2)", StringComparison.Ordinal) + 1, declaration + 1 })
        {
            DefinitionTarget? target = Navigation.Definition(Context(text), offset);
            Assert.Equal(new DefinitionTarget(DefinitionKind.ScriptSymbol, string.Empty, declaration, 5, "Function hello"), target);
        }

        // A function of the other side is not this one; nothing is at a space or past the end.
        Assert.Null(Definition("function f() {}\n//#CLIENTSIDE\nfunction g() { f|(); }"));
        Assert.Null(Navigation.Definition(Context(text), text.IndexOf("  hello", StringComparison.Ordinal)));
        Assert.Null(Navigation.Definition(Context(text), text.Length + 1));
        Assert.Null(Navigation.Definition(Context(text), -1));
    }

    [Fact]
    public void Definition_of_class_function_points_into_the_class()
    {
        var classes = new FakeClassSource().Add("Utils", UtilsText);
        int hello = UtilsText.IndexOf("hello", StringComparison.Ordinal);
        int secret = UtilsText.IndexOf("secret", StringComparison.Ordinal);
        var expected = new DefinitionTarget(DefinitionKind.Class, "Utils", hello, 5, "Function hello of class Utils");

        Assert.Equal(expected, Definition("import Utils;\nfunction onCreated() { hel|lo(); }", classes));
        Assert.Equal(expected, Definition("function onCreated() { Utils::hel|lo(); }", classes));
        Assert.Equal(expected, Definition("join(\"utils\");\nfunction onCreated() { hello|(); }", classes));

        // A join brings every function; the name is the server's spelling.
        DefinitionTarget? joined = Definition("join(\"utils\");\nfunction onCreated() { sec|ret(); }", classes);
        Assert.Equal(new DefinitionTarget(DefinitionKind.Class, "Utils", secret, 6, "Function secret of class Utils"), joined);

        // An import brings the public functions only, and Class:: what is public.
        Assert.Null(Definition("import Utils;\nfunction onCreated() { sec|ret(); }", classes));
        Assert.Null(Definition("function onCreated() { Utils::sec|ret(); }", classes));

        // The object of a class (new) and an object that joins it.
        Assert.Equal(expected, Definition("function onCreated() { temp.u = new Utils(); temp.u.hel|lo(); }", classes));
        Assert.Equal(expected, Definition("function onCreated() { temp.o.join(\"Utils\"); temp.o.hel|lo(); }", classes));
    }

    [Fact]
    public void Definition_of_class_name_in_join()
    {
        var classes = new FakeClassSource().Add("Utils", UtilsText);
        var expected = new DefinitionTarget(DefinitionKind.Class, "Utils", 0, 0, "Class Utils");
        Assert.Equal(expected, Definition("join(\"Ut|ils\");", classes));
        Assert.Equal(expected, Definition("join(\"|utils\");", classes));
        Assert.Equal(expected, Definition("join(\"Utils|\");", classes));
        Assert.Equal(expected, Definition("this.join(\"Ut|ils\");", classes));
        Assert.Equal(expected, Definition("import Ut|ils;", classes));
        Assert.Equal(expected, Definition("import Utils|;", classes));
        Assert.Equal(expected, Definition("function f() { Uti|ls::hello(); }", classes));

        // "new Class" names the class, at offset 0, with or without a constructor.
        Assert.Equal(expected, Definition("function f() { temp.u = new Ut|ils(1); }", classes));
        classes.Add("Plain", "public function other() {}");
        Assert.Equal(new DefinitionTarget(DefinitionKind.Class, "Plain", 0, 0, "Class Plain"), Definition("function f() { temp.p = new Pla|in(); }", classes));

        // A Gui control or a type of the server is no class of the server.
        Assert.Null(Definition("function f() { new GuiWindow|Ctrl(\"w\") { } }", classes));
        Assert.Null(Definition("function f() { temp.v = new TStatic|Var(); }", classes));
    }

    [Fact]
    public void Definition_of_the_type_of_an_import_is_its_constructor()
    {
        const string orm = "/** Opens. */\npublic function ORM(dbName) { return this; }\npublic function registerEntity(entity) { }\n";
        var classes = new FakeClassSource().Add("class_gsorm.orm", orm);
        int constructor = orm.IndexOf("ORM", StringComparison.Ordinal);
        int register = orm.IndexOf("registerEntity", StringComparison.Ordinal);
        const string imports = "import class_gsorm.orm;\n";

        Assert.Equal(
            new DefinitionTarget(DefinitionKind.Class, "class_gsorm.orm", constructor, 3, "Function ORM of class class_gsorm.orm"),
            Definition(imports + "function onCreated() { this.ORM = new O|RM(\"players\"); }", classes));
        Assert.Equal(
            new DefinitionTarget(DefinitionKind.Class, "class_gsorm.orm", register, 14, "Function registerEntity of class class_gsorm.orm"),
            Definition(imports + "function onCreated() { this.ORM = new ORM(\"players\"); this.ORM.regis|terEntity(1); }", classes));

        // The class path of the import names the class.
        Assert.Equal(new DefinitionTarget(DefinitionKind.Class, "class_gsorm.orm", 0, 0, "Class class_gsorm.orm"), Definition("import class_gsorm.o|rm;", classes));

        // An unreadable or missing class, or no import: nowhere to go.
        Assert.Null(Definition(imports + "function onCreated() { this.ORM = new O|RM(\"players\"); }", new FakeClassSource().Locked("class_gsorm.orm")));
        Assert.Null(Definition(imports + "function onCreated() { this.ORM = new O|RM(\"players\"); }", new FakeClassSource()));
        Assert.Null(Definition("function onCreated() { this.ORM = new O|RM(\"players\"); }", classes));
    }

    [Fact]
    public void Definition_of_unreadable_class_is_null()
    {
        var classes = new FakeClassSource().Locked("Secret").Add("Utils", UtilsText);
        Assert.Null(Definition("import Sec|ret;", classes));
        Assert.Null(Definition("join(\"Sec|ret\");", classes));
        Assert.Null(Definition("function f() { Sec|ret::hello(); }", classes));
        Assert.Null(Definition("function f() { Secret::hel|lo(); }", classes));
        Assert.Null(Definition("function f() { temp.s = new Sec|ret(); }", classes));
        Assert.Null(Definition("import Secret;\nfunction f() { hel|lo(); }", classes));
        Assert.Null(Definition("function f() { temp.s = new Secret(); temp.s.hel|lo(); }", classes));
        Assert.Contains("Secret", classes.Asked, StringComparer.OrdinalIgnoreCase);

        // A readable class next to it still answers.
        Assert.NotNull(Definition("import Secret;\nimport Utils;\nfunction f() { hel|lo(); }", classes));
    }

    [Fact]
    public void Definition_through_finder()
    {
        const string bow = "/** Shoots. */\npublic function fire(power) { }\nfunction hidden() { }\n";
        const string bank = "public function deposit(amount) { }\n";
        var classes = new FakeClassSource().Weapon("Tools/Bow", bow).Npc("Bank", bank);

        Assert.Equal(
            new DefinitionTarget(DefinitionKind.Weapon, "Tools/Bow", bow.IndexOf("fire", StringComparison.Ordinal), 4, "Function fire of weapon Tools/Bow"),
            Definition("function f() { findweapon(\"Tools/Bow\").fi|re(); }", classes));
        Assert.Equal(
            new DefinitionTarget(DefinitionKind.Npc, "Bank", bank.IndexOf("deposit", StringComparison.Ordinal), 7, "Function deposit of NPC Bank"),
            Definition("function f() { temp.n = findnpc(\"Bank\"); temp.n.depo|sit(5); }", classes));

        // Only public functions, only readable scripts, only safe names.
        Assert.Null(Definition("function f() { findweapon(\"Tools/Bow\").hid|den(); }", classes));
        Assert.Null(Definition("function f() { findnpc(\"Nobody\").depo|sit(); }", classes));
        Assert.Null(Definition("function f() { findweapon(\"../Bow\").fi|re(); }", classes));
        Assert.DoesNotContain("../Bow", classes.Asked);
    }

    [Fact]
    public void Definition_follows_a_temp_variable_that_holds_a_weapon_with_a_dash_and_a_folder_in_its_name()
    {
        const string movement = "/** Stand up. */\npublic function standUp() { }\n\n/** Sets a pose. */\npublic function setPose(pose) { }\n";
        var classes = new FakeClassSource().Weapon("-System/Movement", movement);
        const string caller = "function togglePose(temp.pose) {\n  temp.movement = findweapon(\"-System/Movement\");\n  if (temp.movement == NULL)\n    return false;\n"
            + "  if ((\"\" @ player.ani.name).pos(temp.pose) >= 0)\n    temp.movement.standUp();\n  else\n    temp.movement.setP|ose(temp.pose);\n  return true;\n}\n";

        Assert.Equal(
            new DefinitionTarget(DefinitionKind.Weapon, "-System/Movement", movement.IndexOf("setPose", StringComparison.Ordinal), 7, "Function setPose of weapon -System/Movement"),
            Definition(caller, classes));
    }

    [Fact]
    public void Definition_through_findweapon_and_findnpc_exists_only_on_the_server_side()
    {
        const string bow = "public function fire(power) { }\n";
        const string bank = "public function deposit(amount) { }\n";
        var classes = new FakeClassSource().Weapon("Tools/Bow", bow).Npc("Bank", bank);

        // The server side calls the script of a weapon or an NPC; the client side cannot, so nothing is offered there.
        Assert.NotNull(Definition("function f() { findweapon(\"Tools/Bow\").fi|re(); }", classes));
        Assert.NotNull(Definition("function f() { temp.n = findnpc(\"Bank\"); temp.n.depo|sit(5); }", classes));
        Assert.Null(Definition("//#CLIENTSIDE\nfunction f() { findweapon(\"Tools/Bow\").fi|re(); }", classes));
        Assert.Null(Definition("//#CLIENTSIDE\nfunction f() { temp.n = findnpc(\"Bank\"); temp.n.depo|sit(5); }", classes));
        Assert.Null(Definition("//#CLIENTSIDE\nfunction f() { temp.w = findweapon(\"Tools/Bow\"); temp.w.fi|re(); }", classes));

        // Not even a function the weapon declares on its own client side: the call is made from the client, which has no finders.
        var both = new FakeClassSource().Weapon("Tools/Bow", "public function fire(power) { }\n//#CLIENTSIDE\npublic function glow() { }\n");
        Assert.Null(Definition("//#CLIENTSIDE\nfunction f() { findweapon(\"Tools/Bow\").gl|ow(); }", both));
    }

    [Fact]
    public void Definition_makes_no_claim_for_a_class_that_was_not_read()
    {
        // Missing, unreadable, loading, read without a summary, a defaulted answer, and a list that is not loaded: never a target.
        var classes = new FakeClassSource().Locked("Locked").Loading("Pending").Empty("Hollow").Defaulted("Ghost");
        foreach (string name in new[] { "Nope", "Locked", "Pending", "Hollow", "Ghost" })
        {
            foreach (string text in Uses(name))
            {
                Assert.Null(Definition(text, classes));
            }

            Assert.Contains(name, classes.Asked);
        }

        var unloaded = new FakeClassSource(listLoaded: false).Add("Utils", UtilsText);
        foreach (string text in Uses("Utils").Take(4))
        {
            Assert.Null(Definition(text, unloaded));
        }

        // Without a session nothing is known.
        foreach (string text in Uses("Utils"))
        {
            Assert.Null(Definition(text));
        }
    }

    [Fact]
    public void Unsafe_names_are_never_asked_and_give_nothing()
    {
        // The source would answer anything as readable: a name asked that should not be would give a definition.
        var hostile = new FakeClassSource(hostile: true);
        string[] texts =
        [
            "join(\"../x|\");",
            "join(\"C:x|\");",
            "join(\"a/b|\");",
            "join(\"a\\\\b|\");",
            "join(\"\u0001x|\");",
            "this.join(\"../secret|\");",
            "join(\"a/b\");\nfunction f() { hel|lo(); }",
            "function f() { temp.o.join(\"../x\"); temp.o.hel|lo(); }",
            "function f() { findweapon(\"../Bow\").fi|re(); }",
            "function f() { findnpc(\"C:x\").fi|re(); }",
            "function f() { findweapon(\"/Tools\").fi|re(); }",
        ];
        foreach (string text in texts)
        {
            Assert.Null(Definition(text, hostile));
        }

        Assert.Empty(hostile.Asked);

        // A safe name is still asked and answered.
        Assert.NotNull(Definition("join(\"Saf|e\");", hostile));
        Assert.Equal(["Safe"], hostile.Asked);
    }

    [Fact]
    public void A_walk_that_met_an_unreadable_class_finds_only_what_it_read()
    {
        // A imports B, B is locked: a function A does not have is not claimed anywhere; one A has is found.
        var classes = new FakeClassSource()
            .Add("A", "import B;\npublic function own() { }\n")
            .Locked("B")
            .Add("C", "join(\"Pending\");\npublic function other() { }\n")
            .Loading("Pending");
        Assert.Null(Definition("import A;\nfunction f() { fro|mB(); }", classes));
        Assert.Contains("B", classes.Asked);
        Assert.Equal(DefinitionKind.Class, Definition("import A;\nfunction f() { o|wn(); }", classes)?.Kind);
        Assert.Null(Definition("join(\"C\");\nfunction f() { pend|ing(); }", classes));
        Assert.Equal("C", Definition("join(\"C\");\nfunction f() { oth|er(); }", classes)?.ScriptName);
    }

    [Fact]
    public void Definition_of_enum_and_enum_member()
    {
        const string script = "enum Colors {\n  Red = 1,\n  Green = Red\n}\nenum {\n  Small,\n  Large = 9\n}\nfunction f() {\n  temp.c = Colors.Green;\n  temp.s = Large;\n  temp.n = Col|ors.Red;\n}\n";
        Assert.Equal("Colors", Named(script));
        (string text, _) = Split(script);
        int green = text.IndexOf("Green", StringComparison.Ordinal);
        int use = text.IndexOf("Colors.Green", StringComparison.Ordinal) + "Colors.".Length + 2;
        DefinitionTarget? target = Navigation.Definition(Context(text), use);
        Assert.Equal(new DefinitionTarget(DefinitionKind.ScriptSymbol, string.Empty, green, 5, "Member Green of enum Colors"), target);

        // A member of an enum without a name, used bare.
        int large = text.IndexOf("Large", StringComparison.Ordinal);
        target = Navigation.Definition(Context(text), text.IndexOf("= Large", StringComparison.Ordinal) + 3);
        Assert.Equal(new DefinitionTarget(DefinitionKind.ScriptSymbol, string.Empty, large, 5, "Member Large of an enum without a name"), target);

        // An enum a class brings has no place in this script: nothing is claimed about where it is.
        var classes = new FakeClassSource().Add("Palette", "enum Shades { Dark, Light }\n");
        Assert.Null(Definition("import Palette;\nfunction f() { temp.s = Shades.Da|rk; }", classes));
    }

    [Fact]
    public void Definition_of_variables_and_parameters()
    {
        Assert.Equal("count", Named("function f() {\n  temp.count = 1;\n  temp.co|unt += 2;\n}\n"));
        (string text, int offset) = Split("function f() {\n  temp.count = 1;\n  temp.co|unt += 2;\n}\n");
        Assert.Equal(text.IndexOf("count", StringComparison.Ordinal), Navigation.Definition(Context(text), offset)!.Offset);
        Assert.Equal("Variable temp.count", Navigation.Definition(Context(text), offset)!.Description);

        // Each function has its own temp: the declaration is the one of this function.
        (text, offset) = Split("function a() { temp.x = 1; }\nfunction b() { temp.x = \"s\"; echo(temp.|x); }\n");
        Assert.Equal(text.IndexOf("x = \"s\"", StringComparison.Ordinal), Navigation.Definition(Context(text), offset)!.Offset);

        // this. is shared by the functions of the script; thiso is the same object at script level.
        (text, offset) = Split("function onCreated() { this.gold = 5; }\nfunction g() { echo(this.go|ld); }\n");
        Assert.Equal(text.IndexOf("gold", StringComparison.Ordinal), Navigation.Definition(Context(text), offset)!.Offset);

        // A parameter, in the header of its function; the parameter hides a function of the same name.
        Assert.Equal("who", Named("function give(amount, who) {\n  echo(wh|o);\n}\n"));
        (text, offset) = Split("function who() {}\nfunction give(amount, /* c */ who) {\n  echo(wh|o);\n}\n");
        Assert.Equal(text.IndexOf("who)", StringComparison.Ordinal), Navigation.Definition(Context(text), offset)!.Offset);
        Assert.Equal("Parameter who of give", Navigation.Definition(Context(text), offset)!.Description);

        // A member also written by a dynamic name: the first place its name is written plainly.
        (text, offset) = Split("function f() { this.(\"dyn\") = 1; temp.y = this.d|yn; echo(this.dyn); }");
        Assert.Equal(offset - 1, Navigation.Definition(Context(text), offset)!.Offset);
    }

    [Fact]
    public void Offsets_with_crlf_tabs_and_surrogate_pairs()
    {
        const string text = "// \U0001F600 smile\r\n\tfunction hello(\U0001D400x) {\r\n\t\techo(\"\U0001F600\");\r\n\t}\r\nfunction g() {\r\n\thello(1);\r\n\ttemp.\U0001D400v = 2;\r\n\ttemp.\U0001D400v++;\r\n}\r\n";
        var context = Context(text);
        int declaration = text.IndexOf("hello", StringComparison.Ordinal);
        int use = text.LastIndexOf("hello", StringComparison.Ordinal);
        Assert.Equal(declaration, Navigation.Definition(context, use)!.Offset);
        Assert.Equal(declaration, Navigation.Definition(context, use + 5)!.Offset);

        // A name that starts with a surrogate pair: both halves of the pair find it.
        int variable = text.IndexOf("\U0001D400v", StringComparison.Ordinal);
        int second = text.LastIndexOf("\U0001D400v", StringComparison.Ordinal);
        foreach (int offset in new[] { second, second + 1, second + 2, second + 3 })
        {
            DefinitionTarget? target = Navigation.Definition(context, offset);
            Assert.NotNull(target);
            Assert.Equal((variable, 3), (target.Offset, target.Length));
        }

        // Every offset gives a target inside the text, never between the halves of a pair.
        for (int offset = -1; offset <= text.Length + 1; offset++)
        {
            if (Navigation.Definition(context, offset) is { Kind: DefinitionKind.ScriptSymbol } target)
            {
                Assert.InRange(target.Offset, 0, text.Length - target.Length);
                Assert.False(char.IsLowSurrogate(text[target.Offset]));
            }
        }

        // Lines and columns count CR LF, LF and a lone CR as one break each, a tab as one column, a pair as two.
        const string mixed = "a\r\nb a\nc\ra\r\n\U0001F600\ta\n";
        IReadOnlyList<UsageHit> hits = Navigation.Usages("a", DefinitionKind.Class, "X", [new ScriptText(DefinitionKind.Class, "X", mixed)]);
        Assert.Equal(
            [(1, 1, "a", 0), (2, 3, "b a", 5), (4, 1, "a", 9), (5, 4, "\U0001F600\ta", 15)],
            hits.Select(hit => (hit.Line, hit.Column, hit.LineText, hit.Offset)).ToList());
        Assert.All(hits, hit => Assert.Equal("a", mixed.Substring(hit.Offset, hit.Length)));
    }

    [Fact]
    public void Usages_ignore_strings_and_comments()
    {
        const string text = "// hello in a comment\n/* hello\n hello */\nfunction hello() {\n  echo(\"hello\");\n  echo('hello');\n  HELLO();\n  this.hello();\n  temp.hellos = 1;\n  Utils::hello();\n}\n";
        IReadOnlyList<UsageHit> hits = Navigation.Usages("hello", DefinitionKind.ScriptSymbol, "Mine", [new ScriptText(DefinitionKind.Weapon, "Mine", text)]);
        Assert.Equal([4, 7, 8, 10], hits.Select(hit => hit.Line).ToList());
        Assert.All(hits, hit => Assert.Equal("hello", text.Substring(hit.Offset, hit.Length), ignoreCase: true));
        Assert.All(hits, hit => Assert.Equal("Weapon:Mine", hit.ScriptKey));
        Assert.Equal(text.IndexOf("hello();\n}", StringComparison.Ordinal), hits[^1].Offset);

        // The name of a class: the whole class argument of join and import counts, other strings do not.
        const string joins = "join(\"Utils\");\nimport \"utils\";\nimport Utils;\njoin(\"Utils\" @ x);\necho(\"Utils\");\nUtils::f();\n";
        hits = Navigation.Usages("Utils", DefinitionKind.Class, "Utils", [new ScriptText(DefinitionKind.Class, "Main", joins)]);
        Assert.Equal([(1, 7), (2, 9), (3, 8), (6, 1)], hits.Select(hit => (hit.Line, hit.Column)).ToList());

        // Not an identifier, or nothing given: nothing.
        Assert.Empty(Navigation.Usages("he llo", DefinitionKind.Class, "X", [new ScriptText(DefinitionKind.Class, "X", "he llo")]));
        Assert.Empty(Navigation.Usages(string.Empty, DefinitionKind.Class, "X", [new ScriptText(DefinitionKind.Class, "X", "x")]));
        Assert.Empty(Navigation.Usages("x", DefinitionKind.Class, "X", null!));
    }

    [Fact]
    public void Usages_across_scripts_with_line_and_column()
    {
        ScriptText main = new(DefinitionKind.Weapon, "Tools/Bow", "import Utils;\nfunction onCreated() {\n\thello(\"x\");\n}\n");
        ScriptText utils = new(DefinitionKind.Class, "Utils", "public function hello(who) {\r\n  echo(who);\r\n}\r\nfunction again() { hello(); }\r\n");
        ScriptText npc = new(DefinitionKind.Npc, "Bank", "function f() { temp.x = Utils::Hello(); }");
        IReadOnlyList<UsageHit> hits = Navigation.Usages("hello", DefinitionKind.Class, "Utils", [main, utils, npc, utils]);
        Assert.Equal(
            [
                new UsageHit("Weapon:Tools/Bow", 3, 2, "\thello(\"x\");", main.Text.IndexOf("hello", StringComparison.Ordinal), 5),
                new UsageHit("Class:Utils", 1, 17, "public function hello(who) {", 16, 5),
                new UsageHit("Class:Utils", 4, 20, "function again() { hello(); }", utils.Text.LastIndexOf("hello", StringComparison.Ordinal), 5),
                new UsageHit("Npc:Bank", 1, 32, "function f() { temp.x = Utils::Hello(); }", 31, 5),
            ],
            hits);
        Assert.Equal(Navigation.KeyOf(DefinitionKind.Npc, "Bank"), hits[^1].ScriptKey);

        // A symbol of one script is searched in that script only.
        hits = Navigation.Usages("who", DefinitionKind.ScriptSymbol, "utils", [main, utils, npc]);
        Assert.Equal([(1, 23), (2, 8)], hits.Select(hit => (hit.Line, hit.Column)).ToList());

        // A text too large to analyse is skipped.
        string large = "hello\n" + new string(' ', EditorLimits.LargeContentBytes);
        Assert.Empty(Navigation.Usages("hello", DefinitionKind.Class, "Utils", [new ScriptText(DefinitionKind.Class, "Big", large)]));
    }

    [Fact]
    public void Usages_are_capped()
    {
        string text = string.Concat(Enumerable.Repeat("hit(); ", 400)) + "\n" + string.Concat(Enumerable.Repeat("hit; ", 400));
        ScriptText[] scripts = [new(DefinitionKind.Class, "A", text), new(DefinitionKind.Class, "B", text)];
        IReadOnlyList<UsageHit> hits = Navigation.Usages("hit", DefinitionKind.Class, "A", scripts);
        Assert.Equal(Navigation.MaximumUsages, hits.Count);
        Assert.Equal(400, hits.Count(hit => hit.Line == 1));
        Assert.All(hits, hit => Assert.Equal("Class:A", hit.ScriptKey));

        // A long line is cut around the name, within the limit.
        Assert.All(hits, hit => Assert.InRange(hit.LineText.Length, 1, Navigation.MaximumLineText));
        Assert.All(hits, hit => Assert.Contains("hit", hit.LineText, StringComparison.Ordinal));

        // A line of surrogate pairs is never cut inside a pair.
        string pairs = string.Concat(Enumerable.Repeat("\U0001F600", 300)) + " hit " + string.Concat(Enumerable.Repeat("\U0001F600", 300));
        UsageHit cut = Assert.Single(Navigation.Usages("hit", DefinitionKind.Class, "P", [new ScriptText(DefinitionKind.Class, "P", pairs)]));
        Assert.InRange(cut.LineText.Length, 1, Navigation.MaximumLineText);
        Assert.False(char.IsLowSurrogate(cut.LineText[0]));
        Assert.False(char.IsHighSurrogate(cut.LineText[^1]));
        Assert.Contains(" hit ", cut.LineText, StringComparison.Ordinal);
    }

    [Fact]
    public void Code_being_typed_never_throws()
    {
        var classes = new FakeClassSource().Add("Utils", UtilsText).Locked("Secret");
        string[] texts =
        [
            string.Empty, "f", "function", "function (", "function f(a, b", "function f(a, b) {", "function f() { temp.", "function f() { temp.x = ",
            "import", "import Utils", "join(\"", "join(\"Ut", "join(\"Utils\"", "Utils::", "Utils::hel", "new ", "new Utils(", "enum {", "enum E { A,",
            "enum E { A, B", "\"unterminated", "/* open comment", "// comment\r", "@", "this.(\"", "findweapon(\"", "findweapon(\"Bow\").",
            "with (findplayer(\"x\")) { ", "}}}}", "{{{{", "a\r\nb\rc\n", "\U0001F600", "\uD800", "x\uDC00y", "function f() { Secret::",
        ];
        foreach (string text in texts)
        {
            var context = Context(text, classes);
            for (int offset = -1; offset <= text.Length + 1; offset++)
            {
                if (Navigation.Definition(context, offset) is { Kind: DefinitionKind.ScriptSymbol } target)
                {
                    Assert.InRange(target.Offset, 0, text.Length - target.Length);
                }
            }

            IReadOnlyList<UsageHit> hits = Navigation.Usages("f", DefinitionKind.Class, "x", [new ScriptText(DefinitionKind.Class, "x", text)]);
            Assert.All(hits, hit => Assert.InRange(hit.Offset, 0, text.Length - hit.Length));
        }

        Assert.Null(Navigation.Definition(null!, 0));
        Assert.Null(Navigation.Definition(Context("function hello() {}\n" + new string(' ', EditorLimits.LargeContentBytes)), 10));
    }

    [Fact]
    public void Cancellation_throws_OperationCanceledException()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var context = Context("function hello() {}\nfunction f() { hello(); }");
        Assert.Throws<OperationCanceledException>(() => Navigation.Definition(context, 10, cancelled.Token));
        Assert.Throws<OperationCanceledException>(() => Navigation.Usages("hello", DefinitionKind.Class, "x", [new ScriptText(DefinitionKind.Class, "x", "hello")], cancelled.Token));
    }

    // The places a class name is used, with the marker in the name.
    private static IEnumerable<string> Uses(string name)
    {
        string marked = name[..1] + "|" + name[1..];
        return
        [
            "import " + marked + ";",
            "join(\"" + marked + "\");",
            "function f() { " + marked + "::hello(); }",
            "function f() { temp.u = new " + marked + "(); }",
            "function f() { " + name + "::hel|lo(); }",
            "import " + name + ";\nfunction f() { hel|lo(); }",
        ];
    }
}
