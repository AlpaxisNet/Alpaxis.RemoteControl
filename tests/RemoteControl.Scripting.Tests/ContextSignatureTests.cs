using RemoteControl.Scripting.Intelligence;
using RemoteControl.Scripting.Semantics;

namespace RemoteControl.Scripting.Tests;

public sealed class ContextSignatureTests
{
    // Classes and weapons by name, read from their texts the way the editor reads any script; a name listed as locked is in the
    // class list but its text never comes (no rights). Every name asked is recorded; an unsafe name answers Unreadable.
    private sealed class FakeClassSource(bool listLoaded = true) : IClassSource
    {
        private readonly Dictionary<string, ClassSummary> _classes = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ClassSummary> _weapons = new(StringComparer.OrdinalIgnoreCase);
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

        public ClassLookup FindClass(string name) => Find(_classes, name);

        public ClassLookup FindWeapon(string name) => Find(_weapons, name);

        public ClassLookup FindNpc(string name) => Find(_weapons, name);

        private ClassLookup Find(Dictionary<string, ClassSummary> scripts, string name)
        {
            Asked.Add(name);
            if (scripts.TryGetValue(name, out ClassSummary? summary))
            {
                return new ClassLookup(ClassState.Readable, summary.Name, summary);
            }

            if (name.Contains("..", StringComparison.Ordinal) || name.IndexOfAny([':', '/', '\\']) >= 0 || name.Any(char.IsControl))
            {
                return new ClassLookup(ClassState.Unreadable, name, null);
            }

            ClassState state = _locked.Contains(name) ? ClassState.Unreadable : listLoaded ? ClassState.Missing : ClassState.Unreadable;
            return new ClassLookup(state, name, null);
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
        new ApiDefinition("setTimer", "function", ["seconds"], "void", "script", "Starts the timer.", "setTimer(1);"),
        new ApiDefinition("putnpc2", "function", ["x", "y", "script"], scope: "server", description: "Creates an NPC."),
        new ApiDefinition("chat", "function", ["text"]),
    ]);

    private static IntelligenceContext Context(string text, IClassSource? classes = null) =>
        new(ScriptModel.Build(text), Api, classes ?? NoClassSource.Instance, NoGameNames.Instance);

    // The text without its marker, and the offset of the caret (where the marker was).
    private static (string Text, int Caret) Split(string textWithMarker)
    {
        int offset = textWithMarker.IndexOf('|', StringComparison.Ordinal);
        Assert.True(offset >= 0, "the text needs a marker");
        return (textWithMarker.Remove(offset, 1), offset);
    }

    private static SignatureHelpResult? Sig(string textWithMarker, IClassSource? classes = null)
    {
        (string text, int caret) = Split(textWithMarker);
        return ScriptIntelligence.Signature(Context(text, classes), caret);
    }

    private static SignatureHelpResult Required(string textWithMarker, IClassSource? classes = null)
    {
        SignatureHelpResult? help = Sig(textWithMarker, classes);
        Assert.NotNull(help);
        return help;
    }

    private static string ActiveText(SignatureHelpResult help) => Assert.Single(help.Parts, part => part.Underline).Text;

    private const string Wrap = "function onCreated() {\n  ";

    [Fact]
    public void Brackets_in_earlier_arguments_do_not_hide_it()
    {
        SignatureHelpResult help = Required(Wrap + "temp.x = random(a[0], |");
        Assert.Equal("random", help.CallName);
        Assert.Equal("random", help.Definition.Name);
        Assert.Equal(1, help.ArgumentIndex);
        Assert.Equal(1, help.ActiveParameter);
        Assert.Equal("end", ActiveText(help));
        Assert.Equal('(', (Wrap + "temp.x = random(a[0], ")[help.OpenOffset]);

        // A variadic function of the object: the braces of an array and its commas are one argument.
        SignatureHelpResult schedule = Required(Wrap + "this.scheduleevent(1, {2,3}, |");
        Assert.Equal("this.scheduleevent", schedule.CallName);
        Assert.Equal(2, schedule.ArgumentIndex);
        Assert.Equal(2, schedule.ActiveParameter);
        Assert.Equal("params...", ActiveText(schedule));

        // Calls, grouping parentheses, brackets and braces that are closed or still open inside the earlier arguments.
        Assert.Equal(1, Required(Wrap + "random(f((1 + 2), g[1]), |").ArgumentIndex);
        Assert.Equal(1, Required(Wrap + "random({1, [2, 3]}, |").ArgumentIndex);
        Assert.Equal(1, Required(Wrap + "random(h(a, b)[0], |").ArgumentIndex);

        // The caret inside an array or a group that is open: the commas inside it are not the call's.
        SignatureHelpResult inside = Required(Wrap + "random(1, {2, 3, |");
        Assert.Equal("random", inside.CallName);
        Assert.Equal(1, inside.ArgumentIndex);
        Assert.Equal(1, Required(Wrap + "random(1, (2, 3, |").ArgumentIndex);
        Assert.Equal(0, Required(Wrap + "random([1, 2, |").ArgumentIndex);
    }

