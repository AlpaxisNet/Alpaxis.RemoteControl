using RemoteControl.Scripting.Intelligence;
using RemoteControl.Scripting.Semantics;

namespace RemoteControl.Scripting.Tests;

public sealed class ContextHoverTests
{
    // Classes and weapons by name, read from their texts the way the editor reads any script; a name listed as locked is in the
    // class list but its text never comes (no rights); a name listed as loading is asked for but has not arrived; a name listed
    // as empty answers Readable without a summary (against the contract). The list can be said not to be loaded yet. Every name
    // asked is recorded, and an unsafe name answers Unreadable, as a real source that refuses it might.
    private sealed class FakeClassSource(bool listLoaded = true) : IClassSource
    {
        private readonly Dictionary<string, ClassSummary> _classes = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ClassSummary> _weapons = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _locked = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _loading = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _empty = new(StringComparer.OrdinalIgnoreCase);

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

        public FakeClassSource Locked(string name)
        {
            _locked.Add(name);
            return this;
        }

        public FakeClassSource Loading(string name)
        {
            _loading.Add(name);
            return this;
        }

        public FakeClassSource Empty(string name)
        {
            _empty.Add(name);
            return this;
        }

        public ClassLookup FindClass(string name) => Find(_classes, name);

        public ClassLookup FindWeapon(string name) => Find(_weapons, name);

        public ClassLookup FindNpc(string name) => Find(_weapons, name);

