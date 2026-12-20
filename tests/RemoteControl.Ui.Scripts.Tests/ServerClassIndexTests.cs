using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using RemoteControl.Protocol.Session;
using RemoteControl.Protocol.Testing;
using RemoteControl.Scripting;
using RemoteControl.Scripting.Intelligence;
using RemoteControl.Scripting.Semantics;
using RemoteControl.Ui.Scripts.Intelligence;
using RemoteControl.Ui.Shell;
using RemoteControl.Ui.TestKit;
using ProtocolKind = RemoteControl.Protocol.Session.ScriptKind;
using ShellKind = RemoteControl.Ui.Shell.ScriptKind;

namespace RemoteControl.Ui.Scripts.Tests;

public sealed class ServerClassIndexTests
{
    private const string Request = nameof(IRcSession.RequestClassScriptAsync);

    /// <summary>An index over a fake session, with a clock the test moves and a count of <see cref="ServerClassIndex.Changed"/>.</summary>
    private sealed class Rig : IDisposable
    {
        public Rig(bool nc = true, bool listLoaded = true, ServerClassIndexOptions? options = null, params string[] classes)
        {
            Fake = NewSession(nc, classes);
            Current = Fake;
            Index = new ServerClassIndex(() => Current, Open, () => Now, options ?? ServerClassIndexOptions.Default);
            Index.Refresh();
            if (listLoaded) Fake.RaiseWeaponList([]);
            Index.Sweep();
            Index.Changed += (_, _) => ChangedCount++;
        }

        public FakeRcSession Fake { get; }

        public IRcSession Current { get; set; }

        public OpenScriptRegistry Open { get; } = new();

        public DateTime Now { get; set; } = new(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);

        public ServerClassIndex Index { get; }

        public int ChangedCount { get; set; }

        public static FakeRcSession NewSession(bool nc = true, params string[] classes)
        {
            var fake = new FakeRcSession { IsNcConnected = nc, IsNcAuthenticated = nc };
            foreach (string name in classes) fake.ClassList.Add(new RcClass(name, string.Empty));
            return fake;
        }

        /// <summary>The requests for a script (not the weapon list the index asks for when it binds late).</summary>
        public static IEnumerable<RecordedCall> ScriptRequests(FakeRcSession fake) =>
            fake.Calls.Where(call => call.Method.StartsWith("Request", StringComparison.Ordinal) && call.Method.EndsWith("ScriptAsync", StringComparison.Ordinal));

        public int Requests(string name) => Fake.CallsTo(Request).Count(call => call.Argument<string>(0) == name);

        public void Advance(TimeSpan time)
        {
            Now += time;
            Index.Sweep();
        }

        public void Dispose() => Index.Dispose();
    }

    [Fact]
    public void Known_class_is_requested_once_and_becomes_readable()
    {
        using var rig = new Rig(classes: "Util");
        ClassLookup first = rig.Index.FindClass("Util");
        Assert.Equal(ClassState.Loading, first.State);
        Assert.Equal("Util", first.ExactName);
        Assert.Equal(1, rig.Requests("Util"));
        Assert.Equal(ClassState.Loading, rig.Index.FindClass("Util").State);
        Assert.Equal(1, rig.Requests("Util"));
        Assert.Equal(0, rig.ChangedCount);

        rig.Fake.RaiseScript(ProtocolKind.Class, "Util", "public function hello() { }");
        Assert.Equal(1, rig.ChangedCount);
        ClassLookup ready = rig.Index.FindClass("Util");
        Assert.Equal(ClassState.Readable, ready.State);
        Assert.Contains(ready.Summary!.Functions, function => function.Name == "hello");
        Assert.Equal(1, rig.Requests("Util"));
        Assert.Equal(1, rig.ChangedCount);
        Assert.Equal(["Util"], rig.Index.ReadClasses().Select(script => script.Name));
        Assert.Equal(DefinitionKind.Class, rig.Index.ReadClasses()[0].Kind);
    }

    [Fact]
    public void Silence_makes_it_unreadable_then_retried_after_expiry()
    {
        using var rig = new Rig(classes: "Locked");
        Assert.Equal(ClassState.Loading, rig.Index.FindClass("Locked").State);
        rig.Advance(TimeSpan.FromSeconds(4));
        Assert.Equal(ClassState.Loading, rig.Index.FindClass("Locked").State);
        Assert.Equal(0, rig.ChangedCount);

        rig.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(1, rig.ChangedCount);
        ClassLookup silent = rig.Index.FindClass("Locked");
        Assert.Equal(ClassState.Unreadable, silent.State);
        Assert.Equal("Locked", silent.ExactName);
        Assert.Null(silent.Summary);
        Assert.Equal(1, rig.Requests("Locked"));

        rig.Advance(TimeSpan.FromMinutes(4));
        Assert.Equal(ClassState.Unreadable, rig.Index.FindClass("Locked").State);
        Assert.Equal(1, rig.Requests("Locked"));

        rig.Advance(TimeSpan.FromMinutes(1.1));
        Assert.Equal(ClassState.Loading, rig.Index.FindClass("Locked").State);
        Assert.Equal(2, rig.Requests("Locked"));
    }

    [Fact]
    public void Name_not_in_loaded_list_is_missing_without_request()
    {
        using var rig = new Rig(classes: "Util");
        Assert.True(rig.Index.IsListLoaded);
        ClassLookup missing = rig.Index.FindClass("Nowhere");
        Assert.Equal(ClassState.Missing, missing.State);
        Assert.False(rig.Fake.WasCalled(Request));
    }

    [Fact]
    public void Missing_answer_carries_the_name_as_asked()
    {
        using var rig = new Rig(classes: "Util");
        ClassLookup missing = rig.Index.FindClass("noWhere");
        Assert.Equal(ClassState.Missing, missing.State);
        Assert.True(missing.IsAnswer);
        Assert.Equal("noWhere", missing.ExactName);
        Assert.Null(missing.Summary);
    }

    [Fact]
    public void Exact_spelling_is_mapped_from_the_list()
    {
        using var rig = new Rig(classes: ["MyClass", "Other"]);
        ClassLookup lookup = rig.Index.FindClass("myclass");
        Assert.Equal(ClassState.Loading, lookup.State);
        Assert.Equal("MyClass", lookup.ExactName);
        Assert.Equal(1, rig.Requests("MyClass"));
        Assert.Equal(0, rig.Requests("myclass"));

        rig.Fake.RaiseScript(ProtocolKind.Class, "MyClass", "function f() { }");
        ClassLookup ready = rig.Index.FindClass("MYCLASS");
        Assert.Equal(ClassState.Readable, ready.State);
        Assert.Equal("MyClass", ready.ExactName);
        Assert.Equal("MyClass", ready.Summary!.Name);
    }

    [Fact]
    public void Default_state_is_not_loaded_until_the_list_arrives()
    {
        using var rig = new Rig(listLoaded: false);
        Assert.False(rig.Index.IsListLoaded);
        Assert.NotEqual(ClassState.Missing, rig.Index.FindClass("Anything").State);
        Assert.NotEqual(ClassState.Missing, rig.Index.FindWeapon("Anything").State);
        Assert.NotEqual(ClassState.Missing, rig.Index.FindNpc("Anything").State);

        rig.Fake.RaiseWeaponList([]);
        Assert.True(rig.Index.IsListLoaded);
        Assert.Equal(ClassState.Missing, rig.Index.FindClass("Other").State);

        // Classes that arrived are not the list: they come one by one at the NC login.
        using var classesOnly = new Rig(listLoaded: false);
        classesOnly.Fake.RaiseClassAdded("First");
        Assert.False(classesOnly.Index.IsListLoaded);

        // With the NC down nothing tells the list was received.
        using var down = new Rig(nc: false, listLoaded: false);
        down.Fake.RaiseWeaponList([]);
        Assert.False(down.Index.IsListLoaded);
    }

    [Fact]
    public void List_not_loaded_requests_with_timeout()
    {
        using var rig = new Rig(listLoaded: false);
        ClassLookup lookup = rig.Index.FindClass("someClass");
        Assert.Equal(ClassState.Loading, lookup.State);
        Assert.Equal("someClass", lookup.ExactName);
        Assert.Equal(1, rig.Requests("someClass"));

        rig.Advance(TimeSpan.FromSeconds(6));
        ClassLookup silent = rig.Index.FindClass("someClass");
        Assert.Equal(ClassState.Unreadable, silent.State);
        Assert.Equal("someClass", silent.ExactName);
    }

