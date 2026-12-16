using RemoteControl.Scripting.Intelligence;
using RemoteControl.Scripting.Semantics;

namespace RemoteControl.Scripting.Tests;

public sealed class ReferenceChecksTests
{
    // Classes by name, read from their texts the way the editor reads any script. A locked name is in the class list but its
    // text never comes (no rights), even when the test gives it a text; a loading name was asked for and has not arrived. The
    // list can be said not to be loaded, and the source can be made to throw. Every name asked is recorded.
    private sealed class FakeClassSource(bool listLoaded = true) : IClassSource
    {
        private readonly Dictionary<string, ClassSummary> _classes = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _locked = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _loading = new(StringComparer.OrdinalIgnoreCase);

        public List<string> Asked { get; } = [];

        public bool IsListLoaded { get; set; } = listLoaded;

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

        public FakeClassSource Remove(string name)
        {
            _classes.Remove(name);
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

        public ClassLookup FindClass(string name)
        {
            Asked.Add(name);
            if (_loading.Contains(name))
            {
                return new ClassLookup(ClassState.Loading, name, null);
            }

            if (_locked.FirstOrDefault(locked => locked.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } exactLocked)
            {
                return new ClassLookup(ClassState.Unreadable, exactLocked, null);
            }

            if (!IsListLoaded)
            {
                return new ClassLookup(ClassState.Unreadable, name, null);
            }

            return _classes.TryGetValue(name, out ClassSummary? summary)
                ? new ClassLookup(ClassState.Readable, summary.Name, summary)
                : new ClassLookup(ClassState.Missing, name, null);
        }

        public ClassLookup FindWeapon(string name) => new(ClassState.Unreadable, name, null);

        public ClassLookup FindNpc(string name) => new(ClassState.Unreadable, name, null);
    }

    // A source that throws on every call, against its own contract.
    private sealed class ThrowingSource(bool listThrows) : IClassSource
    {
        public bool IsListLoaded => listThrows ? throw new InvalidOperationException("broken") : true;

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public ClassLookup FindClass(string name) => throw new InvalidOperationException("broken");

        public ClassLookup FindWeapon(string name) => throw new InvalidOperationException("broken");

        public ClassLookup FindNpc(string name) => throw new InvalidOperationException("broken");
    }

    private static IntelligenceContext Context(string text, IClassSource classes) =>
        new(ScriptModel.Build(text), ApiDefinitionSet.BuiltInOnly, classes, NoGameNames.Instance);

    private static IReadOnlyList<Diagnostic> Check(string text, IClassSource classes) => ReferenceChecks.Check(Context(text, classes));

    // The text a diagnostic marks.
    private static string Marked(string text, Diagnostic diagnostic) => text.Substring(diagnostic.Start, diagnostic.Length);

    private static void AssertOne(string text, IReadOnlyList<Diagnostic> diagnostics, string marked, string message)
    {
        Diagnostic diagnostic = Assert.Single(diagnostics, d => d.Message == message);
        Assert.Equal(marked, Marked(text, diagnostic));
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
    }

    private const string Utils = "public function hello() {}\nfunction hidden() {}\nprivate function secret() {}\n";

    [Fact]
    public void Missing_class_in_import_join_static_and_new()
    {
        const string text = "import Nope;\nfunction onCreated() {\n  join(\"Gone\");\n  Lost::f();\n  temp.o = new Absent();\n}\n";
        var source = new FakeClassSource();
        IReadOnlyList<Diagnostic> diagnostics = Check(text, source);

        // Corrected (final review): the server's "new" makes an object of a registered type, a profile or a global template, never
        // an object of a class (ScriptManager.TryCreateObject), so "new Absent()" is no claim about the class list.
        Assert.Equal(3, diagnostics.Count);
        AssertOne(text, diagnostics, "Nope", "No class named \"Nope\".");
        AssertOne(text, diagnostics, "Gone", "No class named \"Gone\".");
        AssertOne(text, diagnostics, "Lost", "No class named \"Lost\".");
        Assert.DoesNotContain(diagnostics, d => Marked(text, d) == "Absent");
        Assert.Equal(diagnostics.OrderBy(d => d.Start).ToList(), diagnostics);

        // A class that is there is not missing, and "X :: f(" with spaces is a static call too.
        source.Add("Here", "public function f() {}");
        const string present = "import Here;\njoin(\"Here\");\nHere::f();\nLost :: f();\n";
        IReadOnlyList<Diagnostic> mixed = Check(present, source);
        Assert.Single(mixed);
        AssertOne(present, mixed, "Lost", "No class named \"Lost\".");
    }

