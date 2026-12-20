using System.Text;
using RemoteControl.Scripting.Intelligence;
using RemoteControl.Scripting.Semantics;

namespace RemoteControl.Scripting.Tests;

public sealed class ContextCompletionTests
{
    // Classes by name, read from their texts the way the editor reads any script; a name listed as locked is in the class list
    // but its text never comes (no rights). Weapons and NPCs are kept apart from the classes.
    private sealed class FakeClassSource : IClassSource
    {
        private readonly Dictionary<string, ClassSummary> _classes = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ClassSummary> _weapons = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _locked = new(StringComparer.OrdinalIgnoreCase);

        public List<string> Asked { get; } = [];

        public bool IsListLoaded => true;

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

        public FakeClassSource Locked(string name)
        {
            _locked.Add(name);
            return this;
        }

        public ClassLookup FindClass(string name)
        {
            Asked.Add(name);
            if (_classes.TryGetValue(name, out ClassSummary? summary))
            {
                return new ClassLookup(ClassState.Readable, summary.Name, summary);
            }

            return new ClassLookup(_locked.Contains(name) ? ClassState.Unreadable : ClassState.Missing, name, null);
        }

        public ClassLookup FindWeapon(string name) =>
            _weapons.TryGetValue(name, out ClassSummary? summary)
                ? new ClassLookup(ClassState.Readable, summary.Name, summary)
                : new ClassLookup(_locked.Contains(name) ? ClassState.Unreadable : ClassState.Missing, name, null);

        public ClassLookup FindNpc(string name) => FindWeapon(name);
    }

    // A source that throws on every call, against its own contract.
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

    private sealed class Players(params OnlinePlayer[] players) : IGameNames
    {
        IReadOnlyList<OnlinePlayer> IGameNames.Players => players;

        public IReadOnlyList<string> Weapons => [];

        public IReadOnlyList<string> Npcs => [];

        public IReadOnlyList<string> Levels => [];
    }

    private static readonly ApiDefinitionSet Api = ApiDefinitionSet.Create(
    [
        new ApiDefinition("echo", "function", ["text"], scope: "server", description: "Writes to the RC chat."),
        new ApiDefinition("setTimer", "function", ["seconds"], scope: "script"),
        new ApiDefinition("onWeaponFired", "event", scope: "client"),
        new ApiDefinition("onCreated", "event", scope: "script"),
        new ApiDefinition("GuiWindowCtrl.canClose", "property", scope: "client", description: "Whether the window has a close button."),
        new ApiDefinition("GuiWindowCtrl.onCloseQuery", "event", scope: "client"),
        new ApiDefinition("playerHelper", "function", scope: "script"),
    ]);

    private static IntelligenceContext Context(string text, IClassSource? classes = null, IGameNames? names = null) =>
        new(ScriptModel.Build(text), Api, classes ?? NoClassSource.Instance, names ?? NoGameNames.Instance);

    private static (string Text, int Caret) Split(string textWithCaret)
    {
        int caret = textWithCaret.IndexOf('|', StringComparison.Ordinal);
        Assert.True(caret >= 0, "the text needs a caret marker");
        return (textWithCaret.Remove(caret, 1), caret);
    }

    private static CompletionResult? Complete(string textWithCaret, IClassSource? classes = null, IGameNames? names = null,
        CompletionTrigger trigger = CompletionTrigger.UserRequested)
    {
        (string text, int caret) = Split(textWithCaret);
        return ScriptIntelligence.Complete(Context(text, classes, names), caret, trigger);
    }

    // What the items insert: the names, without the parameter lists of the labels.
    private static string[] Names(string textWithCaret, IClassSource? classes = null, IGameNames? names = null)
    {
        CompletionResult? result = Complete(textWithCaret, classes, names);
        Assert.NotNull(result);
        return result.Items.Select(item => item.InsertText).ToArray();
    }