        private ClassLookup Find(Dictionary<string, ClassSummary> scripts, string name)
        {
            Asked.Add(name);
            if (_loading.Contains(name))
            {
                return new ClassLookup(ClassState.Loading, name, null);
            }

            if (_empty.Contains(name))
            {
                return new ClassLookup(ClassState.Readable, name, null);
            }

            if (scripts.TryGetValue(name, out ClassSummary? summary))
            {
                return new ClassLookup(ClassState.Readable, summary.Name, summary);
            }

            if (name.Contains("..", StringComparison.Ordinal) || name.IndexOfAny([':', '/', '\\']) >= 0 || name.Any(char.IsControl))
            {
                return new ClassLookup(ClassState.Unreadable, name, null);
            }

            ClassState state = _locked.Contains(name) ? ClassState.Unreadable : listLoaded ? ClassState.Missing : ClassState.Unreadable;
            string exact = _locked.FirstOrDefault(locked => locked.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? name;
            return new ClassLookup(state, exact, null);
        }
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

    private static readonly ApiDefinitionSet Api = ApiDefinitionSet.Create(
    [
        new ApiDefinition("echo", "function", ["text"], scope: "server", description: "Writes to the RC chat."),
        new ApiDefinition("setTimer", "function", ["seconds"], "void", "script", "Starts the timer."),
        new ApiDefinition("GuiWindowCtrl.canClose", "property", scope: "client", description: "Whether the window has a close button."),
        new ApiDefinition("helper", "function", ["fromApi"], scope: "script", description: "The API's helper."),
    ]);

    private static IntelligenceContext Context(string text, IClassSource? classes = null) =>
        new(ScriptModel.Build(text), Api, classes ?? NoClassSource.Instance, NoGameNames.Instance);

    // The text without its marker, and the offset of the character the marker stands before (the one under the pointer).
    private static (string Text, int Offset) Split(string textWithMarker)
    {
        int offset = textWithMarker.IndexOf('|', StringComparison.Ordinal);
        Assert.True(offset >= 0, "the text needs a marker");
        return (textWithMarker.Remove(offset, 1), offset);
    }

    private static HoverContent? Hover(string textWithMarker, IClassSource? classes = null)
    {
        (string text, int offset) = Split(textWithMarker);
        return ScriptIntelligence.Hover(Context(text, classes), offset);
    }

    private static string Text(string textWithMarker, IClassSource? classes = null)
    {
        HoverContent? hover = Hover(textWithMarker, classes);
        Assert.NotNull(hover);
        return hover.ToPlainText();
    }

    private const string Documented =
        "/**\n * Gives gold to the player.\n * @param {number} amount How much gold.\n * @return {bool} whether it was given\n */\n"
        + "public function giveGold(amount) {\n  return amount > 0;\n}\n";

    [Fact]
    public void Hover_on_script_function_shows_signature_and_jsdoc()
    {
        HoverContent? hover = Hover(Documented + "function onCreated() {\n  give|Gold(5);\n}");
        Assert.NotNull(hover);
        Assert.Equal(new HoverBlock("giveGold(amount)", true), hover.Blocks[0]);
        string text = hover.ToPlainText();
        Assert.Contains("Server side", text, StringComparison.Ordinal);
        Assert.Contains("Public", text, StringComparison.Ordinal);
        Assert.Contains("In this script", text, StringComparison.Ordinal);
        Assert.Contains("Gives gold to the player.", text, StringComparison.Ordinal);
        Assert.Contains("amount (number): How much gold.", text, StringComparison.Ordinal);
        Assert.Contains("Returns (bool): whether it was given", text, StringComparison.Ordinal);
        Assert.Equal("giveGold", hover.Definition?.Name);

        // The range is the word under the pointer.
        (string source, int offset) = Split(Documented + "function onCreated() {\n  give|Gold(5);\n}");
        Assert.Equal(source.IndexOf("giveGold(5)", StringComparison.Ordinal), hover.WordStart);
        Assert.Equal("giveGold".Length, hover.WordLength);
        Assert.InRange(offset, hover.WordStart, hover.WordStart + hover.WordLength);

        // On the name where it is declared, and without case.
        Assert.StartsWith("giveGold(amount)", Text(Documented.Replace("function giveGold", "function |giveGold", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.StartsWith("giveGold(amount)", Text(Documented + "function onCreated() { GIVE|GOLD(1); }"), StringComparison.Ordinal);

        // A function of the script wins over an API entry of the same name; the client part has its own functions.
        Assert.Contains("In this script", Text("function helper(mine) {}\nfunction onCreated() { hel|per(1); }"), StringComparison.Ordinal);
        string client = Text("//#CLIENTSIDE\nfunction onDraw() {}\nfunction onCreated() { onD|raw(); }");
        Assert.Contains("Client side", client, StringComparison.Ordinal);
        Assert.DoesNotContain("Public", client, StringComparison.Ordinal);
    }

    [Fact]
    public void Hover_on_joined_class_function()
    {
        var classes = new FakeClassSource()
            .Add("Utils", "/** Says hello. @param who the name */\npublic function hello(who) { }\nfunction secret() { }\npublic function Utils(size) { }")
            .Weapon("Bow", "/** Shoots. */\npublic function fire(power) { }");

        HoverContent? joined = Hover("function onCreated() {\n  join(\"Utils\");\n  hel|lo(\"a\");\n}", classes);
        Assert.NotNull(joined);
        Assert.Equal(new HoverBlock("hello(who)", true), joined.Blocks[0]);
        string text = joined.ToPlainText();
        Assert.Contains("From class Utils", text, StringComparison.Ordinal);
        Assert.Contains("Says hello.", text, StringComparison.Ordinal);
        Assert.Contains("who: the name", text, StringComparison.Ordinal);

        // A join brings every function, an import the public ones only.
        Assert.Contains("From class Utils", Text("join(\"utils\");\nfunction onCreated() { sec|ret(); }", classes), StringComparison.Ordinal);
        Assert.Null(Hover("import Utils;\nfunction onCreated() { sec|ret(); }", classes));
        Assert.Contains("From class Utils", Text("import Utils;\nfunction onCreated() { hel|lo(); }", classes), StringComparison.Ordinal);

        // Class::function, the object of a class, the constructor and a function of a weapon a finder returned.
        Assert.Contains("Says hello.", Text("function onCreated() { Utils::hel|lo(); }", classes), StringComparison.Ordinal);
        Assert.Contains("Says hello.", Text("import Utils;\nfunction onCreated() { temp.u = new Utils(1); temp.u.hel|lo(); }", classes), StringComparison.Ordinal);
        // The server's "new Type(" of a type an import brings calls the public function of the type's name in the imported class:
        // that function is the constructor. Without the import, the name after "new" shows what is known of the class.
        string constructor = Text("import Utils;\nfunction onCreated() { temp.u = new Ut|ils(1); }", classes);
        Assert.StartsWith("Utils(size)", constructor, StringComparison.Ordinal);
        Assert.Contains("Constructor from import Utils", constructor, StringComparison.Ordinal);
        Assert.StartsWith("class Utils", Text("function onCreated() { temp.u = new Ut|ils(1); }", classes), StringComparison.Ordinal);
        string weapon = Text("function onCreated() { findweapon(\"Bow\").fi|re(3); }", classes);
        Assert.StartsWith("fire(power)", weapon, StringComparison.Ordinal);
        Assert.Contains("From weapon Bow", weapon, StringComparison.Ordinal);
        Assert.Contains("Shoots.", weapon, StringComparison.Ordinal);

        // The name of a readable class shows what it offers.
        string named = Text("import Ut|ils;", classes);
        Assert.Contains("Utils", named, StringComparison.Ordinal);
        Assert.Contains("hello", named, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", named, StringComparison.Ordinal);
    }

    [Fact]
    public void Hover_on_member_shows_type()
    {
        HoverContent? player = Hover("function onCreated() {\n  temp.pl = findplayer(\"Bob\");\n  temp.p|l.chat = \"hi\";\n}");
        Assert.NotNull(player);
        Assert.Equal(new HoverBlock("temp.pl", true), player.Blocks[0]);
        Assert.Contains("Type: player", player.ToPlainText(), StringComparison.Ordinal);

        string value = Text("function onCreated() {\n  this.title = \"Shop\";\n  echo(this.tit|le);\n}");
        Assert.Contains("this.title", value, StringComparison.Ordinal);
        Assert.Contains("Type: string", value, StringComparison.Ordinal);
        Assert.Contains("\"Shop\"", value, StringComparison.Ordinal);

        // A member of a Gui control says what it is instead of the tables' common sentence.
        string gui = Text("//#CLIENTSIDE\nfunction onCreated() {\n  temp.w = new GuiWindowCtrl(\"W\");\n  temp.w.wid|th = 5;\n}");
        Assert.StartsWith("width", gui, StringComparison.Ordinal);
        Assert.Contains("GuiWindowCtrl", gui, StringComparison.Ordinal);
        Assert.Contains("every Gui control", gui, StringComparison.Ordinal);
        Assert.DoesNotContain("A property common to the Gui controls.", gui, StringComparison.Ordinal);
        string profile = Text("//#CLIENTSIDE\nfunction onCreated() {\n  temp.w = new GuiWindowCtrl(\"W\");\n  temp.w.pro|file.opaque = true;\n}");
        Assert.Contains("Type: GuiControlProfile", profile, StringComparison.Ordinal);
        string method = Text("//#CLIENTSIDE\nnew GuiWindowCtrl(\"W\") {\n  this.bring|ToFront();\n}");
        Assert.StartsWith("bringToFront()", method, StringComparison.Ordinal);
        Assert.Contains("Method of GuiWindowCtrl", method, StringComparison.Ordinal);
        string bare = Text("//#CLIENTSIDE\nnew GuiWindowCtrl(\"W\") {\n  wid|th = 5;\n}");
        Assert.Contains("Property of GuiWindowCtrl", bare, StringComparison.Ordinal);
        Assert.Contains("Whether the window has a close button.", Text("//#CLIENTSIDE\nnew GuiWindowCtrl(\"W\") {\n  canCl|ose = true;\n}"), StringComparison.Ordinal);
    }

    [Fact]
    public void Hover_on_parameter()
    {
        string documented = Text(Documented.Replace("return amount > 0", "return am|ount > 0", StringComparison.Ordinal));
        Assert.StartsWith("amount", documented, StringComparison.Ordinal);
        Assert.Contains("Parameter of giveGold", documented, StringComparison.Ordinal);
        Assert.Contains("Type: number", documented, StringComparison.Ordinal);
        Assert.Contains("How much gold.", documented, StringComparison.Ordinal);

        // Without documentation, the type comes from the calls of the script.
        string called = Text("function greet(who) {\n  w|ho.chat = \"hi\";\n}\nfunction onCreated() {\n  greet(findplayer(\"Bob\"));\n}");
        Assert.Contains("Parameter of greet", called, StringComparison.Ordinal);
        Assert.Contains("Type: player", called, StringComparison.Ordinal);

        // A parameter hides a function of the same name.
        Assert.Contains("Parameter of f", Text("function echo2() {}\nfunction f(echo2) {\n  return ec|ho2;\n}"), StringComparison.Ordinal);
    }

    [Fact]
    public void Hover_on_enum_member()
    {
        const string script = "enum Colors {\n  Red = 1,\n  Green\n}\nenum {\n  Small,\n  Large = 9\n}\n";
        string member = Text(script + "function onCreated() { temp.c = Colors.R|ed; }");
        Assert.StartsWith("Red = 1", member, StringComparison.Ordinal);
        Assert.Contains("Member of enum Colors", member, StringComparison.Ordinal);

        string named = Text(script + "function onCreated() { temp.c = Col|ors.Green; }");
        Assert.StartsWith("enum Colors", named, StringComparison.Ordinal);
        Assert.Contains("Red, Green", named, StringComparison.Ordinal);

        string bare = Text(script + "function onCreated() { temp.c = Lar|ge; }");
        Assert.StartsWith("Large = 9", bare, StringComparison.Ordinal);
        Assert.Contains("Member of enum", bare, StringComparison.Ordinal);

        // An enum of an imported class.
        var classes = new FakeClassSource().Add("Palette", "enum Shade { Dark, Light }");
        Assert.Contains("Member of enum Shade", Text("import Palette;\nfunction onCreated() { temp.s = Shade.Li|ght; }", classes), StringComparison.Ordinal);
    }

    [Fact]
    public void Hover_on_unreadable_class_says_so()
    {
        var classes = new FakeClassSource().Locked("Secret");
        const string expected = "Class Secret exists, but its script cannot be read.";
        foreach (string text in new[]
        {
            "import Sec|ret;",
            "join(\"Sec|ret\");",
            "function onCreated() { this.join(\"Sec|ret\"); }",
            "function onCreated() { Sec|ret::run(); }",
            "function onCreated() { temp.s = new Sec|ret(); }",
            "import sec|ret;",
        })
        {
            HoverContent? hover = Hover(text, classes);
            Assert.NotNull(hover);
            Assert.Equal(expected, hover.ToPlainText());
        }

        // Nothing is claimed about what is inside: no hover from this layer on its functions.
        Assert.Null(Hover("function onCreated() { Secret::r|un(); }", classes));
        Assert.Null(Hover("import Secret;\nfunction onCreated() { r|un(); }", classes));
        Assert.Null(Hover("function onCreated() { temp.s = new Secret(); temp.s.r|un(); }", classes));

        // The join's range is the whole name inside the quotes.
        (string source, int offset) = Split("join(\"My Se|cret\");");
        HoverContent? spaced = ScriptIntelligence.Hover(Context(source, new FakeClassSource().Locked("My Secret")), offset);
        Assert.NotNull(spaced);
        Assert.Equal(source.IndexOf("My Secret", StringComparison.Ordinal), spaced.WordStart);
        Assert.Equal("My Secret".Length, spaced.WordLength);
        Assert.Equal("Class My Secret exists, but its script cannot be read.", spaced.ToPlainText());
    }

    [Fact]
    public void Hover_on_missing_class_says_so()
    {
        var classes = new FakeClassSource();
        Assert.Equal("No class named Nope.", Text("import No|pe;", classes));
        Assert.Equal("No class named Nope.", Text("join(\"No|pe\");", classes));
        Assert.Equal("No class named Nope.", Text("function onCreated() { No|pe::f(); }", classes));

        // Until the list is loaded, and without a session, nothing is claimed either way.
        Assert.Null(Hover("import No|pe;", new FakeClassSource(listLoaded: false)));
        Assert.Null(Hover("import No|pe;"));
        Assert.Null(Hover("join(\"No|pe\");"));
    }

    private const string OrmClass =
        "/**\n * Opens the tables of a database.\n * @param {string} dbName the database\n */\npublic function ORM(dbName) {\n  this.dbName = dbName;\n  return this;\n}\n"
        + "/** Adds an entity. */\npublic function registerEntity(entity) { }\nfunction hidden() { }\n";

    private const string EntityClass = "public function Entity(tableName) { return this; }\npublic function field(name, type) { return this; }\n";

    private const string Imports = "import class_gsorm.orm;\nimport class_gsorm.entity;\n";

    private static FakeClassSource Orm() => new FakeClassSource().Add("class_gsorm.orm", OrmClass).Add("class_gsorm.entity", EntityClass);

    [Fact]
    public void Hover_on_the_type_of_an_import_shows_its_constructor()
    {
        string orm = Text(Imports + "function onCreated() { this.ORM = new O|RM(\"players\"); }", Orm());
        Assert.StartsWith("ORM(dbName)", orm, StringComparison.Ordinal);
        Assert.Contains("Constructor from import class_gsorm.orm", orm, StringComparison.Ordinal);
        Assert.Contains("Opens the tables of a database.", orm, StringComparison.Ordinal);
        Assert.Contains("dbName (string): the database", orm, StringComparison.Ordinal);
        Assert.DoesNotContain("No class named", orm, StringComparison.Ordinal);
        Assert.Equal("ORM", Hover(Imports + "function onCreated() { this.ORM = new O|RM(\"players\"); }", Orm())?.Definition?.Name);

        // Any case, as the server compares the type; the second import brings its own type.
        Assert.StartsWith("ORM(dbName)", Text(Imports + "function onCreated() { temp.o = new o|rm(\"x\"); }", Orm()), StringComparison.Ordinal);
        Assert.StartsWith("Entity(tableName)", Text(Imports + "function onCreated() { temp.o = new Ent|ity(\"t\"); }", Orm()), StringComparison.Ordinal);

        // The class path of the import still names the class.
        Assert.StartsWith("class class_gsorm.orm", Text("import class_gsorm.o|rm;\nfunction onCreated() { }", Orm()), StringComparison.Ordinal);
    }

    [Fact]
    public void Hover_on_the_type_of_an_import_claims_nothing_it_cannot_read()
    {
        // The class cannot be read, is still loading, is not in the list, or the list is not loaded: nothing is claimed.
        foreach (FakeClassSource classes in new[]
        {
            new FakeClassSource().Locked("class_gsorm.orm"),
            new FakeClassSource().Loading("class_gsorm.orm"),
            new FakeClassSource().Empty("class_gsorm.orm"),
            new FakeClassSource(),
            new FakeClassSource(listLoaded: false).Add("class_gsorm.orm", OrmClass),
        })
        {
            Assert.Null(Hover(Imports + "function onCreated() { this.ORM = new O|RM(\"players\"); }", classes));
        }

        Assert.Null(Hover(Imports + "function onCreated() { this.ORM = new O|RM(\"players\"); }"));

        // A readable class without a public function of the type's name: no constructor is claimed.
        var hidden = new FakeClassSource().Add("class_gsorm.orm", "function ORM(dbName) { return this; }\npublic function other() { }");
        Assert.Null(Hover(Imports + "function onCreated() { this.ORM = new O|RM(\"players\"); }", hidden));

        // A "new Name(" that no import brings and no table knows never says that a class is missing.
        Assert.Null(Hover("function onCreated() { temp.o = new No|pe(); }", new FakeClassSource()));
        Assert.Null(Hover("function onCreated() { this.ORM = new O|RM(\"players\"); }", Orm()));
    }

    [Fact]
    public void Hover_on_a_member_of_the_object_of_an_imported_constructor()
    {
        string member = Text(Imports + "function onCreated() {\n  this.ORM = new ORM(\"players\");\n  this.ORM.regis|terEntity(1);\n}", Orm());
        Assert.StartsWith("registerEntity(entity)", member, StringComparison.Ordinal);
        Assert.Contains("From class class_gsorm.orm", member, StringComparison.Ordinal);
        Assert.Contains("Adds an entity.", member, StringComparison.Ordinal);

        string field = Text(Imports + "function onCreated() {\n  temp.o = new Entity(\"t\");\n  temp.o.fi|eld(\"a\", \"b\");\n}", Orm());
        Assert.StartsWith("field(name, type)", field, StringComparison.Ordinal);

        // A function that is not public is not reached from outside the object; an unreadable class gives nothing.
        Assert.Null(Hover(Imports + "function onCreated() {\n  this.ORM = new ORM(\"players\");\n  this.ORM.hid|den();\n}", Orm()));
        Assert.Null(Hover(Imports + "function onCreated() {\n  this.ORM = new ORM(\"players\");\n  this.ORM.regis|terEntity(1);\n}", new FakeClassSource().Locked("class_gsorm.orm")));
    }

    // A source that answers every name with a defaulted lookup, against its own contract.
    private sealed class DefaultSource : IClassSource
    {
        public bool IsListLoaded => true;

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public ClassLookup FindClass(string name) => default;

        public ClassLookup FindWeapon(string name) => default;

        public ClassLookup FindNpc(string name) => default;
    }

    [Fact]
    public void A_default_lookup_or_a_built_name_makes_no_missing_claim()
    {
        // A defaulted lookup reads as Missing but is no answer: nothing is claimed.
        var defaults = new DefaultSource();
        foreach (string text in (string[]) ["import No|pe;", "join(\"No|pe\");", "function onCreated() { No|pe::f(); }", "new No|pe();"])
        {
            Assert.DoesNotContain("No class named", Hover(text, defaults)?.ToPlainText() ?? string.Empty, StringComparison.Ordinal);
        }

        // A name built from parts is not a class the script names.
        var classes = new FakeClassSource().Add("Utils", "public function hello() {}");
        foreach (string text in (string[]) ["this.join(\"U|t\" @ \"ils\");", "join(\"base|_\" @ this.kind);", "join(\"a|\" @ \"b\");"])
        {
            Assert.Null(Hover(text, classes));
        }

        Assert.DoesNotContain("Ut", classes.Asked);
        Assert.DoesNotContain("base_", classes.Asked);
    }

    [Fact]
    public void Hover_in_comment_is_null()
    {
        Assert.Null(Hover(Documented + "// give|Gold here"));
        Assert.Null(Hover(Documented + "/* give|Gold */"));
        Assert.Null(Hover(Documented + "function onCreated() { echo(\"give|Gold\"); }"));
        Assert.Null(Hover("// ec|ho"));

        // Through the old entry point, a context also keeps the API's text out of comments and strings.
        (string text, int offset) = Split("// ec|ho");
        Assert.NotNull(HoverInfo.At(text, offset, null, Api));
        Assert.Null(HoverInfo.At(text, offset, null, Api, null, Context(text)));
    }

    [Fact]
    public void Hover_on_server_member_shows_help()
    {
        string destroy = Text("function onCreated() { player.dest|roy(); }");
        Assert.StartsWith("destroy()", destroy, StringComparison.Ordinal);
        Assert.Contains("TServerPlayer", destroy, StringComparison.Ordinal);
        Assert.Contains("deletes the player, only works for players created by script", destroy, StringComparison.Ordinal);

        string account = Text("function onCreated() { temp.a = findplayer(\"x\").acc|ount; }");
        Assert.Contains("Read-only property", account, StringComparison.Ordinal);
        Assert.Contains("Type: string", account, StringComparison.Ordinal);

        Assert.Contains("inherit all functions", Text("function onCreated() { this.jo|in(\"x\"); }"), StringComparison.Ordinal);

        // The client part has another player: the server's tables do not describe it. What the script writes of it is a variable.
        Assert.Null(Hover("//#CLIENTSIDE\nfunction onCreated() { player.dest|roy(); }"));
        string client = Text("//#CLIENTSIDE\nfunction onCreated() { player.acc|ount; }");
        Assert.StartsWith("player.account", client, StringComparison.Ordinal);
        Assert.DoesNotContain("TServerPlayer", client, StringComparison.Ordinal);
        Assert.DoesNotContain("Read-only", client, StringComparison.Ordinal);
    }

    [Fact]
    public void Unsafe_class_names_are_never_asked_or_claimed()
    {
        var classes = new FakeClassSource().Add("Utils", "public function hello() { }");
        foreach (string text in new[]
        {
            "join(\"../x|\");",
            "join(\"C:|x\");",
            "join(\"C:/|x\");",
            "join(\"a/|b\");",
            "join(\"a\\\\|b\");",
            "join(\"a\u0001|b\");",
            "function onCreated() { this.join(\"../sec|ret\"); }",
        })
        {
            Assert.Null(Hover(text, classes));
            (string source, int offset) = Split(text);
            HoverContent? old = HoverInfo.At(source, offset, null, Api);
            Assert.Equal(old?.Blocks, HoverInfo.At(source, offset, null, Api, null, Context(source, classes))?.Blocks);
        }

        // The finder path, the walk of the script's joins and the object of an unsafe class ask nothing either.
        Assert.Null(Hover("function onCreated() { findweapon(\"../Bow\").fi|re(); }", classes));
        Assert.Null(Hover("function onCreated() { findnpc(\"C:x\").fi|re(); }", classes));
        Assert.Null(Hover("join(\"a/b\");\nfunction onCreated() { hel|lo(); }", classes));
        Assert.Null(Hover("function onCreated() { temp.o.join(\"../x\"); temp.o.hel|lo(); }", classes));
        Assert.DoesNotContain(classes.Asked, name => !ClassNames.IsSafe(name));

        // A weapon name in folders is a name of the server, not a path: it is asked.
        var weapons = new FakeClassSource().Weapon("Tools/Bow", "public function fire() { }");
        Assert.Contains("From weapon Tools/Bow", Text("function onCreated() { findweapon(\"Tools/Bow\").fi|re(); }", weapons), StringComparison.Ordinal);
        Assert.Null(Hover("function onCreated() { findweapon(\"/Tools\").fi|re(); }", weapons));

        // A safe name next to them still answers.
        Assert.Contains("hello", Text("join(\"a/b\");\njoin(\"Utils\");\nfunction onCreated() { hel|lo(); }", classes), StringComparison.Ordinal);
        Assert.DoesNotContain(classes.Asked, name => !ClassNames.IsSafe(name));
    }

    [Fact]
    public void Loading_or_summaryless_class_makes_no_claim()
    {
        var classes = new FakeClassSource().Loading("Slow").Empty("Hollow");
        foreach (string name in new[] { "Slow", "Hollow" })
        {
            string half = name[..2] + "|" + name[2..];
            foreach (string text in new[]
            {
                "import " + half + ";",
                "join(\"" + half + "\");",
                "function onCreated() { " + half + "::f(); }",
                "function onCreated() { temp.o = new " + half + "(); }",
                "function onCreated() { " + name + "::f|un(); }",
                "import " + name + ";\nfunction onCreated() { f|un(); }",
            })
            {
                Assert.Null(Hover(text, classes));
            }
        }

        Assert.Contains("Slow", classes.Asked);
        Assert.Contains("Hollow", classes.Asked);
    }

    [Fact]
    public void Unresolved_names_make_no_claim()
    {
        var classes = new FakeClassSource().Locked("Secret");
        Assert.Null(Hover("function onCreated() { unkn|own(); }", classes));
        Assert.Null(Hover("function onCreated() { temp.x = 1; temp.x.wh|at = 2; }", classes));
        Assert.Null(Hover("function onCreated() { foo.ba|r(); }", classes));
        Assert.Null(Hover("function onCreated() { temp.v = 1|23; }", classes));
        Assert.Null(Hover("function onCreated() { temp.v = 1 |+ 2; }", classes));
    }

    [Fact]
    public void Old_hover_is_the_fallback()
    {
        // A word this layer does not know: the old hover answers as it did, diagnostics first.
        (string text, int offset) = Split("function myHelper(a) {}\nfunction onCreated() { set|Timer(1) x }");
        IReadOnlyList<Diagnostic> diagnostics = Gs2Diagnostics.Analyze(text);
        HoverContent? old = HoverInfo.At(text, offset, diagnostics, Api);
        HoverContent? withContext = HoverInfo.At(text, offset, diagnostics, Api, null, Context(text));
        Assert.NotNull(old);
        Assert.Equal(old.Blocks, withContext?.Blocks);

        // A source that throws: the old behaviour, never an exception.
        (string imported, int at) = Split("import Ut|ils;\nfunction onCreated() { setTimer(1); }");
        Assert.Null(ScriptIntelligence.Hover(Context(imported, new ThrowingSource()), at));
        Assert.Equal(HoverInfo.At(imported, at, null, Api)?.Blocks, HoverInfo.At(imported, at, null, Api, null, Context(imported, new ThrowingSource()))?.Blocks);

        // The context's hover comes after the diagnostics at the offset.
        (string broken, int pointer) = Split("function giveGold(a) {}\nfunction onCreated() { give|Gold(1) x }");
        IReadOnlyList<Diagnostic> found = Gs2Diagnostics.Analyze(broken);
        HoverContent? merged = HoverInfo.At(broken, pointer, found.Select(d => d with { Start = 0, Length = broken.Length }).ToList(), Api, null, Context(broken));
        Assert.NotNull(merged);
        Assert.StartsWith("Script analysis", merged.Blocks[0].Text, StringComparison.Ordinal);
        Assert.Contains(merged.Blocks, block => block == new HoverBlock("giveGold(a)", true));

        // A model of another text is not used for this one.
        (string current, int place) = Split("function second(b) {}\nfunction onCreated() { sec|ond(); }");
        HoverContent? stale = HoverInfo.At(current, place, null, Api, null, Context("function first(a) {}"));
        Assert.Equal("second(b)", stale?.Blocks[0].Text);
    }

    [Fact]
    public void Offsets_and_unfinished_code_never_throw()
    {
        string[] texts =
        [
            "", "@", "player.", "temp.(", "temp.(\"", "Util::", "::", "new ", "function ", "with (", "with (findplayer(\"x\")) { acc",
            "new GuiWindowCtrl(\"a\") {", "/*", "//", "\"", "'", "join(\"", "import ", "enum {", "x = {1, 2}.", "(\"abc\").len", "\\",
            "this.", "thiso.", "temp.v = new GuiWindowCtrl(\"a\"); temp.v.", "a..b", "1.", ".5", "\"abc\\", "}{)(][", "join(\"Secret",
            "function f(é😀) {\r\n\ttemp.naïve😀x = 1;\r\n\ttemp.naïve😀x.a\r\n\tplayer.ac\r\n\t\"😀\".\r\n}\r\n",
            "/** doc */ public function a(b) { b. }\r\nimport Secret\r\nSecret::",
        ];
        var classes = new FakeClassSource().Add("Util", "public function a() { }").Locked("Secret");
        foreach (string text in texts)
        {
            IntelligenceContext context = Context(text, classes);
            for (int offset = -1; offset <= text.Length + 1; offset++)
            {
                HoverContent? hover = ScriptIntelligence.Hover(context, offset);
                if (hover is null)
                {
                    continue;
                }

                Assert.InRange(hover.WordStart, 0, text.Length);
                Assert.InRange(hover.WordStart + hover.WordLength, hover.WordStart + 1, text.Length);
                Assert.NotEmpty(hover.Blocks);
            }

            Assert.Null(ScriptIntelligence.Hover(context, text.Length));
        }

        // A surrogate pair is one character of a word, whichever half is pointed at.
        (string unicode, int offset2) = Split("function f() { temp.na𝒜|x = 1; temp.na𝒜x = 2; }");
        foreach (int half in new[] { offset2 - 2, offset2 - 1 })
        {
            HoverContent? pair = ScriptIntelligence.Hover(Context(unicode), half);
            Assert.NotNull(pair);
            Assert.Equal("temp.na𝒜x", pair.Blocks[0].Text);
            Assert.Equal(unicode.IndexOf("na𝒜x", StringComparison.Ordinal), pair.WordStart);
            Assert.Equal("na𝒜x".Length, pair.WordLength);
        }

        // No model, or a text too large to analyse: no opinion.
        Assert.Null(ScriptIntelligence.Hover(null!, 0));
        string large = "function giveGold() {}\n" + new string(' ', EditorLimits.LargeContentBytes);
        Assert.Null(ScriptIntelligence.Hover(Context(large), 10));
    }

    [Fact]
    public void Hover_text_is_bounded()
    {
        // A class from the server with thousands of public functions and a huge comment: the hover stays small.
        string many = string.Concat(Enumerable.Range(0, 3000).Select(index => "public function f" + index + "(a, b, c) { }\n"));
        string huge = "/** " + new string('x', 100_000) + " @param a " + new string('y', 100_000) + " */\npublic function big(a) { }\n";
        var classes = new FakeClassSource().Add("Huge", many + huge);
        string named = Text("import Hu|ge;", classes);
        Assert.True(named.Length <= ScriptIntelligence.MaximumHoverLength, named.Length.ToString());
        string function = Text("import Huge;\nfunction onCreated() { bi|g(1); }", classes);
        Assert.True(function.Length <= ScriptIntelligence.MaximumHoverLength, function.Length.ToString());
        string longParameters = "function wide(" + string.Join(", ", Enumerable.Range(0, 5000).Select(index => "p" + index)) + ") { }\nfunction onCreated() { wi|de(); }";
        Assert.True(Text(longParameters).Length <= ScriptIntelligence.MaximumHoverLength);
    }

    [Fact]
    public void Cancellation_throws_OperationCanceledException()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        (string text, int offset) = Split(Documented + "function onCreated() { give|Gold(1); }");
        Assert.Throws<OperationCanceledException>(() => ScriptIntelligence.Hover(Context(text), offset, cancelled.Token));
    }

    // A source whose list is loaded but cannot say whether a name exists: every class answers unreadable without that knowledge.
    private sealed class UnknownExistenceSource : IClassSource
    {
        public bool IsListLoaded => true;

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public ClassLookup FindClass(string name) => new(ClassState.Unreadable, name, null) { ExistenceUnknown = true };

        public ClassLookup FindWeapon(string name) => new(ClassState.Unreadable, name, null) { ExistenceUnknown = true };

        public ClassLookup FindNpc(string name) => new(ClassState.Unreadable, name, null) { ExistenceUnknown = true };
    }

    [Fact]
    public void Hover_claims_existence_only_for_a_listed_class()
    {
        // A name the list does not hold (or a source that failed) is unreadable without proof that the class exists.
        foreach (string text in new[] { "import Nowh|ere;", "join(\"Nowh|ere\");", "function onCreated() { Nowh|ere::run(); }" })
        {
            HoverContent? hover = Hover(text, new UnknownExistenceSource());
            Assert.NotNull(hover);
            Assert.Equal("The script of class Nowhere cannot be read.", hover.ToPlainText());
            Assert.DoesNotContain("exists", hover.ToPlainText(), StringComparison.Ordinal);
        }

        Assert.False(default(ClassLookup).ExistenceUnknown);
        Assert.False(new ClassLookup(ClassState.Unreadable, "X", null).ExistenceUnknown);
    }
}