    [Fact]
    public void The_type_of_an_import_and_its_object_make_no_claim()
    {
        // The import path is checked as before; "new ORM(" and the calls on its object never add a warning, whether the class is
        // missing, unreadable or readable (the editor checks no argument counts of script functions).
        const string text = "import class_gsorm.orm;\nfunction onCreated() {\n  this.ORM = new ORM(\"players\");\n  this.ORM.registerEntity(1, 2, 3, 4);\n"
            + "  this.ORM.nothing();\n  temp.n = new Nope();\n}\n";
        IReadOnlyList<Diagnostic> missing = Check(text, new FakeClassSource());
        AssertOne(text, missing, "class_gsorm.orm", "No class named \"class_gsorm.orm\".");
        Assert.Single(missing);

        Assert.Empty(Check(text, new FakeClassSource().Locked("class_gsorm.orm")));
        Assert.Empty(Check(text, new FakeClassSource().Add("class_gsorm.orm", "public function ORM(dbName) { return this; }\npublic function registerEntity(entity) { }\n")));
        Assert.Empty(Check(text, new FakeClassSource(listLoaded: false)));
    }

    [Fact]
    public void Wrong_case_names_exact_spelling()
    {
        const string text = "import utils;\njoin(\"UTILS\");\nutIls::hello();\nnew uTils();\nimport Utils;\n";
        var source = new FakeClassSource().Add("Utils", Utils + "public function Utils() {}\n");
        IReadOnlyList<Diagnostic> diagnostics = Check(text, source);

        // Corrected (final review): "new uTils()" names no class (the server's "new" never makes one), so it gets no spelling warning.
        Assert.Equal(3, diagnostics.Count);
        Assert.All(diagnostics, d => Assert.Equal("The class is named \"Utils\" on the server.", d.Message));
        Assert.Equal(["utils", "UTILS", "utIls"], diagnostics.Select(d => Marked(text, d)));
    }

    [Fact]
    public void Missing_function_only_when_readable()
    {
        var source = new FakeClassSource()
            .Add("Utils", Utils + "join(\"Base\");\nimport Shared;\n")
            .Add("Base", "function fromBase() {}\n")
            .Add("Shared", "public function fromShared() {}\nfunction hiddenShared() {}\n")
            .Add("Maker", "public function Maker() {}\n")
            .Add("Plain", "function Plain() {}\n");
        const string text =
            "function onCreated() {\n"
            + "  Utils::hello();\n  Utils::hidden();\n  Utils::secret();\n  Utils::nope();\n"
            + "  Utils::fromBase();\n  Utils::fromShared();\n  Utils::hiddenShared();\n"
            + "  temp.a = new Maker();\n  temp.b = new Plain();\n  temp.c = new Utils();\n"
            + "}\n";
        IReadOnlyList<Diagnostic> diagnostics = Check(text, source);

        // Corrected (final review): the server finds "Class::f" among ALL functions of the class (not only public ones) and of
        // what it joins, so implicit and private functions are there; an import of the class still brings its public ones only.
        // "new" never makes an object of a class, so no constructor is claimed missing.
        AssertOne(text, diagnostics, "nope", "Class \"Utils\" has no function \"nope\".");
        AssertOne(text, diagnostics, "hiddenShared", "Class \"Utils\" has no function \"hiddenShared\".");
        Assert.Equal(2, diagnostics.Count);

        // The side counts: a function of the client part is not one of the server part.
        var sided = new FakeClassSource().Add("Side", "//#CLIENTSIDE\npublic function onlyClient() {}\n");
        const string server = "function onCreated() { Side::onlyClient(); }\n//#CLIENTSIDE\nfunction onCreated() { Side::onlyClient(); }\n";
        Diagnostic serverOnly = Assert.Single(Check(server, sided));
        Assert.True(serverOnly.Start < server.IndexOf("//#CLIENTSIDE", StringComparison.Ordinal));
    }