    [Fact]
    public void Nested_call_uses_inner()
    {
        string text = Wrap + "random(random(1, ";
        SignatureHelpResult inner = Required(text + "|");
        Assert.Equal(1, inner.ArgumentIndex);
        Assert.Equal(text.LastIndexOf('('), inner.OpenOffset);

        SignatureHelpResult outer = Required(Wrap + "random(random(1, 2), |");
        Assert.Equal(Wrap.Length + "random".Length, outer.OpenOffset);
        Assert.Equal(1, outer.ArgumentIndex);

        // The caret in the first argument of the outer call, after a closed inner one.
        Assert.Equal(0, Required(Wrap + "random(random(1, 2)|").ArgumentIndex);

        // A call of another name inside it: the signature of the inner one.
        SignatureHelpResult api = Required(Wrap + "setTimer(putnpc2(a, f(b, c), |");
        Assert.Equal("putnpc2", api.CallName);
        Assert.Equal(2, api.ArgumentIndex);
        Assert.Equal("script", ActiveText(api));
        Assert.Equal("setTimer", Required(Wrap + "setTimer(putnpc2(a, b), |").CallName);
    }

    [Fact]
    public void Active_parameter_counts_commas()
    {
        const string declared = "function add(a, b, c) { }\nfunction onCreated() {\n  ";
        Assert.Equal("a", ActiveText(Required(declared + "add(|")));
        Assert.Equal("b", ActiveText(Required(declared + "add(1, |")));
        Assert.Equal("c", ActiveText(Required(declared + "add(1, \"x,y\", |")));
        Assert.Equal("c", ActiveText(Required(declared + "add(1, 'a,b' /* , , */ , |")));
        Assert.Equal("b", ActiveText(Required(declared + "add(1 // , c\n, |")));

        // More arguments than parameters: the last parameter stays active, as in the old hint.
        SignatureHelpResult beyond = Required(declared + "add(1, 2, 3, |");
        Assert.Equal(3, beyond.ArgumentIndex);
        Assert.Equal(2, beyond.ActiveParameter);
        Assert.Equal("c", ActiveText(beyond));
        Assert.Equal("add(a, b, c)", beyond.Definition.Signature);

        // The caret right before a comma or a closing parenthesis is still in the argument before it.
        Assert.Equal(1, Required(declared + "add(1, |, 3)").ArgumentIndex);
        Assert.Equal(0, Required(declared + "add(1|, 2)").ArgumentIndex);
        Assert.Null(Sig(declared + "add(1, 2)|"));
    }