    [Fact]
    public void Unsafe_names_are_never_requested()
    {
        using var rig = new Rig(listLoaded: false);
        string[] names = ["../x", "a\\b", "C:x", "x\n", new string('a', 200), string.Empty, "   ", "a/b", "a..b"];
        foreach (string name in names)
        {
            ClassLookup lookup = rig.Index.FindClass(name);
            Assert.Equal(ClassState.Unreadable, lookup.State);
            Assert.Equal(name, lookup.ExactName);
        }

        ClassLookup none = rig.Index.FindClass(null!);
        Assert.Equal(ClassState.Unreadable, none.State);
        Assert.Equal(string.Empty, none.ExactName);
        rig.Index.Prefetch(names);
        rig.Index.Prefetch(null!);
        Assert.Empty(Rig.ScriptRequests(rig.Fake));
    }

    [Fact]
    public void Weapon_name_with_folder_separator_is_allowed_but_not_dotdot()
    {
        using var rig = new Rig();
        rig.Fake.RaiseWeaponList([new RcWeapon("Tools/Bow", string.Empty, string.Empty)]);
        ClassLookup bow = rig.Index.FindWeapon("tools/bow");
        Assert.Equal(ClassState.Loading, bow.State);
        Assert.Equal("Tools/Bow", bow.ExactName);
        Assert.Equal("Tools/Bow", rig.Fake.LastCall(nameof(IRcSession.RequestWeaponScriptAsync))!.Argument<string>(0));

        foreach (string name in new[] { "Tools/../Bow", "/Bow", "Bow/", "Tools//Bow", "C:Bow", "Tools\\Bow" })
        {
            ClassLookup lookup = rig.Index.FindWeapon(name);
            Assert.Equal(ClassState.Unreadable, lookup.State);
            Assert.Equal(name, lookup.ExactName);
        }

        Assert.Single(rig.Fake.CallsTo(nameof(IRcSession.RequestWeaponScriptAsync)));
        Assert.Equal(ClassState.Unreadable, rig.Index.FindClass("Tools/Bow").State);
        Assert.False(rig.Fake.WasCalled(Request));
    }

    [Fact]
    public void Silence_for_a_weapon_is_unreadable_not_missing()
    {
        using var rig = new Rig();
        rig.Fake.RaiseWeaponList([new RcWeapon("Secret", string.Empty, string.Empty)]);
        Assert.Equal(ClassState.Loading, rig.Index.FindWeapon("Secret").State);
        rig.Advance(TimeSpan.FromSeconds(10));
        ClassLookup silent = rig.Index.FindWeapon("Secret");
        Assert.Equal(ClassState.Unreadable, silent.State);
        Assert.Equal("Secret", silent.ExactName);
        Assert.Equal(ClassState.Missing, rig.Index.FindWeapon("Nothing").State);

        // The same for an NPC: silence never reads as missing.
        rig.Fake.RaiseNpcAdded(new RcNpc(7, "Guard", "db", "level.nw", string.Empty));
        Assert.Equal(ClassState.Loading, rig.Index.FindNpc("Guard").State);
        rig.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(ClassState.Unreadable, rig.Index.FindNpc("Guard").State);
    }

    [Fact]
    public void Open_class_uses_live_text_and_is_not_requested()
    {
        using var rig = new Rig(classes: "Util");
        rig.Open.Publish(ProtocolKind.Class, "Util", 0, "public function live() { }");
        ClassLookup lookup = rig.Index.FindClass("util");
        Assert.Equal(ClassState.Readable, lookup.State);
        Assert.Equal("Util", lookup.ExactName);
        Assert.Contains(lookup.Summary!.Functions, function => function.Name == "live");
        rig.Index.Prefetch(["Util", "UTIL"]);
        Assert.False(rig.Fake.WasCalled(Request));

        // A class being created (not in the list yet) that is open is read from its window too.
        rig.Open.Publish(ProtocolKind.Class, "Fresh", 0, "function made() { }");
        Assert.Equal(ClassState.Readable, rig.Index.FindClass("Fresh").State);

        // An open text too large to keep is never requested either.
        rig.Fake.ClassList.Add(new RcClass("Big", string.Empty));
        rig.Open.Publish(ProtocolKind.Class, "Big", 0, new string('x', OpenScriptRegistry.MaxTextLength + 1));
        Assert.False(rig.Open.TryGet(ProtocolKind.Class, "Big", out _));
        Assert.Equal(ClassState.Unreadable, rig.Index.FindClass("Big").State);
        Assert.False(rig.Fake.WasCalled(Request));
    }

    [Fact]
    public void Edit_in_open_class_raises_changed_and_updates_summary()
    {
        using var rig = new Rig(classes: "Util");
        rig.Open.Publish(ProtocolKind.Class, "Util", 0, "public function first() { }");
        Assert.Equal(1, rig.ChangedCount);
        Assert.Contains(rig.Index.FindClass("Util").Summary!.Functions, function => function.Name == "first");

        rig.Open.Publish(ProtocolKind.Class, "Util", 0, "public function second() { }");
        Assert.Equal(2, rig.ChangedCount);
        IReadOnlyList<FunctionInfo> functions = rig.Index.FindClass("Util").Summary!.Functions;
        Assert.Contains(functions, function => function.Name == "second");
        Assert.DoesNotContain(functions, function => function.Name == "first");

        var walk = new ClassWalk(rig.Index, CancellationToken.None);
        Assert.NotNull(walk.Find([("Util", false)], ScriptSide.Server, "second"));
        Assert.False(rig.Fake.WasCalled(Request));
    }

    [Fact]
    public void Closed_window_returns_to_server_text()
    {
        using var rig = new Rig(classes: "Util");
        rig.Open.Publish(ProtocolKind.Class, "Util", 0, "public function mine() { }");
        Assert.Contains(rig.Index.FindClass("Util").Summary!.Functions, function => function.Name == "mine");

        rig.Open.Remove(ProtocolKind.Class, "Util", 0);
        Assert.Equal(2, rig.ChangedCount);
        Assert.Equal(ClassState.Loading, rig.Index.FindClass("Util").State);
        Assert.Equal(1, rig.Requests("Util"));
        rig.Fake.RaiseScript(ProtocolKind.Class, "Util", "public function theirs() { }");
        IReadOnlyList<FunctionInfo> functions = rig.Index.FindClass("Util").Summary!.Functions;
        Assert.Contains(functions, function => function.Name == "theirs");
        Assert.DoesNotContain(functions, function => function.Name == "mine");

        // The server's text kept while a window had the class open comes back without a new request.
        rig.Open.Publish(ProtocolKind.Class, "Util", 0, "public function again() { }");
        rig.Open.Remove(ProtocolKind.Class, "Util", 0);
        Assert.Contains(rig.Index.FindClass("Util").Summary!.Functions, function => function.Name == "theirs");
        Assert.Equal(1, rig.Requests("Util"));
    }

    [Fact]
    public void Late_answer_after_timeout_is_applied_when_it_arrives()
    {
        using var rig = new Rig(classes: "Slow");
        rig.Index.FindClass("Slow");
        rig.Advance(TimeSpan.FromSeconds(6));
        Assert.Equal(ClassState.Unreadable, rig.Index.FindClass("Slow").State);
        Assert.Equal(1, rig.ChangedCount);

        rig.Fake.RaiseScript(ProtocolKind.Class, "Slow", "function late() { }");
        Assert.Equal(2, rig.ChangedCount);
        ClassLookup lookup = rig.Index.FindClass("Slow");
        Assert.Equal(ClassState.Readable, lookup.State);
        Assert.Contains(lookup.Summary!.Functions, function => function.Name == "late");
    }

