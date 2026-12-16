using System.Text;
using RemoteControl.Scripting.Intelligence;
using RemoteControl.Scripting.Semantics;

namespace RemoteControl.Scripting.Tests;

public sealed class ClassWalkTests
{
    // Classes by name, read from their texts the way the editor reads any script. A name listed as unreadable is in the class
    // list without text; a name not given at all is missing (the list is loaded).
    private sealed class FakeClassSource : IClassSource
    {
        private readonly Dictionary<string, (string Exact, ClassSummary Summary)> _classes = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _unreadable = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _loading = new(StringComparer.OrdinalIgnoreCase);

        public List<string> Asked { get; } = [];

        public string? Throws { get; set; }

        public Action? OnFind { get; set; }

        public bool IsListLoaded => true;

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public FakeClassSource Add(string name, string text)
        {
            _classes[name] = (name, ClassSummary.From(name, ScriptModel.Build(text)));
            return this;
        }

        public FakeClassSource AddSummary(ClassSummary summary)
        {
            _classes[summary.Name] = (summary.Name, summary);
            return this;
        }

        public FakeClassSource Unreadable(string name)
        {
            _unreadable.Add(name);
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
            OnFind?.Invoke();
            if (Throws is not null && string.Equals(Throws, name, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("the source failed");
            }

            if (_classes.TryGetValue(name, out var found))
            {
                return new ClassLookup(ClassState.Readable, found.Exact, found.Summary);
            }

            if (_unreadable.Contains(name))
            {
                return new ClassLookup(ClassState.Unreadable, name, null);
            }

            return _loading.Contains(name)
                ? new ClassLookup(ClassState.Loading, name, null)
                : new ClassLookup(ClassState.Missing, name, null);
        }

        public ClassLookup FindWeapon(string name) => new(ClassState.Missing, name, null);

        public ClassLookup FindNpc(string name) => new(ClassState.Missing, name, null);
    }

    private static string[] Names(IEnumerable<WalkedFunction> functions) =>
        functions.Select(f => f.ClassName + "." + f.Function.Name).ToArray();

    [Fact]
    public void Summary_keeps_functions_enums_imports_and_the_joins_of_the_script()
    {
        string text = """
            import Base;
            import base;
            enum Colors { Red, Green }
            join("Mixin");
            public function a() {}
            function b() { temp.o.join("Other"); }
            with (findnpc("n")) { join("InWith"); }
            """;

        ClassSummary summary = ClassSummary.From("Cls", ScriptModel.Build(text));

        Assert.Equal("Cls", summary.Name);
        Assert.Equal(["a", "b"], summary.Functions.Select(f => f.Name));
        Assert.Equal(["Colors"], summary.Enums.Select(e => e.Name));
        Assert.Equal(["Base"], summary.Imports);
        Assert.Equal(["Mixin"], summary.Joins);
    }

    [Fact]
    public void No_class_source_knows_nothing()
    {
        NoClassSource source = NoClassSource.Instance;

        Assert.False(source.IsListLoaded);
        Assert.Equal(ClassState.Unreadable, source.FindClass("A").State);
        Assert.Equal(ClassState.Unreadable, source.FindWeapon("A").State);
        Assert.Equal(ClassState.Unreadable, source.FindNpc("A").State);
        Assert.Null(source.FindClass("A").Summary);
        Assert.Equal(ClassState.Unreadable, source.FindClass(null!).State);

        var walk = new ClassWalk(source, CancellationToken.None);
        Assert.Empty(walk.Functions([("A", true)], ScriptSide.Server));
        Assert.False(walk.IsTruncated);
    }

    [Fact]
    public void Import_brings_public_only()
    {
        var source = new FakeClassSource().Add("A", "public function pub() {}\nfunction implicitOne() {}\nprivate function priv() {}");

        var walk = new ClassWalk(source, CancellationToken.None);

        Assert.Equal(["A.pub"], Names(walk.Functions([("A", false)], ScriptSide.Server)));
        Assert.False(walk.IsTruncated);
    }

    [Fact]
    public void Join_brings_all()
    {
        var source = new FakeClassSource().Add("A", "public function pub() {}\nfunction implicitOne() {}\nprivate function priv() {}");

        var walk = new ClassWalk(source, CancellationToken.None);

        Assert.Equal(["A.pub", "A.implicitOne", "A.priv"], Names(walk.Functions([("A", true)], ScriptSide.Server)));
    }