    [Fact]
    public void Class_function_signature_with_jsdoc()
    {
        var classes = new FakeClassSource().Add("Utils",
            "/**\n * Formats a price.\n * @param {number} amount The amount to format.\n * @param {string} symbol The currency symbol.\n * @return {string} the text\n */\n"
            + "public function formatPrice(amount, symbol) { }\n"
            + "private function hidden(a) { }\n"
            + "public function Utils(first, second) { }\n");

        SignatureHelpResult joined = Required("import Utils;\nfunction onCreated() {\n  formatPrice(5, |", classes);
        Assert.Equal("formatPrice", joined.CallName);
        Assert.Equal("formatPrice(amount, symbol)", joined.Definition.Signature);
        Assert.Equal(1, joined.ActiveParameter);
        Assert.Equal("symbol", ActiveText(joined));
        Assert.Equal("symbol (string): The currency symbol.", joined.ParameterDocumentation);
        string text = joined.ToPlainText();
        Assert.Contains("symbol (string): The currency symbol.", text, StringComparison.Ordinal);
        Assert.Contains("Formats a price.", text, StringComparison.Ordinal);
        Assert.Contains("Returns: string", text, StringComparison.Ordinal);
        Assert.Contains("SERVER", text, StringComparison.Ordinal);

        // The note follows the active parameter.
        SignatureHelpResult first = Required("import Utils;\nfunction onCreated() {\n  Utils::formatPrice(|", classes);
        Assert.Equal("formatPrice", first.CallName);
        Assert.Equal("amount (number): The amount to format.", first.ParameterDocumentation);
        Assert.Equal("amount", ActiveText(first));
        Assert.Equal(first.Definition.Signature, Required("function onCreated() {\n  Utils::formatPrice(1, |", classes).Definition.Signature);
        Assert.Equal("symbol (string): The currency symbol.", Required("function onCreated() {\n  Utils::formatPrice(1, |", classes).ParameterDocumentation);
        Assert.Equal("formatPrice", Required("join(\"Utils\");\nfunction onCreated() {\n  formatPrice(|", classes).CallName);

        // The object of a joined class. Corrected (follow-up of the final review): the server's "new" never makes an object of a
        // class (ScriptManager.TryCreateObject), so a function of the class named like it is no constructor and gets no signature.
        Assert.Equal("formatPrice(amount, symbol)",
            Required("function onCreated() {\n  temp.o = new Utils();\n  temp.o.formatPrice(1, |", classes).Definition.Signature);
        Assert.Null(Sig("function onCreated() {\n  temp.o = new Utils(1, |", classes));

        // With "import Utils;" the server calls the class's public function of the type's name: its signature is the constructor's.
        SignatureHelpResult constructor = Required("import Utils;\nfunction onCreated() {\n  temp.o = new Utils(1, |", classes);
        Assert.Equal("Utils(first, second)", constructor.Definition.Signature);
        Assert.Equal("second", ActiveText(constructor));

        // A private function is not brought by an import, and a documented function without parameters is shown.
        Assert.Null(Sig("import Utils;\nfunction onCreated() {\n  hidden(|", classes));
        const string documented = "/** Says hi. */\nfunction hi() { }\nfunction quiet() { }\nfunction onCreated() {\n  ";
        SignatureHelpResult hi = Required(documented + "hi(|");
        Assert.Equal(-1, hi.ActiveParameter);
        Assert.Contains("Says hi.", hi.ToPlainText(), StringComparison.Ordinal);
        Assert.Null(Sig(documented + "quiet(|"));
    }

    [Fact]
    public void Server_member_signature()
    {
        SignatureHelpResult player = Required(Wrap + "findplayer(\"x\").setlevel2(\"start.nw\", |");
        Assert.Equal("setlevel2", player.CallName);
        Assert.Equal("setlevel2(str, float, float)", player.Definition.Signature);
        Assert.Equal(1, player.ActiveParameter);
        Assert.Equal("float", ActiveText(player));

        SignatureHelpResult schedule = Required(Wrap + "this.scheduleevent(0.5, |");
        Assert.Equal("scheduleevent(float, str, params...)", schedule.Definition.Signature);
        Assert.Contains("invokes an event", schedule.ToPlainText(), StringComparison.Ordinal);
        Assert.Contains("Returns: object", schedule.ToPlainText(), StringComparison.Ordinal);

        // A global of the server, and a function of an object whose type the script gives.
        Assert.Equal("random(start, end)", Required(Wrap + "random(|").Definition.Signature);
        Assert.Equal("setlevel2(str, float, float)", Required(Wrap + "temp.p = findplayer(\"x\");\n  temp.p.setlevel2(|").Definition.Signature);

        // The client side has another player and no object of the server: the tables say nothing there.
        Assert.Null(Sig("//#CLIENTSIDE\nfunction onCreated() {\n  player.setlevel2(1, |"));
        Assert.Null(Sig("//#CLIENTSIDE\nfunction onCreated() {\n  this.scheduleevent(1, |"));
        Assert.Null(Sig("//#CLIENTSIDE\nfunction onCreated() {\n  random(1, |"));
        (string client, int caret) = Split("//#CLIENTSIDE\nfunction onCreated() {\n  player.setlevel2(1, |");
        Assert.Equal(SignatureHelp.At(client, caret, Api), SignatureHelp.At(client, caret, Api, null, Context(client)));

        // The Gui classes of the API.
        Assert.Equal("name", ActiveText(Required(Wrap + "temp.w = new GuiWindowCtrl(|")));
    }