    [Fact]
    public void Answer_for_other_class_is_ignored_by_the_wrong_entry()
    {
        using var rig = new Rig(classes: ["Wanted", "Other"]);
        rig.Index.FindClass("Wanted");
        rig.Fake.RaiseScript(ProtocolKind.Class, "Other", "function other() { }");
        rig.Fake.RaiseScript(ProtocolKind.Weapon, "Wanted", "function weapon() { }");
        rig.Fake.RaiseScript(ProtocolKind.Npc, "Wanted", "function npc() { }", id: 3);
        Assert.Equal(ClassState.Loading, rig.Index.FindClass("Wanted").State);
        Assert.Equal(0, rig.ChangedCount);

        // The other class's text the session holds is used without a request.
        ClassLookup other = rig.Index.FindClass("Other");
        Assert.Equal(ClassState.Readable, other.State);
        Assert.Equal(0, rig.Requests("Other"));
    }

    [Fact]
    public void Reconnect_clears_and_ignores_old_session_answers()
    {
        using var rig = new Rig(classes: ["Util", "Old"]);
        rig.Index.FindClass("Util");
        rig.Fake.RaiseScript(ProtocolKind.Class, "Old", "function old() { }");
        rig.Index.FindClass("Old");
        Assert.Equal(ClassState.Readable, rig.Index.FindClass("Old").State);
        int changed = rig.ChangedCount;

        FakeRcSession next = Rig.NewSession(classes: ["Util", "New"]);
        next.RaiseWeaponList([]);
        rig.Current = next;
        rig.Index.Refresh();
        Assert.Equal(changed + 1, rig.ChangedCount);
        Assert.False(rig.Index.IsListLoaded);
        Assert.True(next.WasCalled(nameof(IRcSession.RequestWeaponListAsync)));
        next.RaiseWeaponList([]);

        rig.Fake.RaiseScript(ProtocolKind.Class, "Util", "function stale() { }");
        Assert.Equal(changed + 1, rig.ChangedCount);
        Assert.Equal(ClassState.Missing, rig.Index.FindClass("Old").State);
        Assert.Equal(ClassState.Loading, rig.Index.FindClass("Util").State);
        Assert.Single(next.CallsTo(Request));
        Assert.Empty(rig.Index.ReadClasses());

        // A change of account on the same object is a new session too.
        next.RaiseScript(ProtocolKind.Class, "Util", "function fresh() { }");
        Assert.Equal(ClassState.Readable, rig.Index.FindClass("Util").State);
        next.Account = "Someone";
        Assert.NotEqual(ClassState.Missing, rig.Index.FindClass("Old").State);
        Assert.Equal(ClassState.Loading, rig.Index.FindClass("New").State);
        Assert.Empty(rig.Index.ReadClasses());
    }

    [Fact]
    public void NC_down_requests_nothing()
    {
        using var rig = new Rig(nc: false, classes: "Util");
        ClassLookup lookup = rig.Index.FindClass("Util");
        Assert.Equal(ClassState.Unreadable, lookup.State);
        Assert.Equal("Util", lookup.ExactName);
        rig.Fake.WeaponList.Add(new RcWeapon("Bow", string.Empty, string.Empty));
        rig.Fake.NpcList.Add(new RcNpc(2, "Shop", "db", "a.nw", string.Empty));
        Assert.Equal(ClassState.Unreadable, rig.Index.FindWeapon("Bow").State);
        Assert.Equal(ClassState.Unreadable, rig.Index.FindNpc("Shop").State);
        rig.Index.Prefetch(["Util"]);
        Assert.Empty(Rig.ScriptRequests(rig.Fake));

        rig.Fake.RaiseNcConnected();
        Assert.Equal(1, rig.ChangedCount);
        Assert.Equal(ClassState.Loading, rig.Index.FindClass("Util").State);
        Assert.Equal(1, rig.Requests("Util"));

        // The NC going down forgets what was in flight, so it is asked again when the NC is back.
        rig.Fake.RaiseNcDisconnected();
        Assert.Equal(ClassState.Unreadable, rig.Index.FindClass("Util").State);
        rig.Fake.RaiseNcConnected();
        Assert.Equal(ClassState.Loading, rig.Index.FindClass("Util").State);
        Assert.Equal(2, rig.Requests("Util"));
    }

    [Fact]
    public void Concurrent_limit_queues()
    {
        using var rig = new Rig(classes: ["A", "B", "C", "D", "E"]);
        foreach (string name in new[] { "A", "B", "C", "D", "E" }) Assert.Equal(ClassState.Loading, rig.Index.FindClass(name).State);
        Assert.Equal(["A", "B", "C"], rig.Fake.CallsTo(Request).Select(call => call.Argument<string>(0)));

        rig.Fake.RaiseScript(ProtocolKind.Class, "B", "function b() { }");
        Assert.Equal(["A", "B", "C", "D"], rig.Fake.CallsTo(Request).Select(call => call.Argument<string>(0)));

        rig.Advance(TimeSpan.FromSeconds(6));
        Assert.Equal(["A", "B", "C", "D", "E"], rig.Fake.CallsTo(Request).Select(call => call.Argument<string>(0)));
        Assert.Equal(ClassState.Unreadable, rig.Index.FindClass("A").State);
        Assert.Equal(ClassState.Loading, rig.Index.FindClass("E").State);

        // A queued class that arrives for another reason is taken and never asked.
        using var queued = new Rig(classes: ["A", "B", "C", "D"]);
        foreach (string name in new[] { "A", "B", "C", "D" }) queued.Index.FindClass(name);
        queued.Fake.RaiseScript(ProtocolKind.Class, "D", "function d() { }");
        Assert.Equal(ClassState.Readable, queued.Index.FindClass("D").State);
        queued.Fake.RaiseScript(ProtocolKind.Class, "A", "function a() { }");
        Assert.Equal(0, queued.Requests("D"));
    }

    [Fact]
    public void Huge_text_is_unavailable()
    {
        using var rig = new Rig(classes: "Huge");
        rig.Index.FindClass("Huge");
        string huge = "function f() { }" + new string('/', ServerClassIndexOptions.Default.MaxTextBytes);
        rig.Fake.RaiseScript(ProtocolKind.Class, "Huge", huge);
        Assert.Equal(1, rig.ChangedCount);
        ClassLookup lookup = rig.Index.FindClass("Huge");
        Assert.Equal(ClassState.Unreadable, lookup.State);
        Assert.Null(lookup.Summary);
        Assert.Empty(rig.Index.ReadClasses());

        // After the pause the session's huge text is not taken and not asked again.
        rig.Advance(TimeSpan.FromMinutes(6));
        Assert.Equal(ClassState.Unreadable, rig.Index.FindClass("Huge").State);
        Assert.Equal(1, rig.Requests("Huge"));
    }

    [Fact]
    public void Garbage_text_does_not_throw()
    {
        string[] texts =
        [
            new string('{', 10_000),
            "function f( { \"unterminated",
            "/* never closed",
            "\0\u0001￿\uD800 import ; join( ; function",
            string.Concat(Enumerable.Repeat("import A; join(\"B\"); ", 5000)),
        ];
        using var rig = new Rig(classes: ["G0", "G1", "G2", "G3", "G4"]);
        for (int index = 0; index < texts.Length; index++)
        {
            string name = "G" + index;
            rig.Index.FindClass(name);
            rig.Fake.RaiseScript(ProtocolKind.Class, name, texts[index]);
            ClassLookup lookup = rig.Index.FindClass(name);
            Assert.True(lookup.IsAnswer);
            Assert.True(lookup.State is ClassState.Readable or ClassState.Unreadable);
        }

        var walk = new ClassWalk(rig.Index, CancellationToken.None);
        walk.Functions([("G4", true)], ScriptSide.Server);
        rig.Index.Prefetch(["G4"]);
    }