    [Fact]
    public void Unreadable_class_gets_no_diagnostic()
    {
        // Locked is in the list and its (unreadable) script would lack every function named here.
        var source = new FakeClassSource().Add("Locked", "function other() {}").Locked("Locked");
        const string text = "import Locked;\njoin(\"locked\");\nLocked::nope();\nLOCKED::f();\nnew Locked();\nnew lockeD();\n";
        Assert.Empty(Check(text, source));
        Assert.Contains("Locked", source.Asked, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void Loading_class_gets_no_diagnostic()
    {
        var source = new FakeClassSource().Loading("Slow");
        const string text = "import Slow;\njoin(\"Slow\");\nSlow::nope();\nnew Slow();\nimport slow;\n";
        Assert.Empty(Check(text, source));
        Assert.Contains("Slow", source.Asked);
    }

    [Fact]
    public void List_not_loaded_gets_nothing()
    {
        var source = new FakeClassSource(listLoaded: false).Add("Utils", Utils);
        const string text = "import Nope;\njoin(\"utils\");\nUtils::nope();\nnew Absent();\n";
        Assert.Empty(Check(text, source));
        Assert.Empty(source.Asked);
        Assert.Empty(Check(text, NoClassSource.Instance));
    }

    [Fact]
    public void Gui_new_is_not_a_missing_class()
    {
        var source = new FakeClassSource();
        const string text =
            "//#CLIENTSIDE\nfunction onCreated() {\n"
            + "  new GuiWindowCtrl(\"Win\") { profile = new GuiControlProfile(); }\n"
            + "  new GuiSomethingNew(\"x\");\n  temp.v = new TStaticVar();\n  temp.p = new TServerPlayer();\n"
            + "}\n";
        Assert.Empty(Check(text, source));
        Assert.DoesNotContain(source.Asked, name => name.StartsWith("Gui", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Warnings_never_errors()
    {
        var source = new FakeClassSource().Add("Utils", Utils);
        const string text = "import Nope;\nimport utils;\nUtils::nope();\nnew Utils();\n";
        IReadOnlyList<Diagnostic> diagnostics = Check(text, source);

        // Corrected (final review): "new Utils()" is no longer a reference to a class, so three warnings, not four.
        Assert.Equal(3, diagnostics.Count);
        Assert.All(diagnostics, d => Assert.Equal(DiagnosticSeverity.Warning, d.Severity));

        // Through the analysis: the reference warnings come on top of what the analysis finds without them.
        IReadOnlyList<Diagnostic> before = Gs2Diagnostics.Analyze(text);
        IReadOnlyList<Diagnostic> after = Gs2Diagnostics.Analyze(text, new DiagnosticsOptions { References = Context(text, source) });
        Assert.Equal(before.Count + 3, after.Count);
        Assert.All(after.Except(before), d => Assert.Equal(DiagnosticSeverity.Warning, d.Severity));
        Assert.DoesNotContain(after.Except(before), d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(after.OrderBy(d => d.Start).ThenByDescending(d => d.Severity).ToList(), after);
        Assert.Equal(before, Gs2Diagnostics.Analyze(text, new DiagnosticsOptions { References = null }));
    }

    [Fact]
    public void Update_when_class_changes()
    {
        var source = new FakeClassSource();
        const string text = "import Later;\nLater::go();\n";
        IntelligenceContext context = Context(text, source);

        Assert.Equal(2, ReferenceChecks.Check(context).Count);

        source.Add("Later", "public function stop() {}");
        Diagnostic noFunction = Assert.Single(ReferenceChecks.Check(context));
        Assert.Equal("Class \"Later\" has no function \"go\".", noFunction.Message);

        source.Add("Later", "public function go() {}");
        Assert.Empty(ReferenceChecks.Check(context));

        source.Remove("Later").Locked("Later");
        Assert.Empty(ReferenceChecks.Check(context));
    }

    [Fact]
    public void A_walk_that_met_an_unreadable_dependency_claims_no_absence()
    {
        // A imports B, B joins Locked: a function (or constructor) that might live in Locked is never said to be missing.
        var source = new FakeClassSource()
            .Add("A", "public function own() {}\nimport B;\n")
            .Add("B", "public function b() {}\njoin(\"Locked\");\n")
            .Add("Locked", "public function fromLocked() {}").Locked("Locked");
        const string text = "A::fromLocked();\nA::anything();\nnew A();\nA::b();\n";
        Assert.Empty(Check(text, source));

        // The same graph with every class readable: absence is proven.
        var readable = new FakeClassSource()
            .Add("A", "public function own() {}\nimport B;\n")
            .Add("B", "public function b() {}\njoin(\"Open\");\n")
            .Add("Open", "public function fromOpen() {}");
        IReadOnlyList<Diagnostic> diagnostics = Check(text, readable);
        // Corrected (final review): no constructor claim for "new A()" (the server's "new" never makes an object of a class).
        Assert.Equal(
            ["Class \"A\" has no function \"fromLocked\".", "Class \"A\" has no function \"anything\"."],
            diagnostics.Select(d => d.Message));

        // A dependency still loading, or missing, proves nothing either.
        var loading = new FakeClassSource().Add("A", "import B;").Loading("B");
        Assert.Empty(Check("A::x();\nnew A();\n", loading));
        var missing = new FakeClassSource().Add("A", "import B;");
        Assert.Empty(Check("A::x();\nnew A();\n", missing));
    }

    [Fact]
    public void A_truncated_walk_yields_nothing()
    {
        // A chain of imports deeper than the walk follows: what the end of the chain has cannot be ruled out.
        var source = new FakeClassSource();
        for (int index = 0; index < 10; index++)
        {
            source.Add("C" + index, "public function f" + index + "() {}\nimport C" + (index + 1) + ";\n");
        }

        source.Add("C10", "public function last() {}");
        Assert.Empty(Check("C0::absent();\nnew C0();\n", source));
    }

    [Fact]
    public void Unsafe_names_yield_nothing_and_are_never_asked()
    {
        var source = new FakeClassSource();
        const string text =
            "join(\"../x\");\njoin(\"a/b\");\njoin(\"C:x\");\njoin(\"a\\\\b\");\njoin(\"x\u0001y\");\nthis.join(\"../secret\");\n"
            + "temp.o.join(\"C:/y\");\njoin(\"\");\nnew \u0085Ctl();\n";
        Assert.Empty(Check(text, source));
        Assert.Empty(source.Asked);

        // A safe name next to them is still checked.
        IReadOnlyList<Diagnostic> mixed = Check(text + "join(\"Fine\");\n", source);
        Assert.Equal("No class named \"Fine\".", Assert.Single(mixed).Message);
        Assert.Equal(["Fine"], source.Asked.Distinct());
    }

    [Fact]
    public void A_throwing_source_yields_nothing_and_never_throws()
    {
        const string text = "import Nope;\njoin(\"Gone\");\nLost::f();\nnew Absent();\n";
        Assert.Empty(Check(text, new ThrowingSource(listThrows: true)));
        Assert.Empty(Check(text, new ThrowingSource(listThrows: false)));

        // Corrected (final review, U6): with the reference checks on, the old join note ("availability depends on the connected
        // server") is not given, so the analysis without references is compared without that note.
        IReadOnlyList<Diagnostic> plain = Gs2Diagnostics.Analyze(text)
            .Where(d => !d.Message.Contains("availability depends on the connected server", StringComparison.Ordinal)).ToList();
        Assert.Equal(plain, Gs2Diagnostics.Analyze(text, new DiagnosticsOptions { References = Context(text, new ThrowingSource(true)) }));
        Assert.Equal(plain, Gs2Diagnostics.Analyze(text, new DiagnosticsOptions { References = Context(text, new ThrowingSource(false)) }));
    }

    // A source that answers every name with a defaulted lookup, against its own contract.
    private sealed class DefaultSource : IClassSource
    {
        public List<string> Asked { get; } = [];

        public bool IsListLoaded => true;

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public ClassLookup FindClass(string name)
        {
            Asked.Add(name);
            return default;
        }

        public ClassLookup FindWeapon(string name) => default;

        public ClassLookup FindNpc(string name) => default;
    }

    [Fact]
    public void A_name_built_from_parts_is_never_claimed_or_asked()
    {
        var source = new FakeClassSource().Add("Utils", Utils);
        const string text =
            "join(\"base_\" @ this.kind);\nthis.join(\"Ut\" @ \"ils\");\nfunction f() { temp.o.join(\"p\" @ n); }\nimport \"lib_\" @ x;\n";
        Assert.Empty(Check(text, source));
        Assert.Empty(source.Asked);
        Assert.DoesNotContain(
            Gs2Diagnostics.Analyze(text, new DiagnosticsOptions { References = Context(text, source) }),
            d => d.Message.StartsWith("No class named", StringComparison.Ordinal));

        // The whole name is still checked.
        Assert.Equal("No class named \"Gone\".", Assert.Single(Check("join(\"Gone\" );\n", source)).Message);
    }

    [Fact]
    public void A_default_lookup_is_no_proof_of_absence()
    {
        Assert.False(default(ClassLookup).IsAnswer);
        Assert.True(new ClassLookup(ClassState.Missing, "X", null).IsAnswer);

        var source = new DefaultSource();
        const string text = "import Whatever;\njoin(\"Other\");\nLost::f();\nnew Absent();\n";
        Assert.Empty(Check(text, source));
        // Corrected (final review): "new Absent()" is not looked up any more (the server's "new" never makes an object of a class).
        Assert.Equal(["Whatever", "Other", "Lost"], source.Asked);

        // A genuine Missing, built as a source builds it, is still claimed.
        Assert.Equal(3, Check(text, new FakeClassSource()).Count);
    }

    [Fact]
    public void The_analysis_reads_the_text_it_is_given()
    {
        // A context whose model was built from an older text: the offsets are those of the text analysed.
        var source = new FakeClassSource();
        IntelligenceContext stale = Context("import Old;\n", source);
        const string text = "// moved down\nimport Nope;\n";
        Diagnostic diagnostic = Assert.Single(
            Gs2Diagnostics.Analyze(text, new DiagnosticsOptions { References = stale }), d => d.Message.StartsWith("No class", StringComparison.Ordinal));
        Assert.Equal("Nope", text.Substring(diagnostic.Start, diagnostic.Length));
    }

    [Fact]
    public void Large_content_cancellation_and_the_cap()
    {
        var source = new FakeClassSource();
        string large = "import Nope;\n" + new string(' ', EditorLimits.LargeContentBytes);
        Assert.Empty(Check(large, source));
        Assert.Empty(Gs2Diagnostics.Analyze(large, new DiagnosticsOptions { References = Context(large, source) }));

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => ReferenceChecks.Check(Context("import Nope;", source), cancelled.Token));

        string many = string.Concat(Enumerable.Range(0, 1000).Select(index => "join(\"Missing" + (index % 50) + "\");\n"));
        IReadOnlyList<Diagnostic> capped = Check(many, source);
        Assert.Equal(ReferenceChecks.MaximumWarnings, capped.Count);
        Assert.Equal(200, ReferenceChecks.MaximumWarnings);
        Assert.Equal(50, source.Asked.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void Code_being_typed_never_throws()
    {
        var source = new FakeClassSource().Add("Utils", Utils);
        string[] texts =
        [
            "", "import", "import ;", "join(", "join(\"", "join(\"Utils", "Utils::", "Utils::(", "::f()", "new", "new (", "new Utils",
            "Utils::hello", "a.Utils::nope()", "Utils::Other::f()", "new Utils.x()", "\"Nope::f()\"", "// Nope::f()\n", "/* new Nope() */",
        ];
        foreach (string text in texts)
        {
            IReadOnlyList<Diagnostic> diagnostics = Check(text, source);
            Assert.All(diagnostics, d => Assert.InRange(d.End, 1, text.Length));
        }

        Assert.Empty(Check("a.Utils::nope();\nUtils::Other::f();\n\"Nope::f()\";\n// Nope::f()\n/* new Nope() */\n", source));
        Assert.Empty(ReferenceChecks.Check(null!));
    }
    [Fact]
    public void Static_call_finds_every_function_of_the_class_and_of_what_it_joins()
    {
        // The server looks up "Class::f" among all the functions of the class (requirePublic: false) and of what it joins.
        var source = new FakeClassSource()
            .Add("Base", "function onCreated() {}\nprivate function helper() {}\njoin(\"Deep\");\n")
            .Add("Deep", "function deeper() {}\n");
        const string text = "join(\"Base\");\nfunction onCreated() {\n  Base::onCreated();\n  Base::helper();\n  Base::deeper();\n  Base::nothing();\n}\n";
        IReadOnlyList<Diagnostic> diagnostics = Check(text, source);
        AssertOne(text, diagnostics, "nothing", "Class \"Base\" has no function \"nothing\".");
        Assert.Single(diagnostics);
    }

    [Fact]
    public void New_names_no_class_and_is_never_asked()
    {
        // The server's "new" makes an object of a registered type, a profile or a global template, never one of a class.
        var source = new FakeClassSource().Add("Utils", Utils);
        const string text = "temp.a = new Absent();\ntemp.b = new uTils();\ntemp.c = new Utils();\n";
        Assert.Empty(Check(text, source));
        Assert.Empty(source.Asked);
    }
}