    [Fact]
    public void Variadic_stays_active()
    {
        SignatureHelpResult help = Required(Wrap + "this.scheduleevent(1, \"onWake\", a, b, c, |");
        Assert.Equal(5, help.ArgumentIndex);
        Assert.Equal(2, help.ActiveParameter);
        Assert.Equal("params...", ActiveText(help));

        Assert.Equal(2, Required(Wrap + "this.scheduleevent(1, \"onWake\", |").ActiveParameter);
        Assert.Equal(1, Required(Wrap + "this.scheduleevent(1, |").ActiveParameter);

        // The server's own sendtext: two names and the rest.
        SignatureHelpResult text = Required(Wrap + "findnpc(\"npc\").sendtext(\"a\", \"b\", 1, 2, 3, 4, |");
        Assert.Equal("params...", ActiveText(text));
    }

    [Fact]
    public void Inside_string_or_comment_is_null()
    {
        foreach (string text in new[]
        {
            Wrap + "random(1, \"a|",
            Wrap + "random(1, \"a, b|\");",
            Wrap + "random(1, 'a, b|');",
            Wrap + "random(1, \"a, \\\"b, |\");",
            Wrap + "// random(1, |",
            Wrap + "random(1, // , |",
            Wrap + "/* random(1, |",
            Wrap + "random(1, /* x, |",
            Wrap + "random(1, /* x, |*/ 2)",
        })
        {
            Assert.Null(Sig(text));
        }

        // The caret between the two characters of a comment opener is still code.
        Assert.NotNull(Sig("random(1, /|* x */ 2"));

        // Code right after the end of a string or a comment is code again.
        Assert.Equal(1, Required(Wrap + "random(\"a\", |").ArgumentIndex);
        Assert.Equal(0, Required(Wrap + "random(\"a\"|").ArgumentIndex);
        Assert.Equal(1, Required(Wrap + "random(1, /* c */|").ArgumentIndex);

        // Through the old entry point the layer's null means the old path answers, as it always did (a string argument keeps its
        // hint, and so does a comment after an open call on the same line).
        (string comment, int commentCaret) = Split(Wrap + "echo(1, // x|");
        Assert.Null(Sig(Wrap + "echo(1, // x|"));
        Assert.Equal(SignatureHelp.At(comment, commentCaret, Api)?.ToPlainText(), SignatureHelp.At(comment, commentCaret, Api, null, Context(comment))?.ToPlainText());
        (string lineAbove, int aboveCaret) = Split(Wrap + "echo(1,\n  // x|");
        Assert.Null(SignatureHelp.At(lineAbove, aboveCaret, Api, null, Context(lineAbove)));
        (string inString, int stringCaret) = Split(Wrap + "echo(\"a, b|");
        SignatureHelpResult? old = SignatureHelp.At(inString, stringCaret, Api);
        Assert.NotNull(old);
        Assert.Equal(old.ToPlainText(), SignatureHelp.At(inString, stringCaret, Api, null, Context(inString))?.ToPlainText());
    }

    [Fact]
    public void Multiline_call()
    {
        SignatureHelpResult help = Required(Wrap + "random(\n    1,\n    |");
        Assert.Equal(1, help.ActiveParameter);
        Assert.Equal("random", help.CallName);

        Assert.Equal(1, Required(Wrap + "random(\r\n    // the start,\r\n    1,\r\n    |").ArgumentIndex);
        Assert.Equal(2, Required(Wrap + "this.scheduleevent(\n    1,\n    {\n      2,\n      3\n    },\n    |").ArgumentIndex);
        Assert.Equal(0, Required(Wrap + "random(\n    /* ) */ |").ArgumentIndex);

        // The statement of an earlier line is over, and a block is not an argument list.
        Assert.Null(Sig(Wrap + "random(1, 2);\n  |"));
        Assert.Null(Sig(Wrap + "if (x) {\n    y = 1;\n    |"));
        Assert.Null(Sig(Wrap + "random(1,\n    x; |"));
        Assert.Null(Sig(Wrap + "for (i = 0; i < 3; |"));
        Assert.Null(Sig(Wrap + "if (x) {\n    |"));
        Assert.Null(Sig("function onCreated() {\n  while (x) {\n    |"));
        Assert.Equal("random", Required(Wrap + "if (x) {\n    random(1,\n    |").CallName);
    }