    [Fact]
    public void Weapon_and_npc_lookup_by_name()
    {
        using var rig = new Rig();
        rig.Fake.RaiseWeaponList([new RcWeapon("Sword", string.Empty, string.Empty)]);
        rig.Fake.RaiseNpcAdded(new RcNpc(12, "Shop", "db", "shop.nw", string.Empty));

        Assert.Equal(ClassState.Loading, rig.Index.FindWeapon("sword").State);
        Assert.Equal("Sword", rig.Fake.LastCall(nameof(IRcSession.RequestWeaponScriptAsync))!.Argument<string>(0));
        rig.Fake.RaiseScript(ProtocolKind.Weapon, "Sword", "function onSwing() { }");
        ClassLookup weapon = rig.Index.FindWeapon("Sword");
        Assert.Equal(ClassState.Readable, weapon.State);
        Assert.Equal("Sword", weapon.ExactName);
        Assert.Contains(weapon.Summary!.Functions, function => function.Name == "onSwing");

        ClassLookup npc = rig.Index.FindNpc("shop");
        Assert.Equal(ClassState.Loading, npc.State);
        Assert.Equal("Shop", npc.ExactName);
        Assert.Equal(12, rig.Fake.LastCall(nameof(IRcSession.RequestNpcScriptAsync))!.Argument<int>(0));
        rig.Fake.RaiseScript(ProtocolKind.Npc, "Shop", "function onBuy() { }", id: 12);
        npc = rig.Index.FindNpc("Shop");
        Assert.Equal(ClassState.Readable, npc.State);
        Assert.Contains(npc.Summary!.Functions, function => function.Name == "onBuy");

        // An open weapon or NPC is read from its window, never requested.
        rig.Fake.ClearCalls();
        rig.Fake.WeaponList.Add(new RcWeapon("Bow", string.Empty, string.Empty));
        rig.Open.Publish(ProtocolKind.Weapon, "Bow", 0, "function shoot() { }");
        rig.Fake.RaiseNpcAdded(new RcNpc(13, "Bank", "db", "bank.nw", string.Empty));
        rig.Open.Publish(ProtocolKind.Npc, "Bank", 13, "function deposit() { }");
        Assert.Contains(rig.Index.FindWeapon("bow").Summary!.Functions, function => function.Name == "shoot");
        Assert.Contains(rig.Index.FindNpc("Bank").Summary!.Functions, function => function.Name == "deposit");
        Assert.Empty(Rig.ScriptRequests(rig.Fake));
    }

    [Fact]
    public void Npc_not_in_list_is_missing()
    {
        using var rig = new Rig();
        rig.Fake.RaiseNpcAdded(new RcNpc(1, "Known", "db", "a.nw", string.Empty));
        ClassLookup lookup = rig.Index.FindNpc("Unknown");
        Assert.Equal(ClassState.Missing, lookup.State);
        Assert.Equal("Unknown", lookup.ExactName);
        Assert.False(rig.Fake.WasCalled(nameof(IRcSession.RequestNpcScriptAsync)));

        // Without the list an NPC cannot be asked for (it is asked by id): unreadable, never missing.
        using var unloaded = new Rig(listLoaded: false);
        Assert.Equal(ClassState.Unreadable, unloaded.Index.FindNpc("Unknown").State);
        Assert.False(unloaded.Fake.WasCalled(nameof(IRcSession.RequestNpcScriptAsync)));
    }

    [Fact]
    public void Every_answer_has_an_exact_name()
    {
        using var rig = new Rig(classes: ["Util", "Locked"]);
        rig.Fake.RaiseWeaponList([new RcWeapon("Bow", string.Empty, string.Empty)]);
        rig.Open.Publish(ProtocolKind.Class, "Open", 0, "function o() { }");
        rig.Index.FindClass("Util");
        rig.Fake.RaiseScript(ProtocolKind.Class, "Util", "function u() { }");
        rig.Index.FindClass("Locked");
        rig.Advance(TimeSpan.FromSeconds(6));
        string?[] names = [null, string.Empty, "Util", "util", "Locked", "Open", "Missing", "../x", new string('n', 300), "Bow", "Shop"];
        foreach (string? name in names)
        {
            foreach (ClassLookup lookup in new[] { rig.Index.FindClass(name!), rig.Index.FindWeapon(name!), rig.Index.FindNpc(name!) })
            {
                Assert.True(lookup.IsAnswer);
                Assert.NotNull(lookup.ExactName);
                Assert.Equal(lookup.State == ClassState.Readable, lookup.Summary is not null);
            }
        }

        rig.Index.Dispose();
        Assert.True(rig.Index.FindClass("Util").IsAnswer);
        Assert.Equal(ClassState.Unreadable, rig.Index.FindClass("Util").State);
    }

    [Fact]
    public void Dispose_unsubscribes()
    {
        var rig = new Rig(classes: "Util");
        rig.Index.FindClass("Util");
        rig.Index.Dispose();
        rig.Index.Dispose();
        rig.Fake.RaiseScript(ProtocolKind.Class, "Util", "function f() { }");
        rig.Fake.RaiseClassAdded("New");
        rig.Fake.RaiseNcDisconnected();
        rig.Fake.RaiseNcConnected();
        rig.Open.Publish(ProtocolKind.Class, "Util", 0, "function g() { }");
        rig.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(0, rig.ChangedCount);
        Assert.Equal(ClassState.Unreadable, rig.Index.FindClass("Util").State);
        Assert.False(rig.Index.IsListLoaded);
        Assert.Empty(rig.Index.ReadClasses());
        rig.Index.Prefetch(["Util"]);
        Assert.Single(rig.Fake.CallsTo(Request));
    }

    [Fact]
    public async Task Snapshot_answers_off_the_ui_thread_and_names_what_it_could_not()
    {
        using var rig = new Rig(classes: ["Util", "Later"]);
        rig.Index.FindClass("Util");
        rig.Fake.RaiseScript(ProtocolKind.Class, "Util", "public function u() { }");
        ClassIndexSnapshot snapshot = rig.Index.Snapshot();
        Assert.Same(snapshot, rig.Index.Snapshot());

        (ClassLookup util, ClassLookup later, ClassLookup missing, bool loaded) = await Task.Run(() =>
            (snapshot.FindClass("util"), snapshot.FindClass("Later"), snapshot.FindClass("Nope"), snapshot.IsListLoaded));
        Assert.Equal(ClassState.Readable, util.State);
        Assert.Equal(ClassState.Loading, later.State);
        Assert.Equal("Later", later.ExactName);
        Assert.Equal(ClassState.Missing, missing.State);
        Assert.True(loaded);
        Assert.Equal(0, rig.Requests("Later"));

        rig.Index.RequestMissing(snapshot);
        Assert.Equal(1, rig.Requests("Later"));
        Assert.NotSame(snapshot, rig.Index.Snapshot());
        rig.Index.RequestMissing(snapshot);
        Assert.Equal(1, rig.Requests("Later"));
    }

    [Fact]
    public void Prefetch_asks_for_the_classes_and_what_read_ones_bring()
    {
        using var rig = new Rig(classes: ["Base", "Dep", "Deeper"]);
        rig.Index.Prefetch(["Base", "base"]);
        Assert.Equal(1, rig.Requests("Base"));
        rig.Fake.RaiseScript(ProtocolKind.Class, "Base", "import Dep; function b() { }");
        rig.Index.FindClass("Base");
        rig.Index.Prefetch(["Base"]);
        Assert.Equal(1, rig.Requests("Dep"));
        Assert.Equal(1, rig.Requests("Base"));
    }

    [AvaloniaFact]
    public void Changed_is_raised_on_the_ui_thread_only_once_per_change()
    {
        var registry = new OpenScriptRegistry();
        var raised = new List<(ProtocolKind Kind, string Name, bool OnUiThread)>();
        registry.Changed += (_, change) => raised.Add((change.Kind, change.Name, Dispatcher.UIThread.CheckAccess()));
        registry.Publish(ProtocolKind.Class, "Util", 0, "function a() { }");
        registry.Publish(ProtocolKind.Class, "util", 0, "function a() { }");
        registry.Publish(ProtocolKind.Class, "Util", 0, "function b() { }");
        registry.Remove(ProtocolKind.Class, "UTIL", 0);
        registry.Remove(ProtocolKind.Class, "Util", 0);
        Assert.Equal(3, raised.Count);
        Assert.All(raised, item => Assert.True(item.OnUiThread));

        using var rig = new Rig(classes: "Util");
        bool onUiThread = false;
        rig.Index.Changed += (_, _) => onUiThread = Dispatcher.UIThread.CheckAccess();
        rig.Index.FindClass("Util");
        rig.Fake.RaiseScript(ProtocolKind.Class, "Util", "function a() { }");
        rig.Fake.RaiseScript(ProtocolKind.Class, "Util", "function a() { }");
        Assert.Equal(1, rig.ChangedCount);
        Assert.True(onUiThread);

        // A burst of list changes is told once, at the next sweep.
        for (int index = 0; index < 50; index++) rig.Fake.RaiseClassAdded("Added" + index);
        Assert.Equal(1, rig.ChangedCount);
        rig.Index.Sweep();
        rig.Index.Sweep();
        Assert.Equal(2, rig.ChangedCount);
    }