    [Fact]
    public void Transitive_import_and_join()
    {
        // A imports B (public only) and joins C (all); C imports D (public only).
        var source = new FakeClassSource()
            .Add("A", "import B;\njoin(\"C\");\npublic function a() {}")
            .Add("B", "public function bPub() {}\nfunction bHidden() {}")
            .Add("C", "import D;\nfunction cAll() {}\npublic function cPub() {}")
            .Add("D", "public function dPub() {}\nfunction dHidden() {}");

        var walk = new ClassWalk(source, CancellationToken.None);
        IReadOnlyList<WalkedFunction> imported = walk.Functions([("A", false)], ScriptSide.Server);

        Assert.Equal(["A.a", "B.bPub", "C.cAll", "C.cPub", "D.dPub"], Names(imported));
        Assert.All(imported, f => Assert.Equal("A", f.RootName));

        // What an imported class joins comes whole, and the importer does not change that.
        Assert.Contains("C.cAll", Names(new ClassWalk(source, CancellationToken.None).Functions([("a", true)], ScriptSide.Server)));
    }

    [Fact]
    public void Import_then_join_comes_whole()
    {
        // The script imports A and joins B; B joins A, so A comes whole after all.
        var source = new FakeClassSource()
            .Add("A", "public function aPub() {}\nfunction aHidden() {}")
            .Add("B", "join(\"a\");\npublic function b() {}");

        var walk = new ClassWalk(source, CancellationToken.None);
        IReadOnlyList<WalkedFunction> functions = walk.Functions([("A", false), ("B", true)], ScriptSide.Server);

        Assert.Equal(["A.aPub", "B.b", "A.aHidden"], Names(functions));
        Assert.Equal(["A", "B", "B"], functions.Select(f => f.RootName));

        // Joined first, then imported again: whole once, nothing twice.
        var again = new ClassWalk(source, CancellationToken.None);
        Assert.Equal(["A.aPub", "A.aHidden", "B.b"], Names(again.Functions([("A", true), ("B", false)], ScriptSide.Server)));
    }

    [Fact]
    public void Cycle_terminates()
    {
        var source = new FakeClassSource()
            .Add("A", "import B;\njoin(\"A\");\npublic function a() {}")
            .Add("B", "import A;\njoin(\"B\");\njoin(\"a\");\npublic function b() {}");

        var walk = new ClassWalk(source, CancellationToken.None);

        Assert.Equal(["A.a", "B.b"], Names(walk.Functions([("A", false), ("B", false)], ScriptSide.Server)));
        Assert.False(walk.IsTruncated);
    }