    [Fact]
    public void Unreadable_or_unresolved_gives_no_signature()
    {
        var classes = new FakeClassSource().Locked("Secret").Add("Utils", "public function formatPrice(amount) { }");
        foreach (string text in new[]
        {
            "import Secret;\nfunction onCreated() {\n  hidden(1, |",
            "function onCreated() {\n  Secret::hidden(1, |",
            "join(\"Secret\");\nfunction onCreated() {\n  hidden(1, |",
            "function onCreated() {\n  temp.o = new Secret();\n  temp.o.hidden(1, |",
            "function onCreated() {\n  temp.o = new Secret(1, |",
            "import Utils;\nfunction onCreated() {\n  missing(1, |",
            "function onCreated() {\n  Utils::missing(1, |",
            "function onCreated() {\n  Nothing::missing(1, |",
            "function onCreated() {\n  unknown(1, |",
            "function onCreated() {\n  temp.x.unknown(1, |",
            "function onCreated() {\n  if (x, |",
            "function onCreated() {\n  temp.x = 5;\n  temp.x(1, |",
            "function f(setTimer) {\n  setTimer(|",
            "function onCreated() {\n  findweapon(\"Secret\").fire(|",
        })
        {
            Assert.Null(Sig(text, classes));
            (string source, int caret) = Split(text);

            // The old hint answers as it always did: nothing for these, since the API does not know them.
            Assert.Equal(SignatureHelp.At(source, caret, Api)?.ToPlainText(), SignatureHelp.At(source, caret, Api, null, Context(source, classes))?.ToPlainText());
        }

        // Not known, not loaded and no session: no claim, no hint.
        Assert.Null(Sig("import Utils;\nfunction onCreated() {\n  formatPrice(|", new FakeClassSource(listLoaded: false)));
        Assert.Null(Sig("import Utils;\nfunction onCreated() {\n  formatPrice(|"));
        Assert.Null(Sig("import Utils;\nfunction onCreated() {\n  formatPrice(|", new ThrowingSource()));
        Assert.NotNull(Sig("import Utils;\nfunction onCreated() {\n  formatPrice(|", classes));
    }

    [Fact]
    public void Old_signature_help_is_the_fallback()
    {
        // The API knows these names and the context has nothing better: the same hint, part by part.
        foreach (string text in new[] { "echo(|", "setTimer(|", "putnpc2(1, 2, |", Wrap + "foo.chat (|", Wrap + "setTimer(putnpc2(a, f(b, c), |" })
        {
            (string source, int caret) = Split(text);
            SignatureHelpResult? old = SignatureHelp.At(source, caret, Api);
            SignatureHelpResult? with = SignatureHelp.At(source, caret, Api, null, Context(source));
            Assert.NotNull(old);
            Assert.NotNull(with);
            Assert.Equal(old.ToPlainText(), with.ToPlainText());
            Assert.Equal(old.Parts, with.Parts);
            Assert.Equal(old.ActiveParameter, with.ActiveParameter);
            Assert.Equal(old.CallName, with.CallName);
            Assert.Equal(old.OpenOffset, with.OpenOffset);
        }

        // A source that throws changes nothing for the API names, and the entry point never throws.
        (string api, int apiCaret) = Split("echo(1, |");
        Assert.Equal(SignatureHelp.At(api, apiCaret, Api)?.ToPlainText(), SignatureHelp.At(api, apiCaret, Api, null, Context(api, new ThrowingSource()))?.ToPlainText());

        // The model of another text is rebuilt from the text given.
        (string stale, int staleCaret) = Split("function f(a, b) { }\nf(1, |");
        SignatureHelpResult? rebuilt = SignatureHelp.At(stale, staleCaret, Api, null, Context("// something else"));
        Assert.NotNull(rebuilt);
        Assert.Equal(1, rebuilt.ActiveParameter);
        Assert.Equal("f(a, b)", rebuilt.Definition.Signature);

        // A call that runs over several lines is found only with a context.
        (string many, int manyCaret) = Split("putnpc2(1,\n2, |");
        Assert.Null(SignatureHelp.At(many, manyCaret, Api));
        Assert.Equal(2, SignatureHelp.At(many, manyCaret, Api, null, Context(many))?.ActiveParameter);

        // Beyond the last parameter the new layer and the old fallback give the same value, so they cannot drift apart.
        foreach (string text in new[] { "echo(1, |", "echo(1, 2, 3, |", "putnpc2(1, 2, 3, 4, |", "setTimer(1, 2, |" })
        {
            (string source, int caret) = Split(text);
            SignatureHelpResult? old = SignatureHelp.At(source, caret, Api);
            SignatureHelpResult? layer = ScriptIntelligence.Signature(Context(source), caret);
            Assert.NotNull(old);
            Assert.NotNull(layer);
            Assert.Equal(old.Definition.Parameters.Count - 1, old.ActiveParameter);
            Assert.Equal(old.ActiveParameter, layer.ActiveParameter);
            Assert.Equal(old.Parts, layer.Parts);
            Assert.Equal(old.Parts, SignatureHelp.At(source, caret, Api, null, Context(source))?.Parts);
            Assert.Equal(ActiveText(old), ActiveText(layer));
        }

        // A function with no parameters has nothing to underline.
        Assert.Equal(-1, Required("/** Says hi. */\nfunction hi() { }\nfunction onCreated() {\n  hi(1, |").ActiveParameter);
    }