    [Fact]
    public void Registry_is_bounded()
    {
        var registry = new OpenScriptRegistry();
        for (int index = 0; index < OpenScriptRegistry.MaxEntries + 10; index++) registry.Publish(ProtocolKind.Class, "C" + index, 0, "function f() { }");
        Assert.Equal(OpenScriptRegistry.MaxEntries, registry.All().Count);
        Assert.True(registry.TryGet(ProtocolKind.Class, "c0", out string first));
        Assert.Equal("function f() { }", first);
        Assert.False(registry.TryGet(ProtocolKind.Class, "C" + OpenScriptRegistry.MaxEntries, out _));

        // An entry that is open keeps changing even when the registry is full.
        registry.Publish(ProtocolKind.Class, "C1", 0, "function g() { }");
        Assert.True(registry.TryGet(ProtocolKind.Class, "C1", out string changed));
        Assert.Equal("function g() { }", changed);

        // Text over the limit is not kept, but the script stays known as open.
        registry.Publish(ProtocolKind.Class, "C2", 0, new string('x', OpenScriptRegistry.MaxTextLength + 1));
        Assert.False(registry.TryGet(ProtocolKind.Class, "C2", out _));
        Assert.DoesNotContain(registry.All(), script => script.Name == "C2");
        Assert.True(registry.IsOpen(ProtocolKind.Class, "C2"));

        // Kinds and NPC ids are kept apart; empty names and null texts are refused without throwing.
        var other = new OpenScriptRegistry();
        other.Publish(ProtocolKind.Weapon, "Same", 0, "weapon");
        other.Publish(ProtocolKind.Class, "Same", 0, "class");
        other.Publish(ProtocolKind.Npc, "Same", 4, "npc");
        other.Publish(ProtocolKind.Class, string.Empty, 0, "nothing");
        other.Publish(ProtocolKind.Class, null!, 0, "nothing");
        other.Publish(ProtocolKind.Class, "NullText", 0, null!);
        Assert.Equal(3, other.All().Count);
        Assert.True(other.TryGet(ProtocolKind.Weapon, "same", out string weapon));
        Assert.Equal("weapon", weapon);
        Assert.True(other.TryGet(ProtocolKind.Npc, "Same", out string npc));
        Assert.Equal("npc", npc);
        Assert.Contains(other.All(), script => script.Kind == DefinitionKind.Npc && script.Text == "npc");
    }

    [Fact]
    public void Game_names_come_from_the_session()
    {
        var fake = new FakeRcSession();
        fake.PlayerList.Add(new RcPlayer(1, "acc", "Nick", "a.nw", PlayerListCategory.None, 0, "Comm", new Dictionary<int, string>()));
        fake.PlayerList.Add(new RcPlayer(2, "irc:chan", "Chan", string.Empty, PlayerListCategory.None, 0, string.Empty, new Dictionary<int, string>()));
        fake.WeaponList.Add(new RcWeapon("Bow", string.Empty, string.Empty));
        fake.NpcList.Add(new RcNpc(3, "Shop", "db", "a.nw", string.Empty));
        fake.LevelList.Add(new RcLevel("start.nw"));
        var names = new SessionGameNames(() => fake);
        Assert.Equal([new Scripting.OnlinePlayer("acc", "Nick", "Comm")], names.Players);
        Assert.Equal(["Bow"], names.Weapons);
        Assert.Equal(["Shop"], names.Npcs);
        Assert.Equal(["start.nw"], names.Levels);
        IGameNames frozen = names.Snapshot();
        fake.WeaponList.Clear();
        Assert.Empty(names.Weapons);
        Assert.Equal(["Bow"], frozen.Weapons);

        var broken = new SessionGameNames(() => throw new InvalidOperationException("no session"));
        Assert.Empty(broken.Players);
        Assert.Empty(broken.Weapons);
        Assert.Empty(broken.Snapshot().Levels);
    }