    [Fact]
    public void Each_class_is_read_once_per_walk()
    {
        var source = new FakeClassSource()
            .Add("A", "import B;\nimport C;\npublic function a() {}")
            .Add("B", "import C;\npublic function b() {}")
            .Add("C", "import B;\npublic function c() {}");

        var walk = new ClassWalk(source, CancellationToken.None);
        walk.Functions([("A", false), ("b", true)], ScriptSide.Server);
        walk.Functions([("A", false)], ScriptSide.Client);
        walk.Find([("A", false)], ScriptSide.Server, "c");
        walk.Enums(["A", "Missing"]);

        Assert.Equal(["A", "B", "C", "Missing"], source.Asked.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Unreadable_and_missing_contribute_nothing()
    {
        var source = new FakeClassSource()
            .Add("A", "import Locked;\nimport Nowhere;\nimport Slow;\nimport Broken;\njoin(\"\");\npublic function a() {}\nenum E { X }")
            .Unreadable("Locked")
            .Loading("Slow");
        source.Throws = "Broken";

        var walk = new ClassWalk(source, CancellationToken.None);

        Assert.Equal(["A.a"], Names(walk.Functions([("Locked", true), ("A", false), ("Nowhere", true), ("Slow", true), ("Broken", true)], ScriptSide.Server)));
        Assert.Null(walk.Find([("Locked", true), ("Broken", true)], ScriptSide.Server, "a"));
        Assert.Equal(["E"], walk.Enums(["Locked", "A", "Broken", "Slow"]).Select(e => e.Name));
        Assert.False(walk.IsTruncated);
        Assert.False(walk.IsComplete);
        Assert.DoesNotContain(string.Empty, source.Asked);

        // Each kind of unknown class on its own makes the walk incomplete, though it is not truncated.
        foreach (string name in new[] { "Locked", "Nowhere", "Slow", "Broken" })
        {
            var alone = new ClassWalk(source, CancellationToken.None);
            Assert.Null(alone.Find([(name, true)], ScriptSide.Server, "a"));
            Assert.False(alone.IsTruncated, name);
            Assert.False(alone.IsComplete, name);
        }

        var readable = new ClassWalk(new FakeClassSource().Add("A", "public function a() {}"), CancellationToken.None);
        Assert.NotNull(readable.Find([("A", true)], ScriptSide.Server, "a"));
        Assert.True(readable.IsComplete);
    }

    [Fact]
    public void Complete_only_when_every_class_was_seen()
    {
        var full = new FakeClassSource()
            .Add("A", "import B;\npublic function a() {}")
            .Add("B", "join(\"C\");\npublic function b() {}")
            .Add("C", "function c() {}");
        var fullWalk = new ClassWalk(full, CancellationToken.None);
        Assert.Null(fullWalk.Find([("A", false)], ScriptSide.Server, "nothing"));
        Assert.True(fullWalk.IsComplete);

        // A imports B, B joins Locked: nothing found, and the walk says it could not see everything.
        var locked = new FakeClassSource()
            .Add("A", "import B;\npublic function a() {}")
            .Add("B", "join(\"Locked\");\npublic function b() {}")
            .Unreadable("Locked");
        var lockedWalk = new ClassWalk(locked, CancellationToken.None);
        Assert.Null(lockedWalk.Find([("A", false)], ScriptSide.Server, "f"));
        Assert.False(lockedWalk.IsTruncated);
        Assert.False(lockedWalk.IsComplete);

        // Truncated by the depth limit.
        var chain = new FakeClassSource();
        for (int i = 0; i < 10; i++)
        {
            chain.Add("C" + i, $"import C{i + 1};\npublic function f{i}() {{}}");
        }

        var chainWalk = new ClassWalk(chain, CancellationToken.None);
        Assert.Null(chainWalk.Find([("C0", false)], ScriptSide.Server, "f9"));
        Assert.True(chainWalk.IsTruncated);
        Assert.False(chainWalk.IsComplete);

        // A dependency name that can never be asked.
        var odd = new ClassSummary("Odd", [], [], [new string('x', 129)], []);
        var oddWalk = new ClassWalk(new SummarySource(odd), CancellationToken.None);
        Assert.Null(oddWalk.Find([("Odd", true)], ScriptSide.Server, "f"));
        Assert.False(oddWalk.IsComplete);
    }

    private sealed class SummarySource(ClassSummary summary) : IClassSource
    {
        public bool IsListLoaded => true;

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public ClassLookup FindClass(string name) => new(ClassState.Readable, summary.Name, summary);

        public ClassLookup FindWeapon(string name) => FindClass(name);

        public ClassLookup FindNpc(string name) => FindClass(name);
    }

    [Fact]
    public void A_readable_lookup_without_a_summary_contributes_nothing()
    {
        var source = new NullSummarySource();
        var walk = new ClassWalk(source, CancellationToken.None);

        Assert.Empty(walk.Functions([("A", true)], ScriptSide.Server));
        Assert.Empty(walk.Enums(["A"]));
        Assert.False(walk.IsComplete);
    }

    private sealed class NullSummarySource : IClassSource
    {
        public bool IsListLoaded => true;

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public ClassLookup FindClass(string name) => new(ClassState.Readable, name, null);

        public ClassLookup FindWeapon(string name) => FindClass(name);

        public ClassLookup FindNpc(string name) => FindClass(name);
    }

    [Fact]
    public void Limits_truncate()
    {
        // A chain of 100 classes, each importing the next.
        var chain = new FakeClassSource();
        for (int i = 0; i < 100; i++)
        {
            chain.Add("C" + i, $"import C{i + 1};\npublic function f{i}() {{}}");
        }

        var walk = new ClassWalk(chain, CancellationToken.None);
        IReadOnlyList<WalkedFunction> functions = walk.Functions([("C0", false)], ScriptSide.Server);

        Assert.True(walk.IsTruncated);
        Assert.Equal(["C0.f0", "C1.f1", "C2.f2", "C3.f3", "C4.f4"], Names(functions));
        Assert.Null(walk.Find([("C0", false)], ScriptSide.Server, "f5"));

        // A class that imports 100 others: 64 classes are read, itself included.
        var wide = new FakeClassSource();
        var root = new StringBuilder();
        for (int i = 0; i < 100; i++)
        {
            wide.Add("W" + i, $"public function w{i}() {{}}");
            root.Append("import W").Append(i).Append(";\n");
        }

        wide.Add("Root", root.ToString());
        var wideWalk = new ClassWalk(wide, CancellationToken.None);
        Assert.Equal(63, wideWalk.Functions([("Root", false)], ScriptSide.Server).Count);
        Assert.True(wideWalk.IsTruncated);
        Assert.False(wideWalk.IsComplete);
        Assert.Equal(64, wide.Asked.Count);

        // Two classes of 15 000 functions each: 20 000 come.
        var big = new FakeClassSource()
            .Add("Big1", Functions("a", 15_000))
            .Add("Big2", Functions("b", 15_000));
        var bigWalk = new ClassWalk(big, CancellationToken.None);
        Assert.Equal(20_000, bigWalk.Functions([("Big1", true), ("Big2", true)], ScriptSide.Server).Count);
        Assert.True(bigWalk.IsTruncated);
        Assert.False(bigWalk.IsComplete);

        // Within the limits nothing is truncated.
        var small = new ClassWalk(chain, CancellationToken.None);
        small.Functions([("C96", false)], ScriptSide.Server);
        Assert.False(small.IsTruncated);
    }

    private static string Functions(string prefix, int count)
    {
        var text = new StringBuilder();
        for (int i = 0; i < count; i++)
        {
            text.Append("function ").Append(prefix).Append(i).Append("() {}\n");
        }

        return text.ToString();
    }

    [Fact]
    public void Side_filter()
    {
        var source = new FakeClassSource()
            .Add("A", "public function onServer() {}\n//#CLIENTSIDE\npublic function onClient() {}\nfunction hiddenClient() {}");

        var walk = new ClassWalk(source, CancellationToken.None);

        Assert.Equal(["A.onServer"], Names(walk.Functions([("A", true)], ScriptSide.Server)));
        Assert.Equal(["A.onClient", "A.hiddenClient"], Names(walk.Functions([("A", true)], ScriptSide.Client)));
        Assert.Equal(["A.onClient"], Names(walk.Functions([("A", false)], ScriptSide.Client)));
        Assert.Null(walk.Find([("A", true)], ScriptSide.Client, "onServer"));
    }

    [Fact]
    public void Find_returns_class_of_function()
    {
        var source = new FakeClassSource()
            .Add("Shop", "import Money;\njoin(\"Items\");\npublic function open() {}")
            .Add("Money", "public function Pay(amount) {}\nfunction hidden() {}")
            .Add("Items", "function give(item) {}\npublic function pay() {}");

        var walk = new ClassWalk(source, CancellationToken.None);

        WalkedFunction? pay = walk.Find([("shop", false)], ScriptSide.Server, "PAY");
        Assert.NotNull(pay);
        Assert.Equal("Money", pay.ClassName);
        Assert.Equal("shop", pay.RootName);
        Assert.Equal(["amount"], pay.Function.Parameters);

        WalkedFunction? give = walk.Find([("Shop", false)], ScriptSide.Server, "give");
        Assert.Equal("Items", give?.ClassName);

        Assert.Null(walk.Find([("Shop", false)], ScriptSide.Server, "hidden"));
        Assert.Equal("Money", walk.Find([("Money", true)], ScriptSide.Server, "hidden")?.ClassName);
        Assert.Null(walk.Find([("Shop", false)], ScriptSide.Server, "nothing"));
        Assert.Null(walk.Find([("Shop", false)], ScriptSide.Server, null!));
    }

    [Fact]
    public void Enums_come_from_the_roots_and_what_they_bring()
    {
        var source = new FakeClassSource()
            .Add("A", "import B;\nenum First { X }")
            .Add("B", "join(\"A\");\nenum Second { Y }\nprivate function p() {}");

        var walk = new ClassWalk(source, CancellationToken.None);

        Assert.Equal(["First", "Second"], walk.Enums(["a", "B", "A"]).Select(e => e.Name));
    }

    [Fact]
    public void Cancellation_throws_OperationCanceledException()
    {
        var source = new FakeClassSource()
            .Add("A", "import B;\npublic function a() {}")
            .Add("B", "public function b() {}");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var walk = new ClassWalk(source, cancellation.Token);

        Assert.ThrowsAny<OperationCanceledException>(() => walk.Functions([("A", false)], ScriptSide.Server));
        Assert.ThrowsAny<OperationCanceledException>(() => walk.Find([("A", false)], ScriptSide.Server, "b"));
        Assert.ThrowsAny<OperationCanceledException>(() => walk.Enums(["A"]));

        // Cancelled while the source is being asked.
        using var later = new CancellationTokenSource();
        source.OnFind = later.Cancel;
        Assert.ThrowsAny<OperationCanceledException>(() => new ClassWalk(source, later.Token).Functions([("A", false)], ScriptSide.Server));
    }

    [Fact]
    public void Dense_cycles_are_bounded()
    {
        // 64 classes, each importing and joining every one of them.
        var source = new FakeClassSource();
        var all = new StringBuilder();
        for (int i = 0; i < 64; i++)
        {
            all.Append("import K").Append(i).Append(";\njoin(\"K").Append(i).Append("\");\n");
        }

        for (int i = 0; i < 64; i++)
        {
            source.Add("K" + i, all + $"public function k{i}() {{}}\nfunction hidden{i}() {{}}");
        }

        var walk = new ClassWalk(source, CancellationToken.None);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        IReadOnlyList<WalkedFunction> functions = walk.Functions([("K0", false)], ScriptSide.Server);
        watch.Stop();

        Assert.Equal(128, functions.Count);
        Assert.Equal(128, functions.Select(f => f.ClassName + "." + f.Function.Name).Distinct().Count());
        // A bound against an exponential walk of the 64 classes, not a speed measure: 10 s so that a slow, busy CI runner does not fail it.
        Assert.True(watch.ElapsedMilliseconds < 10_000, $"took {watch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void Hostile_inputs_do_not_throw()
    {
        var source = new FakeClassSource().Add("A", "public function a() {}");
        var walk = new ClassWalk(source, CancellationToken.None);

        Assert.Empty(walk.Functions([], ScriptSide.Server));
        Assert.Empty(walk.Functions(null!, ScriptSide.Server));
        Assert.Empty(walk.Enums(null!));
        Assert.Null(walk.Find(null!, ScriptSide.Server, "a"));
        Assert.Equal(["A.a"], Names(walk.Functions([(null!, true), (new string('x', 129), true), ("A", false)], ScriptSide.Server)));
        Assert.DoesNotContain(source.Asked, name => name is null || name.Length > 128);
        Assert.False(walk.IsComplete);
    }

    private static readonly string[] UnsafeNames = ["../x", "C:y", "a/b", "a\\b", "bad\u0001name", "..", "/lead"];

    [Fact]
    public void Unsafe_dependencies_are_never_asked_and_leave_the_walk_incomplete()
    {
        FunctionInfo[] functions = ScriptModel.Build("public function a() {}").Functions.ToArray();
        var source = new FakeClassSource()
            .AddSummary(new ClassSummary("A", functions, [], ["../x", "C:y"], ["a/b", "a\\b", "bad\u0001name", "Safe"]))
            .Add("Safe", "public function s() {}");
        var walk = new ClassWalk(source, CancellationToken.None);
        Assert.Equal(["A.a", "Safe.s"], Names(walk.Functions([("A", true)], ScriptSide.Server)));
        Assert.Equal(["A", "Safe"], source.Asked);
        Assert.False(walk.IsComplete);
        Assert.False(walk.IsTruncated);

        // Find says nothing about a name only an unsafe class could hold.
        var fresh = new ClassWalk(source, CancellationToken.None);
        Assert.Null(fresh.Find([("A", true)], ScriptSide.Server, "missingEverywhere"));
        Assert.False(fresh.IsComplete);
    }

    [Fact]
    public void Unsafe_roots_are_never_asked_and_leave_the_walk_incomplete()
    {
        var source = new FakeClassSource().Add("Safe", "public function s() {}");
        foreach (string name in UnsafeNames)
        {
            var walk = new ClassWalk(source, CancellationToken.None);
            Assert.Null(walk.Find([(name, true)], ScriptSide.Server, "s"));
            Assert.False(walk.IsComplete);
            Assert.Empty(walk.Enums([name]));
        }

        var mixed = new ClassWalk(source, CancellationToken.None);
        Assert.Equal(["Safe.s"], Names(mixed.Functions(UnsafeNames.Select(name => (name, true)).Append(("Safe", false)), ScriptSide.Server)));
        Assert.Equal(["Safe"], source.Asked.Distinct());
        Assert.False(mixed.IsComplete);
    }

    [Fact]
    public void Unsafe_names_do_not_use_the_lookup_budget()
    {
        // 200 unsafe roots and 200 unsafe dependencies are skipped before the 64 lookups are counted: the safe class still comes,
        // and nothing is cut by a limit.
        FunctionInfo[] functions = ScriptModel.Build("public function a() {}").Functions.ToArray();
        string[] unsafeDependencies = Enumerable.Range(0, 200).Select(index => "../d" + index).ToArray();
        var source = new FakeClassSource()
            .AddSummary(new ClassSummary("A", functions, [], unsafeDependencies, ["Safe"]))
            .Add("Safe", "public function s() {}");
        var walk = new ClassWalk(source, CancellationToken.None);
        IEnumerable<(string, bool)> roots = Enumerable.Range(0, 200).Select(index => ("C:r" + index, true)).Append(("A", true));
        Assert.Equal(["A.a", "Safe.s"], Names(walk.Functions(roots, ScriptSide.Server)));
        Assert.Equal(["A", "Safe"], source.Asked);
        Assert.False(walk.IsTruncated);
        Assert.False(walk.IsComplete);
    }

    // Roots that fail while they are read: the walk stops, and what it did not see makes it incomplete.
    private static IEnumerable<(string Name, bool Joined)> FailingRoots()
    {
        yield return ("A", true);
        throw new InvalidOperationException("the roots failed");
    }

    [Fact]
    public void A_failure_outside_the_source_leaves_the_walk_incomplete()
    {
        var source = new FakeClassSource().Add("A", "public function a() {}");

        var functions = new ClassWalk(source, CancellationToken.None);
        Assert.Equal(["A.a"], Names(functions.Functions(FailingRoots(), ScriptSide.Server)));
        Assert.False(functions.IsComplete);

        var find = new ClassWalk(source, CancellationToken.None);
        Assert.Null(find.Find(FailingRoots(), ScriptSide.Server, "missing"));
        Assert.False(find.IsComplete);

        var enums = new ClassWalk(source, CancellationToken.None);
        enums.Enums(FailingRoots().Select(root => root.Name));
        Assert.False(enums.IsComplete);
    }

    [Fact]
    public void A_class_at_the_cap_of_functions_is_not_complete()
    {
        // A model keeps at most 20 000 functions: a class with exactly that many may have had more.
        var functions = Enumerable.Range(0, 20_000)
            .Select(i => new FunctionInfo("f" + i, [], 0, 0, 0, -1, -1, FunctionVisibility.Public, ScriptSide.Server, JsDoc.Empty))
            .ToList();
        var source = new FakeClassSource().AddSummary(new ClassSummary("Full", functions, [], [], []));
        var walk = new ClassWalk(source, CancellationToken.None);
        Assert.Null(walk.Find([("Full", true)], ScriptSide.Server, "absent"));
        Assert.False(walk.IsComplete);

        var below = new FakeClassSource().AddSummary(new ClassSummary("Fewer", functions[..19_999], [], [], []));
        var belowWalk = new ClassWalk(below, CancellationToken.None);
        Assert.Null(belowWalk.Find([("Fewer", true)], ScriptSide.Server, "absent"));
        Assert.True(belowWalk.IsComplete);
    }
}