    [Fact]
    public void Class_names_are_checked_and_asked_once()
    {
        var classes = new FakeClassSource().Add("Utils", "public function formatPrice(amount) { }");
        Assert.Null(Sig("join(\"../x\");\njoin(\"a/b\");\nfunction onCreated() {\n  formatPrice(|", classes));
        Assert.Null(Sig("function onCreated() {\n  findweapon(\"../Bow\").fire(|", classes));
        Assert.Null(Sig("function onCreated() {\n  ..::f(|", classes));
        Assert.Null(Sig("function onCreated() {\n  temp.o = new C:x(|", classes));
        Assert.DoesNotContain(classes.Asked, name => !ClassNames.IsSafe(name));

        // A safe name next to unsafe ones still answers; a class is asked of the source once.
        classes.Asked.Clear();
        Assert.NotNull(Sig("join(\"a/b\");\nimport Utils;\nfunction onCreated() {\n  formatPrice(|", classes));
        Assert.Equal(1, classes.Asked.Count(name => name == "Utils"));
        Assert.DoesNotContain(classes.Asked, name => !ClassNames.IsSafe(name));

        // A weapon in folders is a name of the server, and is asked.
        var weapons = new FakeClassSource().Weapon("Tools/Bow", "public function fire(power) { }");
        Assert.Equal("fire(power)", Required("function onCreated() {\n  findweapon(\"Tools/Bow\").fire(|", weapons).Definition.Signature);
    }

    [Fact]
    public void The_walk_is_bounded()
    {
        // The parenthesis is within the limit: found. Past it: no signature by context, but the old hint of the line still answers.
        string near = "random(" + new string('a', ScriptIntelligence.MaximumSignatureWalk - 10) + ", ";
        Assert.NotNull(ScriptIntelligence.Signature(Context(near), near.Length));
        string far = "random(" + new string('a', ScriptIntelligence.MaximumSignatureWalk + 100) + ", ";
        Assert.Null(ScriptIntelligence.Signature(Context(far), far.Length));
        Assert.Equal("random", ScriptIntelligence.Signature(Context("random(" + new string('a', ScriptIntelligence.MaximumSignatureWalk - 10) + "\n, "), near.Length + 1)?.CallName);

        // A far call on one line is still the old hint's business.
        string farApi = "echo(" + new string('a', ScriptIntelligence.MaximumSignatureWalk + 100) + ", ";
        Assert.Null(ScriptIntelligence.Signature(Context(farApi), farApi.Length));
        Assert.Equal("echo", SignatureHelp.At(farApi, farApi.Length, Api, null, Context(farApi))?.CallName);

        // Deep nesting and a long text: bounded work, no exception.
        string deep = "random(" + new string('(', 10_000);
        Assert.Null(ScriptIntelligence.Signature(Context(deep), deep.Length));
        string braces = "random(" + new string('{', 10_000) + new string('}', 9_000);
        Assert.Null(ScriptIntelligence.Signature(Context(braces), braces.Length));
        string closedDeep = "random(" + string.Concat(Enumerable.Repeat("f(", 5_000)) + string.Concat(Enumerable.Repeat(")", 5_000)) + ", ";
        Assert.Null(ScriptIntelligence.Signature(Context(closedDeep), closedDeep.Length));
        string longText = string.Concat(Enumerable.Repeat("temp.x = 1; // a comment ( , \n", 25_000)) + "random(1, ";
        Assert.Equal(1, ScriptIntelligence.Signature(Context(longText), longText.Length)?.ArgumentIndex);
        string manyQuotes = string.Concat(Enumerable.Repeat("\"", 50_000)) + "random(1, ";
        _ = ScriptIntelligence.Signature(Context(manyQuotes), manyQuotes.Length);

        // Too large to analyse: no opinion.
        string large = new string(' ', EditorLimits.LargeContentBytes + 10) + "random(1, ";
        Assert.Null(ScriptIntelligence.Signature(Context(large), large.Length));
    }