    [AvaloniaFact]
    public void Class_text_is_never_written_to_disk()
    {
        const string marker = "zz_class_text_marker_9431";
        string folder = Path.Combine(Path.GetTempPath(), "rc-index-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string previous = Environment.CurrentDirectory;
        using TestSession test = Helpers.Session();
        try
        {
            Environment.CurrentDirectory = folder;
            test.Fake.ClassList.Add(new RcClass("Secret", string.Empty));
            test.Fake.RaiseWeaponList([]);
            ScriptsSession scripts = ScriptsSession.For(test.Context);
            Assert.Equal(ClassState.Loading, scripts.ClassIndex.FindClass("Secret").State);
            test.Fake.RaiseScript(ProtocolKind.Class, "Secret", "public function " + marker + "() { }");
            ClassLookup lookup = scripts.ClassIndex.FindClass("Secret");
            Assert.Contains(lookup.Summary!.Functions, function => function.Name == marker);
            Assert.Single(scripts.ClassIndex.ReadClasses());
            TestUi.Settle();

            Assert.Empty(Directory.EnumerateFileSystemEntries(folder));
            foreach (string file in Directory.EnumerateFiles(test.Environment.Root, "*", SearchOption.AllDirectories))
                Assert.DoesNotContain(marker, File.ReadAllText(file));
        }
        finally
        {
            Environment.CurrentDirectory = previous;
            Directory.Delete(folder, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task Open_class_window_edits_reach_the_dependent_summary()
    {
        using TestSession test = Helpers.Session();
        test.Fake.ClassList.Add(new RcClass("Util", string.Empty));
        test.Fake.RaiseWeaponList([]);
        ScriptsSession scripts = ScriptsSession.For(test.Context);
        int changed = 0;
        scripts.ClassIndex.Changed += (_, _) => changed++;

        EditorWindow window = Helpers.OpenEditor(test, new ScriptRequest(ShellKind.Class, "Util"));
        test.Fake.RaiseScript(ProtocolKind.Class, "Util", "public function first() { }");
        TestUi.Settle();
        Assert.True(scripts.OpenScripts.TryGet(ProtocolKind.Class, "Util", out string published));
        Assert.Equal("public function first() { }", published);
        int requests = test.Fake.CallsTo(Request).Count;

        window.Editor.ReplaceText("public function first() { }\npublic function added() { }");
        await TestUi.WaitUntilAsync(() => scripts.OpenScripts.TryGet(ProtocolKind.Class, "Util", out string text) && text.Contains("added", StringComparison.Ordinal), what: "the live text");
        Assert.True(changed >= 2);
        var walk = new ClassWalk(scripts.ClassIndex, CancellationToken.None);
        Assert.NotNull(walk.Find([("util", false)], ScriptSide.Server, "added"));
        Assert.Equal(requests, test.Fake.CallsTo(Request).Count);

        window.Close();
        TestUi.Settle();
        Assert.False(scripts.OpenScripts.TryGet(ProtocolKind.Class, "Util", out _));
        ClassLookup back = scripts.ClassIndex.FindClass("Util");
        Assert.Equal(ClassState.Readable, back.State);
        Assert.DoesNotContain(back.Summary!.Functions, function => function.Name == "added");
    }

    [Fact]
    public void A_partial_class_list_is_never_loaded()
    {
        using var rig = new Rig(listLoaded: false);
        rig.Fake.RaiseClassAdded("First");
        rig.Fake.RaiseClassAdded("Second");
        rig.Fake.RaiseNpcAdded(new RcNpc(1, "Guard", "db", "a.nw", string.Empty));
        Assert.False(rig.Index.IsListLoaded);
        Assert.False(rig.Index.Snapshot().IsListLoaded);
        foreach (ClassLookup lookup in new[] { rig.Index.FindClass("NotYet"), rig.Index.Snapshot().FindClass("NotYetEither") })
        {
            Assert.True(lookup.State is ClassState.Loading or ClassState.Unreadable);
            Assert.False(string.IsNullOrEmpty(lookup.ExactName));
        }

        Assert.Equal(ClassState.Unreadable, rig.Index.FindNpc("Other").State);

        // The weapon-list answer comes after every class of the login.
        rig.Fake.RaiseWeaponList([]);
        Assert.True(rig.Index.IsListLoaded);
        Assert.Equal(ClassState.Missing, rig.Index.FindClass("Unknown").State);
        Assert.Equal(ClassState.Missing, rig.Index.FindNpc("Other").State);

        // NC down, then a new login whose list is still arriving: not loaded again.
        rig.Fake.RaiseNcDisconnected();
        Assert.False(rig.Index.IsListLoaded);
        rig.Fake.RaiseNcConnected();
        rig.Fake.RaiseClassAdded("Third");
        Assert.False(rig.Index.IsListLoaded);
        Assert.NotEqual(ClassState.Missing, rig.Index.FindClass("Fourth").State);
        rig.Fake.RaiseWeaponList([]);
        Assert.True(rig.Index.IsListLoaded);
        Assert.Equal(ClassState.Missing, rig.Index.FindClass("Nope").State);
    }

    [Fact]
    public void A_late_bind_asks_for_the_list_instead_of_guessing()
    {
        FakeRcSession fake = Rig.NewSession(classes: ["Util"]);
        fake.RaiseWeaponList([new RcWeapon("Bow", string.Empty, string.Empty)]);
        using var index = new ServerClassIndex(() => fake, new OpenScriptRegistry(), () => DateTime.UtcNow, ServerClassIndexOptions.Default);
        Assert.False(index.IsListLoaded);
        Assert.NotEqual(ClassState.Missing, index.FindClass("Other").State);
        Assert.Single(fake.CallsTo(nameof(IRcSession.RequestWeaponListAsync)));
        fake.RaiseWeaponList([new RcWeapon("Bow", string.Empty, string.Empty)]);
        Assert.True(index.IsListLoaded);
        Assert.Equal(ClassState.Missing, index.FindClass("Other").State);
    }

    [Fact]
    public void Cleared_weapons_are_not_missing()
    {
        using var rig = new Rig();
        rig.Fake.RaiseWeaponList([new RcWeapon("Sword", string.Empty, string.Empty), new RcWeapon("Bow", string.Empty, string.Empty)]);
        Assert.Equal(ClassState.Missing, rig.Index.FindWeapon("Nope").State);
        rig.Fake.ClearCalls();

        // The RC's "clear weapons" empties the list without an event; a weapon read afterwards comes back alone.
        rig.Fake.WeaponList.Clear();
        Assert.Equal(ClassState.Loading, rig.Index.FindWeapon("Axe").State);
        Assert.Equal("Axe", rig.Fake.LastCall(nameof(IRcSession.RequestWeaponScriptAsync))!.Argument<string>(0));
        rig.Fake.RaiseScript(ProtocolKind.Weapon, "Axe", "function chop() { }");
        Assert.Equal(["Axe"], rig.Fake.WeaponList.Select(weapon => weapon.Name));
        Assert.Equal(ClassState.Readable, rig.Index.FindWeapon("Axe").State);
        foreach (ClassLookup lookup in new[] { rig.Index.FindWeapon("Nope"), rig.Index.Snapshot().FindWeapon("Nope"), rig.Index.FindWeapon("Bow") })
        {
            Assert.True(lookup.State is ClassState.Loading or ClassState.Unreadable);
            Assert.False(string.IsNullOrEmpty(lookup.ExactName));
        }

        // The list is asked for again once for this break, not at every lookup.
        Assert.Single(rig.Fake.CallsTo(nameof(IRcSession.RequestWeaponListAsync)));

        // The next list answer makes the weapons whole again.
        rig.Fake.RaiseWeaponList([new RcWeapon("Sword", string.Empty, string.Empty), new RcWeapon("Bow", string.Empty, string.Empty), new RcWeapon("Axe", string.Empty, string.Empty)]);
        Assert.Equal(ClassState.Missing, rig.Index.FindWeapon("Nope").State);

        // A second break asks once more.
        rig.Fake.WeaponList.RemoveAll(weapon => weapon.Name == "Bow");
        Assert.NotEqual(ClassState.Missing, rig.Index.FindWeapon("Nope").State);
        Assert.NotEqual(ClassState.Missing, rig.Index.FindWeapon("Other").State);
        Assert.Equal(2, rig.Fake.CallsTo(nameof(IRcSession.RequestWeaponListAsync)).Count);
    }

    [Fact]
    public void A_weapon_added_after_the_list_keeps_it_loaded()
    {
        using var rig = new Rig();
        rig.Fake.RaiseWeaponList([new RcWeapon("Sword", string.Empty, string.Empty)]);
        rig.Fake.ClearCalls();
        rig.Fake.RaiseScript(ProtocolKind.Weapon, "NewOne", "function f() { }");
        Assert.Equal(ClassState.Missing, rig.Index.FindWeapon("Nope").State);
        Assert.False(rig.Fake.WasCalled(nameof(IRcSession.RequestWeaponListAsync)));
    }

    [Fact]
    public void A_broken_weapon_list_is_not_asked_for_with_the_nc_down()
    {
        using var rig = new Rig();
        rig.Fake.RaiseWeaponList([new RcWeapon("Sword", string.Empty, string.Empty)]);
        rig.Fake.ClearCalls();
        rig.Fake.IsNcAuthenticated = false;
        rig.Fake.WeaponList.Clear();
        Assert.NotEqual(ClassState.Missing, rig.Index.FindWeapon("Nope").State);
        rig.Index.Sweep();
        Assert.False(rig.Fake.WasCalled(nameof(IRcSession.RequestWeaponListAsync)));
    }

    [Fact]
    public void Request_missing_tells_once_when_an_answer_changed()
    {
        using var rig = new Rig(classes: ["A", "B", "C", "E"]);
        rig.Fake.ClassList[0] = new RcClass("A", "public function a() { }");
        ClassIndexSnapshot first = rig.Index.Snapshot();
        Assert.Equal(ClassState.Loading, first.FindClass("A").State);
        Assert.Equal(ClassState.Loading, first.FindClass("B").State);
        rig.Index.RequestMissing(first);
        Assert.Equal(1, rig.ChangedCount);
        Assert.Equal(ClassState.Readable, rig.Index.Snapshot().FindClass("A").State);
        Assert.Equal(0, rig.Requests("A"));
        Assert.Equal(1, rig.Requests("B"));

        // A send that fails at once makes it unreadable: told too.
        rig.Fake.SendResult = false;
        ClassIndexSnapshot second = rig.Index.Snapshot();
        second.FindClass("C");
        rig.Index.RequestMissing(second);
        Assert.Equal(2, rig.ChangedCount);
        Assert.Equal(ClassState.Unreadable, rig.Index.FindClass("C").State);

        // Nothing other than the snapshot said: nothing told.
        rig.Fake.SendResult = true;
        ClassIndexSnapshot third = rig.Index.Snapshot();
        third.FindClass("E");
        rig.Index.RequestMissing(third);
        Assert.Equal(2, rig.ChangedCount);
        Assert.Equal(1, rig.Requests("E"));
    }

    [Fact]
    public void Texts_too_large_to_analyse_are_not_readable()
    {
        // 200 000 euro signs: far fewer characters than 512 Ki, but 600 000 UTF-8 bytes.
        string wide = new('\u20AC', 200_000);
        using var rig = new Rig(classes: ["Wide", "Huge", "Util"]);
        rig.Index.FindClass("Wide");
        rig.Fake.RaiseScript(ProtocolKind.Class, "Wide", "function f() { }" + wide);
        ClassLookup lookup = rig.Index.FindClass("Wide");
        Assert.Equal(ClassState.Unreadable, lookup.State);
        Assert.Equal("Wide", lookup.ExactName);

        // With a larger limit, a text the editor would not analyse (1 MiB in UTF-8) is still not readable.
        using var roomy = new Rig(options: ServerClassIndexOptions.Default with { MaxTextBytes = 8 * 1024 * 1024 }, classes: "Huge");
        roomy.Index.FindClass("Huge");
        roomy.Fake.RaiseScript(ProtocolKind.Class, "Huge", "public function f() { }" + new string('\u20AC', 400_000));
        ClassLookup huge = roomy.Index.FindClass("Huge");
        Assert.Equal(ClassState.Unreadable, huge.State);
        Assert.Null(huge.Summary);

        // An open window: a text too large replaces the earlier one; the class is unreadable and never asked.
        rig.Open.Publish(ProtocolKind.Class, "Util", 0, "public function small() { }");
        Assert.Equal(ClassState.Readable, rig.Index.FindClass("Util").State);
        rig.Open.Publish(ProtocolKind.Class, "Util", 0, "public function small() { }" + new string('\u20AC', 400_000));
        Assert.False(rig.Open.TryGet(ProtocolKind.Class, "Util", out _));
        Assert.DoesNotContain(rig.Open.All(), script => script.Name == "Util");
        ClassLookup open = rig.Index.FindClass("Util");
        Assert.Equal(ClassState.Unreadable, open.State);
        Assert.Equal("Util", open.ExactName);
        Assert.Equal(0, rig.Requests("Util"));

        // Exactly 1 MiB is already too large.
        rig.Open.Publish(ProtocolKind.Weapon, "Exact", 0, new string('x', EditorLimitsBytes));
        Assert.False(rig.Open.TryGet(ProtocolKind.Weapon, "Exact", out _));
    }

    private const int EditorLimitsBytes = Scripting.EditorLimits.LargeContentBytes;

    [AvaloniaFact]
    public void An_ended_session_starts_no_timer_and_no_subscription()
    {
        using TestSession live = Helpers.Session();
        Assert.True(ScriptsSession.For(live.Context).IsSweeping);

        using TestSession test = Helpers.Session();
        test.Context.End();
        test.Fake.ClearCalls();
        ScriptsSession scripts = ScriptsSession.For(test.Context);
        Assert.False(scripts.IsSweeping);
        Assert.Equal(ClassState.Unreadable, scripts.ClassIndex.FindClass("Util").State);
        scripts.ClassIndex.Sweep();
        Assert.Empty(test.Fake.Calls);
    }

    // ---- The account's own rights (getmyrights): NPC-Control 0 reads nothing ---------------------------------------------------

    [Fact]
    public void Npc_control_denied_answers_unreadable_at_once_with_the_name_and_requests_nothing()
    {
        using var rig = new Rig(classes: ["Util", "MyClass"]);
        rig.Fake.RaiseWeaponList([new RcWeapon("Sword", string.Empty, string.Empty)]);
        rig.Fake.RaiseNpcAdded(new RcNpc(12, "Shop", "db", "shop.nw", string.Empty));
        rig.Index.Sweep();
        rig.ChangedCount = 0;
        rig.Fake.ClearCalls();

        rig.Fake.RaiseMyRights("warptoxy=1", "NPC-Control=0", "rw world/*");
        Assert.Equal(1, rig.ChangedCount);
        Assert.True(rig.Index.IsListLoaded);

        ClassLookup listed = rig.Index.FindClass("myclass");
        Assert.Equal((ClassState.Unreadable, "MyClass"), (listed.State, listed.ExactName));
        Assert.Null(listed.Summary);
        ClassLookup unlisted = rig.Index.FindClass("Nowhere");
        Assert.Equal((ClassState.Unreadable, "Nowhere"), (unlisted.State, unlisted.ExactName));
        Assert.Equal((ClassState.Unreadable, "Sword"), (rig.Index.FindWeapon("sword").State, rig.Index.FindWeapon("sword").ExactName));
        Assert.Equal((ClassState.Unreadable, "Axe"), (rig.Index.FindWeapon("Axe").State, rig.Index.FindWeapon("Axe").ExactName));
        Assert.Equal((ClassState.Unreadable, "Shop"), (rig.Index.FindNpc("shop").State, rig.Index.FindNpc("shop").ExactName));
        Assert.Equal((ClassState.Unreadable, "Gone"), (rig.Index.FindNpc("Gone").State, rig.Index.FindNpc("Gone").ExactName));
        rig.Index.Prefetch(["Util", "MyClass"]);

        ClassIndexSnapshot snapshot = rig.Index.Snapshot();
        Assert.Equal((ClassState.Unreadable, "Util"), (snapshot.FindClass("util").State, snapshot.FindClass("util").ExactName));
        Assert.Equal(ClassState.Unreadable, snapshot.FindClass("Nowhere").State);
        rig.Index.RequestMissing(snapshot);
        rig.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(ClassState.Unreadable, rig.Index.FindClass("Util").State);

        Assert.Empty(Rig.ScriptRequests(rig.Fake));
        Assert.Equal(1, rig.ChangedCount);

        // The same answer again (a push of other rights) changes nothing for the index.
        rig.Fake.RaiseMyRights("warptoxy=0", "NPC-Control=0");
        Assert.Equal(1, rig.ChangedCount);
    }

    [Fact]
    public void A_script_the_model_could_not_read_whole_gives_no_summary()
    {
        // At the cap of functions the model does not know what came after: a summary would let a check claim a function is absent.
        var full = new System.Text.StringBuilder();
        for (int i = 0; i < 20_000; i++) full.Append("function f").Append(i).Append("(){}\n");
        Assert.Null(SummaryBuilder.Lazily("Full", full.ToString())!.Value);
        Assert.NotNull(SummaryBuilder.Lazily("Small", "function f(){}")!.Value);
    }

    [Fact]
    public void Only_a_listed_class_is_said_to_exist()
    {
        // Denied, with the list loaded: a listed name is known to exist, a name the list lacks is not (the right says nothing).
        using var rig = new Rig(classes: ["MyClass"]);
        rig.Fake.RaiseMyRights("NPC-Control=0");

        ClassLookup listed = rig.Index.FindClass("myclass");
        Assert.Equal(ClassState.Unreadable, listed.State);
        Assert.False(listed.ExistenceUnknown);
        ClassLookup unlisted = rig.Index.FindClass("Nowhere");
        Assert.Equal(ClassState.Unreadable, unlisted.State);
        Assert.True(unlisted.ExistenceUnknown);
        Assert.True(rig.Index.Snapshot().FindClass("Nowhere").ExistenceUnknown);
        Assert.False(rig.Index.Snapshot().FindClass("MyClass").ExistenceUnknown);

        static string Hover(IClassSource classes, string text, string word) =>
            ScriptIntelligence.Hover(new IntelligenceContext(ScriptModel.Build(text), ApiDefinitionSet.BuiltInOnly, classes, NoGameNames.Instance), text.IndexOf(word, StringComparison.Ordinal) + 1)!.ToPlainText();

        Assert.Equal("Class MyClass exists, but its script cannot be read.", Hover(rig.Index, "import MyClass;", "MyClass"));
        Assert.Equal("The script of class Nowhere cannot be read.", Hover(rig.Index, "import Nowhere;", "Nowhere"));

        // A name that is not safe to ask, and the list not loaded with the NC down: no existence is claimed either.
        Assert.True(rig.Index.FindClass("../x").ExistenceUnknown);
        using var down = new Rig(nc: false, listLoaded: false);
        Assert.True(down.Index.FindClass("Anything").ExistenceUnknown);
    }

    [Fact]
    public void Npc_control_allowed_or_unknown_keeps_the_requests_as_before()
    {
        using var allowed = new Rig(classes: "Util");
        allowed.Fake.RaiseMyRights("NPC-Control=1");
        Assert.Equal(0, allowed.ChangedCount);
        Assert.Equal(ClassState.Loading, allowed.Index.FindClass("Util").State);
        Assert.Equal(1, allowed.Requests("Util"));
        Assert.Equal(ClassState.Missing, allowed.Index.FindClass("Nowhere").State);

        // A key that is not in the answer is not known: it is never read as denied.
        using var unknown = new Rig(classes: "Util");
        unknown.Fake.RaiseMyRights("warptoxy=0", "rw world/*");
        Assert.Equal(ClassState.Loading, unknown.Index.FindClass("Util").State);
        Assert.Equal(1, unknown.Requests("Util"));

        // An older server never answers: the rights stay unknown.
        using var old = new Rig(classes: "Util");
        Assert.Null(old.Fake.MyRights);
        Assert.Equal(ClassState.Loading, old.Index.FindClass("Util").State);
        Assert.Equal(1, old.Requests("Util"));
    }

    [Fact]
    public void The_right_given_back_raises_changed_and_retries_what_failed_but_not_a_text_too_large()
    {
        using var rig = new Rig(classes: ["Locked", "Huge", "Util"]);
        rig.Index.FindClass("Locked");
        rig.Advance(TimeSpan.FromSeconds(6));
        Assert.Equal(ClassState.Unreadable, rig.Index.FindClass("Locked").State);
        rig.Index.FindClass("Huge");
        rig.Fake.RaiseScript(ProtocolKind.Class, "Huge", "function f() { }" + new string('/', ServerClassIndexOptions.Default.MaxTextBytes));
        rig.ChangedCount = 0;

        rig.Fake.RaiseMyRights("NPC-Control=0");
        Assert.Equal(1, rig.ChangedCount);
        Assert.Equal(ClassState.Unreadable, rig.Index.FindClass("Util").State);
        Assert.Equal(0, rig.Requests("Util"));

        rig.Fake.RaiseMyRights("NPC-Control=1");
        Assert.Equal(2, rig.ChangedCount);
        Assert.Equal(ClassState.Loading, rig.Index.FindClass("Util").State);
        Assert.Equal(1, rig.Requests("Util"));
        // What timed out may have timed out for the right: it is asked again at once, not after the five minutes.
        Assert.Equal(ClassState.Loading, rig.Index.FindClass("Locked").State);
        Assert.Equal(2, rig.Requests("Locked"));
        // A text too large is too large whatever the right.
        Assert.Equal(ClassState.Unreadable, rig.Index.FindClass("Huge").State);
        Assert.Equal(1, rig.Requests("Huge"));
    }

    [Fact]
    public void The_right_taken_stops_the_requests_keeps_what_was_read_and_takes_a_late_answer()
    {
        using var rig = new Rig(classes: ["Util", "A", "B", "C", "D", "E"]);
        rig.Index.FindClass("Util");
        rig.Fake.RaiseScript(ProtocolKind.Class, "Util", "public function u() { }");
        foreach (string name in new[] { "A", "B", "C", "D", "E" }) Assert.Equal(ClassState.Loading, rig.Index.FindClass(name).State);
        Assert.Equal(["Util", "A", "B", "C"], rig.Fake.CallsTo(Request).Select(call => call.Argument<string>(0)));
        rig.ChangedCount = 0;

        rig.Fake.RaiseMyRights("NPC-Control=0");
        Assert.Equal(1, rig.ChangedCount);
        Assert.Equal(ClassState.Readable, rig.Index.FindClass("Util").State);
        Assert.Equal(["Util"], rig.Index.ReadClasses().Select(script => script.Name));
        Assert.Equal(ClassState.Unreadable, rig.Index.FindClass("D").State);
        Assert.Equal(ClassState.Unreadable, rig.Index.FindClass("A").State);

        // A text asked before the right was taken is still applied when it comes; the queue is not sent.
        rig.Fake.RaiseScript(ProtocolKind.Class, "A", "function a() { }");
        Assert.Equal(2, rig.ChangedCount);
        Assert.Equal(ClassState.Readable, rig.Index.FindClass("A").State);
        rig.Advance(TimeSpan.FromSeconds(6));
        rig.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(["Util", "A", "B", "C"], rig.Fake.CallsTo(Request).Select(call => call.Argument<string>(0)));
        Assert.Equal(ClassState.Unreadable, rig.Index.FindClass("E").State);

        // Given back: what was waiting is asked now.
        rig.Fake.RaiseMyRights("NPC-Control=1");
        Assert.Equal(ClassState.Loading, rig.Index.FindClass("D").State);
        Assert.Equal(ClassState.Loading, rig.Index.FindClass("B").State);
        Assert.Equal(1, rig.Requests("D"));
        Assert.Equal(2, rig.Requests("B"));
    }

    [Fact]
    public void A_reconnect_starts_with_the_rights_of_the_new_session()
    {
        using var rig = new Rig(classes: "Util");
        rig.Fake.RaiseMyRights("NPC-Control=0");
        Assert.Equal(ClassState.Unreadable, rig.Index.FindClass("Util").State);

        FakeRcSession next = Rig.NewSession(classes: "Util");
        rig.Current = next;
        rig.Index.Refresh();
        next.RaiseWeaponList([]);
        Assert.Equal(ClassState.Loading, rig.Index.FindClass("Util").State);
        Assert.Single(next.CallsTo(Request));

        // A session whose rights are known when it is bound is denied from the start; the old one's answers change nothing.
        FakeRcSession denied = Rig.NewSession(classes: "Util");
        denied.RaiseMyRights("NPC-Control=0");
        rig.Current = denied;
        rig.Index.Refresh();
        int changed = rig.ChangedCount;
        next.RaiseMyRights("NPC-Control=1");
        Assert.Equal(changed, rig.ChangedCount);
        Assert.Equal(ClassState.Unreadable, rig.Index.FindClass("Util").State);
        Assert.Empty(Rig.ScriptRequests(denied));
    }

    [Fact]
    public void A_denied_account_never_offers_a_weapon_the_list_no_longer_has()
    {
        using var rig = new Rig();
        rig.Fake.RaiseWeaponList([new RcWeapon("Sword", string.Empty, string.Empty)]);
        rig.Index.FindWeapon("Sword");
        rig.Fake.RaiseScript(ProtocolKind.Weapon, "Sword", "function onSwing() { }");
        Assert.Equal(ClassState.Readable, rig.Index.FindWeapon("Sword").State);

        // Deleted on the server: there is no event for it, the next list simply lacks it.
        rig.Fake.RaiseWeaponList([new RcWeapon("Bow", string.Empty, string.Empty)]);
        rig.Fake.RaiseMyRights("NPC-Control=0");
        foreach (ClassLookup lookup in new[] { rig.Index.FindWeapon("Sword"), rig.Index.Snapshot().FindWeapon("Sword") })
        {
            Assert.Equal((ClassState.Unreadable, "Sword"), (lookup.State, lookup.ExactName));
            Assert.Null(lookup.Summary);
        }

        Assert.Equal(ClassState.Unreadable, rig.Index.FindWeapon("sword").State);
        Assert.Equal("sword", rig.Index.FindWeapon("sword").ExactName);
    }

    [Fact]
    public void A_denied_account_never_offers_a_class_the_list_no_longer_has_but_keeps_what_is_listed_or_unchecked()
    {
        using var rig = new Rig(classes: ["Util", "Gone"]);
        foreach (string name in new[] { "Util", "Gone" })
        {
            rig.Index.FindClass(name);
            rig.Fake.RaiseScript(ProtocolKind.Class, name, $"function {name.ToLowerInvariant()}() {{ }}");
        }

        // The NC drops, the class is deleted meanwhile, and the list of the next NC login lacks it.
        rig.Fake.RaiseNcDisconnected();
        rig.Fake.ClassList.RemoveAll(item => item.Name == "Gone");
        rig.Fake.RaiseNcConnected();
        rig.Fake.RaiseWeaponList([]);
        Assert.True(rig.Index.IsListLoaded);
        rig.Fake.RaiseMyRights("NPC-Control=0");

        ClassLookup gone = rig.Index.FindClass("Gone");
        Assert.Equal((ClassState.Unreadable, "Gone"), (gone.State, gone.ExactName));
        Assert.Equal(ClassState.Unreadable, rig.Index.Snapshot().FindClass("Gone").State);
        // Still in the list: what was read stays readable while denied.
        ClassLookup util = rig.Index.FindClass("util");
        Assert.Equal((ClassState.Readable, "Util"), (util.State, util.ExactName));
        Assert.Contains(util.Summary!.Functions, function => function.Name == "util");
        Assert.Equal(1, rig.Requests("Gone"));

        // No list loaded to contradict it: a class read before stays readable while denied (also when the session's list lacks it).
        using var unloaded = new Rig(listLoaded: false);
        unloaded.Index.FindClass("Free");
        unloaded.Fake.RaiseScript(ProtocolKind.Class, "Free", "function free() { }");
        unloaded.Fake.ClassList.RemoveAll(item => item.Name == "Free");
        unloaded.Fake.RaiseMyRights("NPC-Control=0");
        Assert.False(unloaded.Index.IsListLoaded);
        Assert.Equal((ClassState.Readable, "Free"), (unloaded.Index.FindClass("Free").State, unloaded.Index.FindClass("Free").ExactName));
    }

    [Fact]
    public void Dispose_unsubscribes_from_the_rights()
    {
        var rig = new Rig(classes: "Util");
        rig.Index.Dispose();
        rig.Fake.RaiseMyRights("NPC-Control=0");
        rig.Fake.RaiseMyRights("NPC-Control=1");
        Assert.Equal(0, rig.ChangedCount);
        Assert.Empty(Rig.ScriptRequests(rig.Fake));
    }
}
