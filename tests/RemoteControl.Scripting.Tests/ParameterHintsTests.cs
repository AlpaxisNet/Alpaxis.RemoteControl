using System.Diagnostics;
using System.Text;
using RemoteControl.Scripting.Intelligence;
using RemoteControl.Scripting.Semantics;

namespace RemoteControl.Scripting.Tests;

public sealed class ParameterHintsTests
{
    // Classes by name, read from their texts the way the editor reads any script; a name listed as locked is in the class list
    // but its text never comes (no rights). Every name asked is recorded.
    private sealed class FakeClassSource(bool listLoaded = true) : IClassSource
    {
        private readonly Dictionary<string, ClassSummary> _classes = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _locked = new(StringComparer.OrdinalIgnoreCase);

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

            ClassState state = _locked.Contains(name) || !listLoaded ? ClassState.Unreadable : ClassState.Missing;
            return new ClassLookup(state, name, null);
        }

        public ClassLookup FindWeapon(string name) => FindClass(name);

        public ClassLookup FindNpc(string name) => FindClass(name);
    }

    private static readonly ApiDefinitionSet Api = ApiDefinitionSet.Create(
    [
        new ApiDefinition("echo", "function", ["text"], scope: "server", description: "Writes to the RC chat."),
        new ApiDefinition("putnpc2", "function", ["x", "y", "script"], scope: "server", description: "Creates an NPC."),
    ]);

    private static IntelligenceContext Context(string text, IClassSource? classes = null) =>
        new(ScriptModel.Build(text), Api, classes ?? NoClassSource.Instance, NoGameNames.Instance);

    private static IReadOnlyList<ParameterHint> Hints(string text, IClassSource? classes = null) =>
        ParameterHints.Compute(Context(text, classes));

    // The hints as "text@argument", where argument is the text from the hint's offset up to the next comma, parenthesis or space.
    private static List<string> Shown(string text, IClassSource? classes = null) =>
        Hints(text, classes).Select(hint => hint.Text + "@" + ArgumentAt(text, hint.Offset)).ToList();

    private static string ArgumentAt(string text, int offset)
    {
        int end = offset;
        while (end < text.Length && text[end] is not (',' or ')' or ' ' or ';' or '\n'))
        {
            end++;
        }

        return text.Substring(offset, end - offset);
    }

    private const string Wrap = "function onCreated() {\n  ";

    [Fact]
    public void Hints_for_script_function_arguments()
    {
        const string text = "function f(a, b){} f(1, x);";
        IReadOnlyList<ParameterHint> hints = Hints(text);
        Assert.Equal([new ParameterHint(text.IndexOf('1'), "a:"), new ParameterHint(text.LastIndexOf('x'), "b:")], hints);

        // The offset is the first character of the argument that is not a space, on any line; a comment before it is skipped.
        Assert.Equal(["a:@1", "b:@x"], Shown("function f(a, b){} f(  1,\n     x);"));
        Assert.Equal(["a:@1", "b:@x"], Shown("function f(a, b){} f(/* first */ 1, // second\n x);"));
        Assert.Equal(["a:@1", "b:@\"x"], Shown("function f(a, b){} f(1, \"x,y\");"));

        // The declaration is not a call, and nested calls are hinted by their own function.
        Assert.Empty(Hints("function f(x, y) { }"));
        Assert.Equal(["a:@g(1", "c:@1", "b:@2"], Shown("function f(a, b){} function g(c){} f(g(1), 2);"));
        Assert.Equal(["a:@[1", "b:@{3"], Shown("function f(a, b){} f([1, 2], {3, 4});"));
    }

    [Fact]
    public void Hints_for_server_member()
    {
        // Updated in Task 18 (ruling of the review): the server's tables name their parameters by type (str, float), and a type
        // word is not a name, so a member of the tables shows none of them. The member is still resolved: its variadic "params"
        // is shown (Variadic_parameter), and Type_words_are_names_only_in_script_functions covers the rule.
        string text = Wrap + "findplayer(\"x\").setlevel2(\"start.nw\", 30, 30);\n}";
        Assert.Empty(Shown(text));

        // An object whose type the script gives, and "this".
        Assert.Empty(Shown(Wrap + "temp.p = findplayer(\"x\");\n  temp.p.setlevel2(\"a\", 1, 2);\n}"));
        Assert.Equal(["params:@a"], Shown(Wrap + "temp.p = findplayer(\"x\");\n  temp.p.scheduleevent(1, \"onWake\", a);\n}"));

        // The client side has no object of the server: nothing is claimed there.
        Assert.Empty(Hints("//#CLIENTSIDE\nfunction onCreated() {\n  player.setlevel2(\"a\", 1, 2);\n}"));
    }

    [Fact]
    public void Hints_for_class_function()
    {
        var classes = new FakeClassSource().Add("Utils",
            "public function formatPrice(amount, symbol) { }\nprivate function hidden(a) { }\npublic function Utils(first, second) { }\n");

        Assert.Equal(["amount:@5", "symbol:@\"$\""], Shown("import Utils;\nfunction onCreated() {\n  formatPrice(5, \"$\");\n}", classes));
        Assert.Equal(["amount:@5", "symbol:@\"$\""], Shown("function onCreated() {\n  Utils::formatPrice(5, \"$\");\n}", classes));
        Assert.Equal(["amount:@5", "symbol:@\"$\""], Shown("join(\"Utils\");\nfunction onCreated() {\n  formatPrice(5, \"$\");\n}", classes));

        // A private function is not brought by an import.
        Assert.Empty(Hints("import Utils;\nfunction onCreated() {\n  hidden(5);\n}", classes));
    }

    [Fact]
    public void Method_of_a_typed_receiver_from_new_in_the_same_script()
    {
        var classes = new FakeClassSource().Add("Utils",
            "public function formatPrice(amount, symbol) { }\npublic function Utils(first, second) { }\n");
        List<string> shown = Shown("function onCreated() {\n  temp.o = new Utils(1, 2);\n  temp.o.formatPrice(5, \"$\");\n}", classes);

        // Corrected (follow-up of the final review): "new Utils(" calls no function of the class (the server's "new" never makes
        // an object of a class), so its arguments get no names; the method of the object still does.
        Assert.Equal(["amount:@5", "symbol:@\"$\""], shown);

        // With the import the server calls the class's public function of the type's name: the constructor's parameters show.
        List<string> imported = Shown("import Utils;\nfunction onCreated() {\n  temp.o = new Utils(1, 2);\n  temp.o.formatPrice(5, \"$\");\n}", classes);
        Assert.Equal(["first:@1", "second:@2", "amount:@5", "symbol:@\"$\""], imported);
    }

    [Fact]
    public void Constructor_of_an_imported_class_path()
    {
        var classes = new FakeClassSource().Add("class_gsorm.orm", "public function ORM(dbName) { return this; }\n");
        Assert.Equal(["dbName:@\"players\""], Shown("import class_gsorm.orm;\nfunction onCreated() {\n  this.ORM = new ORM(\"players\");\n}", classes));

        // Unreadable, or not imported: nothing is shown.
        Assert.Empty(Hints("import class_gsorm.orm;\nfunction onCreated() {\n  this.ORM = new ORM(\"players\");\n}", new FakeClassSource().Locked("class_gsorm.orm")));
        Assert.Empty(Hints("function onCreated() {\n  this.ORM = new ORM(\"players\");\n}", classes));
    }

    [Fact]
    public void Gui_constructor_argument_names()
    {
        Assert.Equal(["name:@\"Main\""], Shown("//#CLIENTSIDE\nfunction onCreated() {\n  new GuiWindowCtrl(\"Main\") {\n  }\n}"));
        Assert.Equal(["name:@\"Main\""], Shown(Wrap + "temp.w = new GuiWindowCtrl(\"Main\");\n}"));
    }

    [Fact]
    public void Same_name_identifier_gets_no_hint()
    {
        Assert.Empty(Hints("function f(a, b){} f(a, B);"));
        // Corrected (final review, U2): the same-name rule reads the last name of a member argument too, so "temp.a" for "a"
        // gets no hint (as an IDE does).
        Assert.Equal(["b:@b2"], Shown("function f(a, b){} f(temp.a, b2);"));
        Assert.Equal(["b:@x"], Shown("function f(a, b){} f( A , x);"));
    }

    [Fact]
    public void Variadic_parameter()
    {
        string text = Wrap + "this.scheduleevent(1, \"onWake\", a, b, c);\n}";
        // Updated in Task 18: "float" and "str" are type words of the server's tables and are not shown (see above).
        Assert.Equal(["params:@a", "params:@b", "params:@c"], Shown(text));

        // An argument with the name of the variadic parameter has no hint; the others still have one.
        Assert.Equal(["params:@a"], Shown(Wrap + "this.scheduleevent(1, \"onWake\", params, a);\n}"));
    }

    [Fact]
    public void Type_words_are_names_only_in_script_functions()
    {
        // A function of the script, or of a class, may name its parameters str, obj or Float: those are its names, and are shown.
        Assert.Equal(["str:@1", "obj:@2", "Float:@3"], Shown("function f(str, obj, Float){} f(1, 2, 3);"));
        var classes = new FakeClassSource().Add("Utils", "public function pad(obj, array) { }\n");
        Assert.Equal(["obj:@5", "array:@\"x\""], Shown("import Utils;\nfunction onCreated() {\n  pad(5, \"x\");\n}", classes));

        // A member of the server's tables or an entry of the API names its parameters by type: every type word is left out,
        // without case, and the other names stay.
        foreach (string word in new[] { "str", "STRING", "float", "int", "obj", "Object", "bool", "array", "var" })
        {
            var api = ApiDefinitionSet.Create([new ApiDefinition("tell", "function", [word, "who"], scope: "server")]);
            var context = new IntelligenceContext(ScriptModel.Build("tell(1, 2);"), api, NoClassSource.Instance, NoGameNames.Instance);
            Assert.Equal(["who:"], ParameterHints.Compute(context).Select(hint => hint.Text));
        }

        Assert.Empty(Shown(Wrap + "player.setlevel2(\"a\", 1, 2);\n}"));
    }

    [Fact]
    public void Extra_arguments_get_no_hint()
    {
        Assert.Equal(["a:@1"], Shown("function f(a){} f(1, 2, 3);"));
        Assert.Equal(["text:@1"], Shown(Wrap + "echo(1, 2);\n}"));
    }

    [Fact]
    public void Unresolvable_call_gets_none()
    {
        Assert.Empty(Hints(Wrap + "unknownfn(1, 2);\n  temp.x.foo(1);\n  if (a) { }\n  while (b) { }\n  for (i = 0; i < 3; i++) { }\n  switch (c) { }\n  return (d);\n}"));

        // A call with nothing between its parentheses has nothing to hint, and a function without parameters gives nothing.
        Assert.Empty(Hints("function f(a){} function g(){} f(); g(1);"));
    }

    [Fact]
    public void Callee_in_an_unreadable_class_gives_no_hint()
    {
        var classes = new FakeClassSource().Locked("Secret");
        foreach (string text in new[]
        {
            "import Secret;\nfunction onCreated() {\n  hidden(1, 2);\n}",
            "function onCreated() {\n  Secret::hidden(1, 2);\n}",
            "join(\"Secret\");\nfunction onCreated() {\n  hidden(1, 2);\n}",
            "function onCreated() {\n  temp.o = new Secret(1, 2);\n  temp.o.hidden(1, 2);\n}",
            "import Missing;\nfunction onCreated() {\n  hidden(1, 2);\n}",
        })
        {
            Assert.Empty(Hints(text, classes));
        }

        // A class list that is not loaded yet answers nothing either, and unsafe names are never asked.
        var notLoaded = new FakeClassSource(listLoaded: false).Add("Utils", "public function formatPrice(amount) { }");
        Assert.Empty(Hints("function onCreated() {\n  Unknown::hidden(1);\n}", notLoaded));
        var asked = new FakeClassSource();
        Assert.Empty(Hints("import ../evil;\njoin(\"a/b\");\nfunction onCreated() {\n  hidden(1);\n}", asked));
        Assert.DoesNotContain(asked.Asked, name => !ClassNames.IsSafe(name));
    }

    [Fact]
    public void Calls_in_strings_and_comments_are_skipped()
    {
        const string declared = "function f(a, b){}\n";
        Assert.Empty(Hints(declared + "// f(1, 2);\n/* f(1, 2); */\ntemp.s = \"f(1, 2)\";\ntemp.t = 'f(1, 2)';\n"));
        Assert.Empty(Hints(declared + "/* f(1, 2);"));
        Assert.Empty(Hints(declared + "temp.s = \"f(1, 2);"));

        // A string inside the call is an argument; the call after a comment is hinted.
        Assert.Equal(["a:@\"f(1", "b:@2"], Shown(declared + "f(\"f(1,\" , 2); // f(3, 4)"));
    }

    [Fact]
    public void Capped()
    {
        var text = new StringBuilder("function f(a, b){}\n");
        for (int index = 0; index < 1500; index++)
        {
            text.Append("f(1, 2);\n");
        }

        IReadOnlyList<ParameterHint> hints = Hints(text.ToString());
        Assert.Equal(ParameterHints.MaximumHints, hints.Count);
        Assert.Equal(hints.OrderBy(hint => hint.Offset).ToList(), hints);

        // A text too large to analyse gives nothing.
        string large = "function f(a){}\n" + new string(' ', EditorLimits.LargeContentBytes) + "f(1);";
        Assert.Empty(Hints(large));
    }

    [Fact]
    public void Unfinished_call_does_not_throw()
    {
        Assert.Equal(["a:@1"], Shown("function f(a, b){} f(1, "));
        Assert.Equal(["a:@1", "b:@x"], Shown("function f(a, b){} f(1, x"));
        Assert.Equal(["a:@1", "b:@\"ab"], Shown("function f(a, b){} f(1, \"ab"));
        Assert.Equal(["a:@1", "b:@g(2", "c:@2"], Shown("function f(a, b){} function g(c){} f(1, g(2"));
        Assert.Equal(["a:@1"], Shown("function f(a, b){} f(1;\n  f2 = 3;"));
        Assert.Equal(["a:@1", "b:@2]"], Shown("function f(a, b){} f(1, 2]"));

        // Every prefix of texts being typed, with CRLF, tabs and surrogate pairs: no exception, every hint inside the text, in order.
        foreach (string full in new[]
        {
            "function f(a, b){}\r\nfunction onCreated() {\r\n\tf(1, \"x\\\"y\", g(2, [3, {4}]), /* c */ 5);\r\n\ttemp.p.setlevel2(\"😀\", 1, 2);\r\n}",
            "import Utils;\nfunction onCreated() {\n  formatPrice(f(, ), 'a\n  new GuiWindowCtrl(\"x\") { (( ]] }} ,, ;; }",
            "(((((,,,)))))f(f(f(f(f(f(",
        })
        {
            for (int length = 0; length <= full.Length; length++)
            {
                string text = full.Substring(0, length);
                IReadOnlyList<ParameterHint> hints = Hints(text, new FakeClassSource().Add("Utils", "public function formatPrice(amount, symbol) { }"));
                Assert.All(hints, hint => Assert.InRange(hint.Offset, 0, text.Length - 1));
                Assert.All(hints, hint => Assert.False(char.IsWhiteSpace(text[hint.Offset])));
                Assert.Equal(hints.OrderBy(hint => hint.Offset).ToList(), hints);
            }
        }

        // No model, or no API, is no hint and no exception.
        Assert.Empty(ParameterHints.Compute(null!));
        Assert.Single(ParameterHints.Compute(new IntelligenceContext(ScriptModel.Build("function f(a){} f(1);"), null!, null!, null!)));
    }

    [Fact]
    public void Cancellation_throws_OperationCanceledException()
    {
        using var source = new CancellationTokenSource();
        source.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => ParameterHints.Compute(Context("function f(a){} f(1);"), source.Token));
    }

    [Fact]
    public void Deep_and_long_texts_are_bounded()
    {
        // 10 000 nested parentheses, a long text of calls, many quotes: bounded, and fast.
        var stopwatch = Stopwatch.StartNew();
        Assert.Empty(Hints("function f(a){}\n" + new string('(', 10_000) + new string(')', 10_000)));
        Hints("function f(a){}\n" + string.Concat(Enumerable.Repeat("f(", 10_000)));
        Hints(new string('"', 50_000));
        var calls = new StringBuilder("function f(a, b){}\nfunction onCreated() {\n");
        while (calls.Length < 600_000)
        {
            calls.Append("  temp.x = echo(f(temp.y, \"text\")) + putnpc2(1, 2, \"s\");\n");
        }

        IReadOnlyList<ParameterHint> many = Hints(calls.Append('}').ToString());
        Assert.Equal(ParameterHints.MaximumHints, many.Count);

        // Many calls that resolve to nothing: each is looked up once, and only so many are looked up.
        var unknown = new StringBuilder("import Utils;\nfunction onCreated() {\n");
        while (unknown.Length < 600_000)
        {
            unknown.Append("  temp.v = unknown(1).other(2) + temp.o.member(3);\n");
        }

        var classes = new FakeClassSource().Add("Utils", "public function formatPrice(amount) { }");
        Assert.Empty(Hints(unknown.Append('}').ToString(), classes));
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), "took " + stopwatch.Elapsed);
    }

    [Fact]
    public void A_prefixed_parameter_is_named_by_what_follows_its_prefix()
    {
        string text = "function checkStaffWeapon(temp.pl, temp.weaponName) {}\n" + Wrap + "checkStaffWeapon(findplayer(\"x\"), \"Bow\");\n}";
        Assert.Equal(["pl:@findplayer(\"x\"", "weaponName:@\"Bow\""], Shown(text));

        // An argument whose last name is the parameter's gets none, whatever comes before it.
        Assert.Empty(Hints("function f(temp.pl, temp.weaponName) {}\nfunction g() { f(temp.pl, this.weaponName); }"));
        Assert.Equal(["pl:@temp.p"], Shown("function f(temp.pl) {}\nfunction g() { f(temp.p); }"));

        // Signature help may show the parameter as declared; the hint shows its name.
        Assert.Equal(["temp.pl", "temp.weaponName"], ScriptModel.Build(text).Functions[0].Parameters);
    }

    [Fact]
    public void A_nameless_variadic_marker_gives_no_hint()
    {
        var api = ApiDefinitionSet.Create([new ApiDefinition("format", "function", ["string", ".."]), new ApiDefinition("fmt2", "function", ["text", "…"])]);
        string text = Wrap + "format(\"%s %s\", a, b);\n  fmt2(\"x\", y, z);\n}";
        IReadOnlyList<ParameterHint> hints = ParameterHints.Compute(new IntelligenceContext(ScriptModel.Build(text), api, NoClassSource.Instance, NoGameNames.Instance));
        Assert.DoesNotContain(hints, hint => hint.Text.TrimEnd(':').Trim('.', '…').Length == 0);
        Assert.Equal(["text:"], hints.Select(hint => hint.Text));
    }
}