    [Fact]
    public void After_player_dot_offers_player_members()
    {
        string[] names = Names("function onCreated() { player.| }");
        Assert.Contains("account", names);
        Assert.DoesNotContain("echo", names);
        Assert.DoesNotContain("setTimer", names);

        // The variables of the scope come too, and what is typed filters.
        string[] typed = Names("function onCreated() { player.mygold = 5; player.myg| }");
        Assert.Contains("mygold", typed);
        Assert.DoesNotContain("account", typed);

        CompletionItem account = Complete("function onCreated() { player.acc| }")!.Items[0];
        Assert.Equal("account", account.InsertText);
        Assert.Equal(CompletionItemKind.Member, account.Kind);
    }

    [Fact]
    public void Client_side_server_objects_without_members_fall_back_to_the_old_engine()
    {
        var engine = new CompletionEngine(Api);
        foreach (string textWithCaret in new[]
        {
            "//#CLIENTSIDE\nplayer.|",
            "//#CLIENTSIDE\nlevel.|",
            "//#CLIENTSIDE\nfindnpc(\"x\").|",
            "//#CLIENTSIDE\nfindweapon(\"x\").|",
            "//#CLIENTSIDE\nthis.|",
            "//#CLIENTSIDE\nplayer.ac|",
        })
        {
            Assert.Null(Complete(textWithCaret));

            // The engine then gives exactly what it gave before the completion by context.
            (string text, int caret) = Split(textWithCaret);
            CompletionResult old = engine.Propose(text, caret, null);
            CompletionResult result = engine.Propose(text, caret, null, CompletionTrigger.UserRequested, Context(text));
            Assert.Equal(old.Items.Select(item => item.Label), result.Items.Select(item => item.Label));
            Assert.Equal((old.ReplaceStart, old.ReplaceLength), (result.ReplaceStart, result.ReplaceLength));
        }

        // What the script itself shows is still an answer: a variable of the scope, or the script's own functions after "this.".
        Assert.Equal(["x"], Names("//#CLIENTSIDE\nfunction onCreated() {\n  player.x = 1;\n  player.|\n}"));
        Assert.Contains("onCreated", Names("//#CLIENTSIDE\nfunction onCreated() {\n  this.|\n}"));

        // The server side is unchanged.
        string[] server = Names("player.|");
        Assert.Contains("account", server);
        Assert.Equal(ScriptIntelligence.MaximumProposals, server.Length);
        Assert.Contains("join", Names("findnpc(\"x\").|"));
    }