    [Fact]
    public void The_hint_text_is_bounded()
    {
        string summary = new string('s', 200_000);
        string parameters = string.Join(", ", Enumerable.Range(0, 400).Select(index => "p" + index));
        var classes = new FakeClassSource().Add("Big", "/**\n * " + summary + "\n * @param {number} p3 " + new string('t', 100_000) + "\n */\npublic function big(" + parameters + ") { }");
        SignatureHelpResult help = Required("import Big;\nfunction onCreated() {\n  big(1, 2, 3, |", classes);
        Assert.Equal(3, help.ActiveParameter);
        Assert.True(help.ParameterDocumentation.Length <= 2000);
        Assert.True(help.ToPlainText().Length < 40_000);
        Assert.True(help.Definition.Description.Length <= 2000);
    }

    [Fact]
    public void Offsets_and_unfinished_code_never_throw()
    {
        string[] broken =
        [
            "random(", "random(1,", "random(\"", "random('", "random(/*", "random(//", "(((((", ")))))", "random(]}", "{ random(",
            "random(1, {", "[random(", "@", "random(@", "new (", "new random(", "function (", "function f(", "this.(", "this.scheduleevent(",
            "findplayer(\"x\").(", "Utils::(", "Utils::f(", "import Utils; f(", "a.b.c.d(", "temp.(", "..(", "::(", "random(\r\n",
            "random(\r", "😀(", "random(😀, ", "x😀(", "random(1, 2) (", "random(1, 2)(3,", "function f(a) { f(",
            "enum { A, B } random(", "if (x) { random(", "/** doc */ function f(a,\n b) { f(1,", "", "(", ",", ";",
        ];
        var classes = new FakeClassSource().Add("Utils", "public function f(a, b) { }");
        foreach (string text in broken)
        {
            IntelligenceContext context = Context(text, classes);
            for (int caret = -1; caret <= text.Length + 1; caret++)
            {
                SignatureHelpResult? help = ScriptIntelligence.Signature(context, caret);
                if (help is null)
                {
                    continue;
                }

                Assert.InRange(help.OpenOffset, 0, text.Length - 1);
                Assert.Equal('(', text[help.OpenOffset]);
                Assert.True(help.ArgumentIndex >= 0);
                Assert.InRange(help.ActiveParameter, -1, Math.Max(help.Definition.Parameters.Count - 1, -1));
                Assert.InRange(help.OpenOffset, 0, Math.Clamp(caret, 0, text.Length));
            }

            // The editor entry point as well, with a stale model.
            for (int caret = 0; caret <= text.Length; caret++)
            {
                _ = SignatureHelp.At(text, caret, Api, null, Context("x", classes));
            }
        }

        Assert.Null(ScriptIntelligence.Signature(null!, 0));
        Assert.Null(ScriptIntelligence.Signature(new IntelligenceContext(null!, Api, NoClassSource.Instance, NoGameNames.Instance), 0));
        Assert.Null(ScriptIntelligence.Signature(Context(string.Empty), 0));

        // The caret between the two halves of a surrogate pair, and the end of the text.
        Assert.NotNull(Sig("random(\"😀\", |"));
        string pair = "random(1, 😀";
        Assert.Equal(1, ScriptIntelligence.Signature(Context(pair), pair.Length - 1)?.ArgumentIndex);
        Assert.Equal(1, ScriptIntelligence.Signature(Context(pair), pair.Length)?.ArgumentIndex);
        Assert.Equal(0, ScriptIntelligence.Signature(Context("random(1"), 8)?.ArgumentIndex);
    }

    [Fact]
    public void Cancellation_throws_OperationCanceledException()
    {
        using var source = new CancellationTokenSource();
        source.Cancel();
        (string text, int caret) = Split(Wrap + "random(1, |");
        Assert.Throws<OperationCanceledException>(() => ScriptIntelligence.Signature(Context(text), caret, source.Token));
        Assert.NotNull(ScriptIntelligence.Signature(Context(text), caret, CancellationToken.None));
    }
}