    [Fact]
    public void Inside_new_gui_block_offers_type_and_control_members()
    {
        string[] names = Names("//#CLIENTSIDE\nfunction onCreated() {\n  new GuiWindowCtrl(\"Test_Window\") { | }\n}");
        Assert.Contains("width", names);
        Assert.Contains("profile", names);
        Assert.Contains("canClose", names);
        Assert.DoesNotContain("account", names);

        CompletionItem canClose = Complete("//#CLIENTSIDE\nfunction onCreated() {\n  new GuiWindowCtrl(\"Test_Window\") { canCl| }\n}")!.Items[0];
        Assert.Equal("canClose", canClose.InsertText);
        Assert.Contains("close button", canClose.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void Gui_variable_dot_offers_gui_members()
    {
        string[] names = Names("//#CLIENTSIDE\nfunction onCreated() {\n  temp.w = new GuiWindowCtrl(\"a\");\n  temp.w.|\n}");
        Assert.Contains("width", names);
        Assert.Contains("canClose", names);
        Assert.Contains("onCloseQuery", names);
        Assert.DoesNotContain("echo", names);
    }

    [Fact]
    public void With_finder_offers_player_members()
    {
        string text = "function onCreated() {\n  with (findplayer(\"x\")) {\n    |\n  }\n}";
        string[] names = Names(text);
        Assert.Contains("account", names);

        // The rest of the general context is still there.
        Assert.Contains("echo", Names(text.Replace("|", "ech|", StringComparison.Ordinal)));
        Assert.Contains("onCreated", Names(text.Replace("|", "onCr|", StringComparison.Ordinal)));
    }

    [Fact]
    public void After_function_offers_events()
    {
        string[] server = Names("function |");
        Assert.Contains("onPlayerKilled", server);
        Assert.Contains("onCreated", server);
        Assert.DoesNotContain("echo", server);
        Assert.DoesNotContain("setTimer", server);
        Assert.DoesNotContain("onWeaponFired", server);

        string[] typed = Names("public function onPlayerK|");
        Assert.Equal("onPlayerKilled", typed[0]);

        // On the client side, the server's events are not offered; the API's client events are.
        string[] client = Names("//#CLIENTSIDE\nfunction on|");
        Assert.Contains("onWeaponFired", client);
        Assert.DoesNotContain("onPlayerKilled", client);
    }

    [Fact]
    public void After_new_offers_constructible()
    {
        var classes = new FakeClassSource()
            .Add("Shop", "public function Shop(name) { } public function buy() { }")
            .Add("Tools", "public function helper() { }");
        string[] names = Names("import Shop;\nimport Tools;\nfunction onCreated() {\n  temp.s = new |\n}", classes);
        Assert.Contains("GuiWindowCtrl", names);

        // The server's "new Type(" of a type an import brings calls the class's public function of the type's name (its
        // constructor): that one is offered. A class without such a function offers nothing, and no other function is offered.
        Assert.Contains("Shop", names);
        Assert.DoesNotContain("Tools", names);
        Assert.DoesNotContain("echo", names);
        Assert.DoesNotContain("buy", names);
    }

    private const string OrmClass =
        "/**\n * Opens the tables of a database.\n * @param {string} dbName the database\n */\npublic function ORM(dbName) {\n  this.dbName = dbName;\n  return this;\n}\n"
        + "/** Adds an entity. */\npublic function registerEntity(entity) { }\nfunction hidden() { }\n";

    private const string EntityClass = "public function Entity(tableName) { return this; }\npublic function field(name, type) { return this; }\n";

    private const string Imports = "import class_gsorm.orm;\nimport class_gsorm.entity;\n";

    [Fact]
    public void After_new_offers_the_constructors_of_the_imported_classes()
    {
        var classes = new FakeClassSource().Add("class_gsorm.orm", OrmClass).Add("class_gsorm.entity", EntityClass).Add("Other", "public function Other() { }");
        CompletionResult? result = Complete(Imports + "function onCreated() {\n  this.ORM = new |\n}", classes);
        Assert.NotNull(result);
        string[] names = result.Items.Select(item => item.InsertText).ToArray();
        Assert.Contains("ORM", names);
        Assert.Contains("Entity", names);
        Assert.Contains("GuiWindowCtrl", names);
        Assert.DoesNotContain("registerEntity", names);
        Assert.DoesNotContain("Other", names);
        CompletionItem orm = result.Items.First(item => item.InsertText == "ORM");
        Assert.Contains("dbName", orm.Label + orm.Info + orm.Summary, StringComparison.Ordinal);
        Assert.Equal(["dbName"], orm.Definition?.Parameters);

        // Ranked with the rest: what is typed narrows the list as everywhere else.
        string[] typed = Names(Imports + "function onCreated() {\n  this.ORM = new OR|\n}", classes);
        Assert.Equal("ORM", typed[0]);

        // A class that cannot be read, or an import without a class, offers nothing.
        var locked = new FakeClassSource().Locked("class_gsorm.orm");
        string[] none = Names(Imports + "function onCreated() {\n  this.ORM = new |\n}", locked);
        Assert.DoesNotContain("ORM", none);
        Assert.DoesNotContain("Entity", none);
    }

    [Fact]
    public void The_object_of_an_imported_constructor_completes_the_functions_of_its_class()
    {
        var classes = new FakeClassSource().Add("class_gsorm.orm", OrmClass).Add("class_gsorm.entity", EntityClass + "join(\"base_entity\");\n")
            .Add("base_entity", "public function save() { }\nfunction internal() { }\n");
        string[] orm = Names(Imports + "function onCreated() {\n  this.ORM = new ORM(\"players\");\n  this.ORM.|\n}", classes);
        Assert.Contains("registerEntity", orm);
        Assert.Contains("ORM", orm);
        Assert.DoesNotContain("hidden", orm);

        string[] entity = Names(Imports + "function onCreated() {\n  temp.o = new Entity(\"t\");\n  temp.o.|\n}", classes);
        Assert.Contains("field", entity);
        Assert.Contains("save", entity);
        Assert.DoesNotContain("registerEntity", entity);

        // Elsewhere in the script, through the variable of the script.
        string[] later = Names(Imports + "function onCreated() {\n  this.ORM = new ORM(\"players\");\n}\nfunction onLater() {\n  this.ORM.|\n}", classes);
        Assert.Contains("registerEntity", later);

        // Without the import the name is no class of the script: nothing of class_gsorm.orm is offered.
        string[] plain = Names("function onCreated() {\n  this.ORM = new ORM(\"players\");\n  this.ORM.|\n}", classes);
        Assert.DoesNotContain("registerEntity", plain);

        // An unreadable imported class offers nothing.
        var locked = new FakeClassSource().Locked("class_gsorm.orm");
        CompletionResult? nothing = Complete(Imports + "function onCreated() {\n  this.ORM = new ORM(\"players\");\n  this.ORM.|\n}", locked);
        Assert.True(nothing is null || nothing.Items.All(item => item.InsertText != "registerEntity"));
    }

    [Fact]
    public void Class_static_offers_public_only()
    {
        var classes = new FakeClassSource().Add("Util", """
            public function shown(a, b) { }
            function implicitOne() { }
            private function hidden() { }
            """);
        string[] names = Names("function onCreated() { Util::| }", classes);
        Assert.Equal(["shown"], names);

        CompletionItem shown = Complete("function onCreated() { util::sh| }", classes)!.Items[0];
        Assert.Equal("shown(a, b)", shown.Label);
        Assert.Equal(CompletionItemKind.Function, shown.Kind);
    }

    [Fact]
    public void Joined_class_functions_in_general_context()
    {
        var classes = new FakeClassSource()
            .Add("Helper", """
                /** Gives the answer. */
                function answer() { }
                private function secret() { }
                """)
            .Add("Imported", "public function shared() { } function notShared() { }");
        string text = "join(\"Helper\");\nimport Imported;\nenum Colors { Red, Green }\nfunction onCreated(who) {\n  temp.count = 1;\n  this.total = 2;\n  |\n}\nfunction other() { }";
        string[] names = Names(text, classes);
        Assert.Contains("answer", names);
        Assert.Contains("secret", names);
        Assert.Contains("shared", names);
        Assert.DoesNotContain("notShared", names);
        Assert.Contains("who", names);
        Assert.Contains("count", names);
        Assert.Contains("total", names);
        Assert.Contains("other", names);
        Assert.Contains("Colors", names);
        Assert.Contains("echo", names);

        // Variables come before functions, and the script and its classes before the API.
        Assert.True(Array.IndexOf(names, "count") < Array.IndexOf(names, "other"));
        Assert.True(Array.IndexOf(names, "answer") < Array.IndexOf(names, "echo"));

        CompletionItem answer = Complete(text.Replace("  |", "  answ|", StringComparison.Ordinal), classes)!.Items[0];
        Assert.Equal("answer", answer.InsertText);
        Assert.Contains("Gives the answer.", answer.Info, StringComparison.Ordinal);
        Assert.Contains("Gives the answer.", answer.Summary, StringComparison.Ordinal);

        // After the enum's name and a dot, its members.
        Assert.Equal(["Green", "Red"], Names(text.Replace("  |", "  Colors.|", StringComparison.Ordinal), classes).Order().ToArray());
    }

    [Fact]
    public void Imported_class_offers_nothing_when_unreadable()
    {
        var classes = new FakeClassSource().Locked("Locked");
        string text = "import Locked;\njoin(\"Locked\");\nfunction onCreated() {\n  |\n}";

        string[] general = Names(text, classes);
        Assert.Contains("onCreated", general);
        Assert.Contains("echo", general);
        Assert.Contains("Locked", classes.Asked);

        CompletionResult? statics = Complete(text.Replace("  |", "  Locked::|", StringComparison.Ordinal), classes);
        Assert.NotNull(statics);
        Assert.Empty(statics.Items);

        string[] made = Names(text.Replace("  |", "  temp.x = new |", StringComparison.Ordinal), classes);
        Assert.DoesNotContain("Locked", made);

        CompletionResult? member = Complete(text.Replace("  |", "  temp.x = new Locked();\n  temp.x.|", StringComparison.Ordinal), classes);
        Assert.NotNull(member);
        Assert.Empty(member.Items);

        // A weapon that cannot be read gives nothing; one that can gives its public functions.
        classes.Weapon("Bow", "public function fire() { } function reload() { }");
        string[] bow = Names("function onCreated() { findweapon(\"Bow\").| }", classes);
        Assert.Contains("fire", bow);
        Assert.DoesNotContain("reload", bow);
        string[] locked = Names("function onCreated() { findweapon(\"Locked\").| }", classes);
        Assert.DoesNotContain("fire", locked);
        Assert.Contains("join", locked);
    }

    [Fact]
    public void No_completion_in_comments_or_plain_strings()
    {
        foreach (string text in new[]
        {
            "// play|",
            "function f() { // ech|\n}",
            "/* ech| */",
            "/* unterminated ech|",
            "temp.a = \"ech|\";",
            "temp.a = \"ech|",
            "temp.a = 'ech|';",
            "temp.a = \"first line\n  still the string ech|\";",
        })
        {
            CompletionResult? result = Complete(text);
            Assert.NotNull(result);
            Assert.Empty(result.Items);

            // Through the engine too: the old proposals are not offered in their place.
            (string source, int caret) = Split(text);
            Assert.Empty(new CompletionEngine(Api).Propose(source, caret, null, CompletionTrigger.UserRequested, Context(source)).Items);
        }

        // Right after a comment or a string, it is code again.
        Assert.Contains("echo", Names("/* c */ech|"));
        Assert.Contains("echo", Names("temp.a = \"x\"; ech|"));

        // Corrected (final review, I3): a plain string that is not the first argument of a finder offers nothing, not even the
        // players online (the names belong to the finders' first argument only).
        var players = new Players(new OnlinePlayer("Steve", "stevie", string.Empty));
        Assert.Empty(Complete("x = \"ste|\";", names: players)!.Items);
        Assert.Contains(Complete("findplayer(\"ste|\");", names: players)!.Items, item => item.InsertText == "Steve");
    }

    [Fact]
    public void Dynamic_name_inside_scope_string()
    {
        string text = "function f() {\n  temp.(\"my var\") = 1;\n  temp.bar = 2;\n  this.other = 3;\n  temp.(\"|\n}";
        CompletionResult? result = Complete(text);
        Assert.NotNull(result);
        string[] names = result.Items.Select(item => item.InsertText).ToArray();
        Assert.Contains("my var", names);
        Assert.Contains("bar", names);
        Assert.DoesNotContain("other", names);
        Assert.DoesNotContain("echo", names);

        // What is typed inside the string is the word, spaces included, and a quote in a name is escaped.
        (string typed, int caret) = Split("temp.(\"it's\") = 1;\ntemp.(\"my x\") = 1;\ntemp.('it|");
        CompletionResult escaped = ScriptIntelligence.Complete(Context(typed), caret, CompletionTrigger.UserRequested)!;
        Assert.Equal(caret - 2, escaped.ReplaceStart);
        Assert.Equal(["it\\'s"], escaped.Items.Select(item => item.InsertText).ToArray());
        Assert.Equal(["my x"], Names("temp.(\"it's\") = 1;\ntemp.(\"my x\") = 1;\ntemp.(\"my |"));
    }

    [Fact]
    public void Unfinished_code_still_completes()
    {
        Assert.Contains("account", Names("function onCreated() {\n  temp.v = findplayer(\"x\");\n  temp.v.|"));
        Assert.Contains("account", Names("player.|"));
        Assert.Contains("count", Names("function f() {\n  temp.count = \"abc\n  temp.co|"));
        Assert.Contains("echo", Names("function f() { if (a == ) { @ ech|"));
        Assert.Contains("length", Names("function f() { temp.s = \"abc\"; temp.s.|"));

        string[] broken =
        [
            "", "@", "player.", "temp.(", "temp.(\"", "Util::", "::", "new ", "function ", "with (", "with (findplayer(\"x\")) {",
            "new GuiWindowCtrl(\"a\") {", "/*", "//", "\"", "'", "join(\"", "import ", "enum {", "x = {1, 2}.", "(\"abc\").", "\\",
            "this.", "thiso.", "temp.v = new GuiWindowCtrl(\"a\"); temp.v.", "a..b", "1.", ".5", "\"abc\\", "}{)(][",
        ];
        var classes = new FakeClassSource().Add("Util", "public function a() { }").Locked("Locked");
        foreach (string text in broken)
        {
            for (int caret = -1; caret <= text.Length + 1; caret++)
            {
                CompletionResult? result = ScriptIntelligence.Complete(Context(text, classes), caret, CompletionTrigger.UserRequested);
                if (result is null)
                {
                    continue;
                }

                Assert.InRange(result.ReplaceStart, 0, text.Length);
                Assert.InRange(result.ReplaceStart + result.ReplaceLength, 0, text.Length);
                Assert.True(result.Items.Count <= ScriptIntelligence.MaximumProposals);
            }
        }
    }

    [Fact]
    public void Crlf_and_unicode_ranges_are_valid()
    {
        string text = "function f(é😀) {\r\n\ttemp.naïve😀x = 1;\r\n\ttemp.na\r\n\tplayer.ac\r\n\t\"😀\".\r\n}\r\n";
        IntelligenceContext context = Context(text);
        for (int caret = 0; caret <= text.Length; caret++)
        {
            // The editor never puts the caret inside a surrogate pair.
            CompletionResult? result = caret > 0 && caret < text.Length && char.IsLowSurrogate(text[caret])
                ? null
                : ScriptIntelligence.Complete(context, caret, CompletionTrigger.UserRequested);
            if (result is null)
            {
                continue;
            }

            Assert.InRange(result.ReplaceStart, 0, caret);
            Assert.Equal(caret, result.ReplaceStart + result.ReplaceLength);
            Assert.False(result.ReplaceStart > 0 && result.ReplaceStart < text.Length && char.IsLowSurrogate(text[result.ReplaceStart]), "the range splits a surrogate pair");
        }

        int afterNa = text.IndexOf("temp.na\r", StringComparison.Ordinal) + "temp.na".Length;
        CompletionResult local = ScriptIntelligence.Complete(context, afterNa, CompletionTrigger.UserRequested)!;
        Assert.Equal("na", local.Prefix);
        Assert.Equal(afterNa - 2, local.ReplaceStart);
        Assert.Contains(local.Items, item => item.InsertText == "naïve😀x");

        int afterAc = text.IndexOf("player.ac", StringComparison.Ordinal) + "player.ac".Length;
        Assert.Equal("account", ScriptIntelligence.Complete(context, afterAc, CompletionTrigger.UserRequested)!.Items[0].InsertText);
    }

    [Fact]
    public void Unsafe_class_names_are_never_asked()
    {
        var classes = new FakeClassSource().Add("Util", "public function helperA() { }");
        Complete("join(\"../x\");\njoin(\"a/b\");\njoin(\"Util\");\nfunction f() {\n  hel|\n}", classes);
        Complete("function f() {\n  temp.o.join(\"C:y\");\n  temp.o.join(\"a\\\\b\");\n  temp.o.|\n}", classes);
        Assert.Contains("helperA", Names("join(\"../x\");\njoin(\"Util\");\nfunction f() {\n  hel|\n}", classes));
        Assert.DoesNotContain(classes.Asked, name => !ClassNames.IsSafe(name));
        Assert.Contains("Util", classes.Asked);
    }

    [Fact]
    public void Throwing_context_falls_back_to_old_engine()
    {
        // Changed (follow-up of the final review): after "new" no class is asked any more, so the source is reached through the
        // weapon a finder returns.
        string text = "function onCreated() {\n  findweapon(\"Bow\").";
        var engine = new CompletionEngine(Api);
        CompletionResult old = engine.Propose(text, text.Length, null);
        var context = new IntelligenceContext(ScriptModel.Build(text), Api, new ThrowingSource(), NoGameNames.Instance);
        CompletionResult result = engine.Propose(text, text.Length, null, CompletionTrigger.UserRequested, context);
        Assert.Equal(old.Items.Select(item => item.Label), result.Items.Select(item => item.Label));
        Assert.Equal(old.ReplaceStart, result.ReplaceStart);

        // Where the source is only walked, its failure contributes nothing and the rest is offered.
        string joined = "join(\"Helper\");\nfunction onCreated() {\n  ech";
        var walked = new IntelligenceContext(ScriptModel.Build(joined), Api, new ThrowingSource(), NoGameNames.Instance);
        Assert.Contains(ScriptIntelligence.Complete(walked, joined.Length, CompletionTrigger.UserRequested)!.Items, item => item.InsertText == "echo");
    }

    [Fact]
    public void Engine_uses_the_context_and_its_larger_limit()
    {
        var text = new StringBuilder("function f() {\n");
        for (int index = 0; index < 400; index++)
        {
            text.Append("  temp.v").Append(index).Append(" = 1;\n");
        }

        text.Append("  temp.");
        string source = text.ToString();
        var engine = new CompletionEngine(Api);
        CompletionResult result = engine.Propose(source, source.Length, null, CompletionTrigger.UserRequested, Context(source));
        Assert.Equal(ScriptIntelligence.MaximumProposals, result.Items.Count);
        Assert.All(result.Items, item => Assert.Equal(CompletionItemKind.Variable, item.Kind));

        // A model built from an older text is not used at offsets of the new one: the engine reads the text it is given.
        string older = "function f() { }";
        CompletionResult stale = engine.Propose(source, source.Length, null, CompletionTrigger.UserRequested, Context(older));
        Assert.Equal(ScriptIntelligence.MaximumProposals, stale.Items.Count);

        // Without a context, the old engine and its limit.
        Assert.True(engine.Propose(source, source.Length, null).Items.Count <= CompletionEngine.MaximumProposals);

        // While typing, a one-letter word offers nothing, as before.
        Assert.Empty(engine.Propose("e", 1, null, CompletionTrigger.Interactive, Context("e")).Items);
        Assert.NotEmpty(engine.Propose("ec", 2, null, CompletionTrigger.Interactive, Context("ec")).Items);
    }

    [Fact]
    public void Cancellation_throws_OperationCanceledException()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            ScriptIntelligence.Complete(Context("function f() { | }".Replace("|", string.Empty, StringComparison.Ordinal)), 15, CompletionTrigger.UserRequested, cancelled.Token));
    }
}
