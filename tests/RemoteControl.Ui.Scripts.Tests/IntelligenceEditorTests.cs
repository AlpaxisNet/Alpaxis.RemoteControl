using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using RemoteControl.Core;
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

/// <summary>The script editor using the script intelligence: completion, hover, signature, references, navigation, usages and hints.</summary>
public sealed class IntelligenceEditorTests
{
    /// <summary>A class source the test drives: states per class, a list that is loaded or not, and a count of the questions.</summary>
    private sealed class FakeClasses : IClassSource
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, (ClassState State, string? Text)> _classes = new(StringComparer.OrdinalIgnoreCase);
        private int _finds;

        public bool IsListLoaded { get; set; } = true;

        public int Finds => Volatile.Read(ref _finds);

        public int Subscribers => _changed?.GetInvocationList().Length ?? 0;

        private EventHandler? _changed;

        public event EventHandler? Changed
        {
            add => _changed += value;
            remove => _changed -= value;
        }

        public FakeClasses Set(string name, ClassState state, string? text = null)
        {
            lock (_gate) _classes[name] = (state, text);
            return this;
        }

        public void RaiseChanged() => _changed?.Invoke(this, EventArgs.Empty);

        public ClassLookup FindClass(string name)
        {
            Interlocked.Increment(ref _finds);
            lock (_gate)
            {
                if (_classes.TryGetValue(name, out var entry))
                {
                    string exact = _classes.Keys.First(key => key.Equals(name, StringComparison.OrdinalIgnoreCase));
                    return entry.State == ClassState.Readable
                        ? new ClassLookup(ClassState.Readable, exact, ClassSummary.From(exact, ScriptModel.Build(entry.Text ?? string.Empty)))
                        : new ClassLookup(entry.State, exact, null);
                }

                return new ClassLookup(IsListLoaded ? ClassState.Missing : ClassState.Unreadable, name, null);
            }
        }

        public ClassLookup FindWeapon(string name) => new(ClassState.Unreadable, name, null);

        public ClassLookup FindNpc(string name) => new(ClassState.Unreadable, name, null);
    }

    private sealed class Names(IReadOnlyList<string> weapons) : IGameNames
    {
        public IReadOnlyList<OnlinePlayer> Players => [];

        public IReadOnlyList<string> Weapons => weapons;

        public IReadOnlyList<string> Npcs => [];

        public IReadOnlyList<string> Levels => [];
    }

    private sealed class Rig : IDisposable
    {
        public Rig(Func<RcOptions, RcOptions>? options = null)
        {
            Env = new TestEnvironment(null, options);
            Editor = new ScriptEditorControl(Env.Services, ScriptEditorMode.Script);
            Host = Env.Show(new Window { Content = Editor }, 900, 600);
            ApiDefinitionCatalog.WhenLoadedAsync().GetAwaiter().GetResult();
            TestUi.Settle();
        }

        public TestEnvironment Env { get; }

        public Window Host { get; }

        public ScriptEditorControl Editor { get; }

        /// <summary>Sets the text, puts the caret right after the first <paramref name="marker"/> (or at the start) and analyses.</summary>
        public async Task TextAsync(string text, string? marker = null)
        {
            Editor.SetContent(text);
            await Editor.AnalyzeNowAsync();
            if (marker is not null) Editor.SetCaret(text.IndexOf(marker, StringComparison.Ordinal) + marker.Length);
            Editor.FocusText();
            TestUi.Settle();
        }

        public IReadOnlyList<string> Complete()
        {
            Editor.RequestCompletion();
            return Editor.CompletionRows.Select(row => row.Item.InsertText).ToArray();
        }

        public void Dispose() => Env.Dispose();
    }

    // Ctrl+click at an offset of the text.
    private static void CtrlClick(Rig rig, int offset)
    {
        TextView view = rig.Editor.Editor.TextArea.TextView;
        view.EnsureVisualLines();
        TextLocation location = rig.Editor.Editor.Document.GetLocation(offset);
        Point inView = view.GetVisualPosition(new TextViewPosition(location), VisualYPosition.LineMiddle) - view.ScrollOffset + new Point(2, 0);
        Point point = view.TranslatePoint(inView, rig.Host) ?? throw new InvalidOperationException("no point");
        rig.Host.MouseMove(point, RawInputModifiers.Control);
        rig.Host.MouseDown(point, MouseButton.Left, RawInputModifiers.Control);
        rig.Host.MouseUp(point, MouseButton.Left, RawInputModifiers.Control);
        TestUi.Settle();
    }

    private const string ServerFunction = "function onCreated() {\n  ";

    // The warnings about classes (the reference checks), not the older checker's own.
    private static List<string> ClassWarnings(Rig rig) =>
        rig.Editor.Diagnostics.Where(item => item.Severity == DiagnosticSeverity.Warning && item.Message.Contains("class", StringComparison.OrdinalIgnoreCase))
            .Select(item => item.Message).ToList();

    [AvaloniaFact]
    public async Task Completion_after_dot_shows_server_members()
    {
        using var rig = new Rig();
        await rig.TextAsync(ServerFunction + "player.\n}", "player.");
        IReadOnlyList<string> rows = rig.Complete();
        Assert.Contains("account", rows);
        // The list takes the context's 150 proposals, not the old 16, and scrolls.
        Assert.True(rows.Count > CompletionEngine.MaximumProposals);
        Assert.True(rows.Count <= ScriptIntelligence.MaximumProposals);
        rig.Editor.CompletionList.SelectedIndex = rows.Count - 1;
        TestUi.Settle();
        Assert.True(rig.Editor.CompletionList.Bounds.Height <= rig.Editor.CompletionList.MaxHeight);

        // Typing the dot opens the list of members; arrows, Enter and Escape behave as before.
        await rig.TextAsync(ServerFunction + "\n}", ServerFunction);
        TestUi.TypeText(rig.Host, "player.");
        await TestUi.WaitUntilAsync(() => rig.Editor.IsCompletionOpen, what: "the list after the dot");
        Assert.Contains(rig.Editor.CompletionRows, row => row.Item.InsertText == "account");
        TestUi.PressKey(rig.Host, Key.Escape);
        Assert.False(rig.Editor.IsCompletionOpen);
        TestUi.TypeText(rig.Host, "accou");
        await TestUi.WaitUntilAsync(() => rig.Editor.IsCompletionOpen, what: "the list after letters");
        int first = rig.Editor.CompletionList.SelectedIndex;
        TestUi.PressKey(rig.Host, Key.Down);
        TestUi.PressKey(rig.Host, Key.Up);
        Assert.Equal(first, rig.Editor.CompletionList.SelectedIndex);
        rig.Editor.CompletionList.SelectedItem = rig.Editor.CompletionRows.First(row => row.Item.InsertText == "account");
        TestUi.PressKey(rig.Host, Key.Enter);
        Assert.Contains("player.account\n", rig.Editor.Text);
        Assert.False(rig.Editor.IsCompletionOpen);
    }

    [AvaloniaFact]
    public async Task Class_member_appears_only_after_the_class_arrives()
    {
        using var rig = new Rig();
        var classes = new FakeClasses().Set("Util", ClassState.Loading);
        rig.Editor.ClassSource = classes;
        await rig.TextAsync("join(\"Util\");\n" + ServerFunction + "this.\n}", "this.");
        Assert.DoesNotContain("hello", rig.Complete());
        Assert.True(rig.Editor.IsCompletionOpen);

        classes.Set("Util", ClassState.Readable, "function hello() { }");
        classes.RaiseChanged();
        await TestUi.WaitUntilAsync(() => rig.Editor.CompletionRows.Any(row => row.Item.InsertText == "hello"), what: "the class function");
        Assert.True(rig.Editor.IsCompletionOpen);
    }

    [AvaloniaFact]
    public async Task Nothing_changes_when_the_class_never_arrives()
    {
        using var rig = new Rig();
        var classes = new FakeClasses().Set("Util", ClassState.Loading);
        rig.Editor.ClassSource = classes;
        await rig.TextAsync("join(\"Util\");\n" + ServerFunction + "this.\n}", "this.");
        string[] before = rig.Complete().ToArray();
        IReadOnlyList<Diagnostic> diagnostics = rig.Editor.Diagnostics;

        classes.Set("Util", ClassState.Unreadable);
        classes.RaiseChanged();
        await Task.Delay(500);
        TestUi.Settle();
        Assert.True(rig.Editor.IsCompletionOpen);
        Assert.Equal(before, rig.Editor.CompletionRows.Select(row => row.Item.InsertText).ToArray());
        await rig.Editor.AnalyzeNowAsync();
        Assert.Equal(diagnostics.Select(item => item.Message), rig.Editor.Diagnostics.Select(item => item.Message));
        Assert.DoesNotContain(rig.Editor.Diagnostics, item => item.Severity == DiagnosticSeverity.Warning && item.Message.Contains("Util", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task Editing_the_open_class_updates_the_weapon_window()
    {
        using TestSession test = Helpers.Session();
        test.Fake.ClassList.Add(new RcClass("Util", string.Empty));
        ScriptsSession.For(test.Context);
        test.Fake.RaiseWeaponList([]);
        await ApiDefinitionCatalog.WhenLoadedAsync();
        EditorWindow util = Helpers.OpenEditor(test, new ScriptRequest(ShellKind.Class, "Util"));
        test.Fake.RaiseScript(ProtocolKind.Class, "Util", "function first() { }");
        EditorWindow bow = Helpers.OpenEditor(test, new ScriptRequest(ShellKind.Weapon, "Bow"));
        string weapon = "join(\"Util\");\n" + ServerFunction + "this.\n}";
        test.Fake.RaiseScript(ProtocolKind.Weapon, "Bow", weapon);
        TestUi.Settle();
        int requests = test.Fake.CallsTo(nameof(IRcSession.RequestClassScriptAsync)).Count;

        bow.Editor.SetCaret(weapon.IndexOf("this.", StringComparison.Ordinal) + 5);
        bow.Editor.RequestCompletion();
        Assert.Contains(bow.Editor.CompletionRows, row => row.Item.InsertText == "first");
        Assert.DoesNotContain(bow.Editor.CompletionRows, row => row.Item.InsertText == "added");

        util.Editor.ReplaceText("function first() { }\nfunction added() { }");
        await TestUi.WaitUntilAsync(() => bow.Editor.CompletionRows.Any(row => row.Item.InsertText == "added"), what: "the live function in the weapon");
        Assert.True(bow.Editor.IsCompletionOpen);
        // The class open in a window is read from it, never asked of the server.
        Assert.Equal(requests, test.Fake.CallsTo(nameof(IRcSession.RequestClassScriptAsync)).Count);
    }

    [AvaloniaFact]
    public async Task Missing_class_gets_warning_and_unreadable_does_not()
    {
        using var rig = new Rig();
        var fake = new FakeRcSession { IsNcConnected = true, IsNcAuthenticated = true };
        fake.ClassList.Add(new RcClass("Locked", string.Empty));
        DateTime now = new(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);
        using var index = new ServerClassIndex(() => fake, new OpenScriptRegistry(), () => now, ServerClassIndexOptions.Default);
        index.Refresh();
        rig.Editor.ClassSource = index;

        // The list is not loaded yet: no claim at all. (The older checker's own warnings, such as "Unknown command 'import'" with
        // the test's API, are not about classes and are left out.)
        const string text = "import Locked;\nimport Nope;\nfunction onCreated() {\n}";
        await rig.TextAsync(text);
        Assert.Empty(ClassWarnings(rig));

        fake.RaiseWeaponList([]);
        index.Sweep();
        await rig.Editor.AnalyzeNowAsync();
        Assert.Equal(["No class named \"Nope\"."], ClassWarnings(rig));
        // The class in the list is asked for (the analysis tells the index what it lacked) and is still loading: no warning.
        await TestUi.WaitUntilAsync(() => fake.CallsTo(nameof(IRcSession.RequestClassScriptAsync)).Any(call => call.Argument<string>(0) == "Locked"), what: "the request");

        // It never answers: unreadable after the time-out, and still nothing is said about it.
        now += TimeSpan.FromSeconds(6);
        index.Sweep();
        Assert.Equal(ClassState.Unreadable, index.FindClass("Locked").State);
        await rig.Editor.AnalyzeNowAsync();
        Assert.Equal(["No class named \"Nope\"."], ClassWarnings(rig));

        // The missing class is created: the change of the list removes the warning.
        fake.RaiseClassAdded("Nope");
        index.Sweep();
        await TestUi.WaitUntilAsync(() => ClassWarnings(rig).Count == 0, what: "the warning goes");
    }

    [AvaloniaFact]
    public async Task Ctrl_click_on_join_class_raises_definition()
    {
        using var rig = new Rig();
        rig.Editor.ClassSource = new FakeClasses().Set("Util", ClassState.Readable, "function hello() { }").Set("Locked", ClassState.Unreadable);
        var raised = new List<DefinitionTarget>();
        rig.Editor.DefinitionRequested += (_, target) => raised.Add(target);
        string text = "join(\"Util\");\njoin(\"Locked\");\n" + ServerFunction + "hello();\n}";
        await rig.TextAsync(text);

        CtrlClick(rig, text.IndexOf("Util", StringComparison.Ordinal) + 1);
        DefinitionTarget target = Assert.Single(raised);
        Assert.Equal(DefinitionKind.Class, target.Kind);
        Assert.Equal("Util", target.ScriptName);

        // A function of the class: the class and the place of the function in its text.
        CtrlClick(rig, text.IndexOf("hello", StringComparison.Ordinal) + 1);
        Assert.Equal(2, raised.Count);
        Assert.Equal(("Util", "function ".Length, "hello".Length), (raised[1].ScriptName, raised[1].Offset, raised[1].Length));

        // An unreadable class opens nothing and the editor says why.
        CtrlClick(rig, text.IndexOf("Locked", StringComparison.Ordinal) + 1);
        Assert.Equal(2, raised.Count);
        Assert.Contains("Locked exists, but its script cannot be read", rig.Editor.NavigationStatus, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Go_to_definition_of_a_finder_weapon_waits_for_its_script_and_then_opens_it()
    {
        using var rig = new Rig();
        var fake = new FakeRcSession { IsNcConnected = true, IsNcAuthenticated = true };
        fake.WeaponList.Add(new RcWeapon("-System/Movement", string.Empty, string.Empty));
        DateTime now = new(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);
        using var index = new ServerClassIndex(() => fake, new OpenScriptRegistry(), () => now, ServerClassIndexOptions.Default);
        index.Refresh();
        fake.RaiseWeaponList([new RcWeapon("-System/Movement", string.Empty, string.Empty)]);
        index.Sweep();
        rig.Editor.ClassSource = index;
        var raised = new List<DefinitionTarget>();
        rig.Editor.DefinitionRequested += (_, target) => raised.Add(target);

        const string movement = "public function standUp() { }\npublic function setPose(pose) { }\n";
        string text = ServerFunction + "temp.movement = findweapon(\"-System/Movement\");\n  temp.movement.setPose(1);\n}";
        await rig.TextAsync(text);
        int offset = text.IndexOf("setPose", StringComparison.Ordinal) + 2;
        rig.Editor.SetCaret(offset);

        // The first request only asks the server for the script: the editor says so instead of "No definition found".
        Assert.False(rig.Editor.GoToDefinition(offset));
        Assert.Empty(raised);
        Assert.Contains("Reading weapon -System/Movement", rig.Editor.NavigationStatus, StringComparison.Ordinal);
        Assert.DoesNotContain("No definition", rig.Editor.NavigationStatus, StringComparison.Ordinal);

        // The script arrives: the definition opens by itself.
        fake.RaiseScript(ProtocolKind.Weapon, "-System/Movement", movement);
        await TestUi.WaitUntilAsync(() => raised.Count == 1, what: "the definition of the weapon's function");
        Assert.Equal(DefinitionKind.Weapon, raised[0].Kind);
        Assert.Equal("-System/Movement", raised[0].ScriptName);
        Assert.Equal(movement.IndexOf("setPose", StringComparison.Ordinal), raised[0].Offset);
        Assert.Equal(string.Empty, rig.Editor.NavigationStatus);
    }

    [AvaloniaFact]
    public async Task A_go_to_definition_waiting_for_a_script_is_dropped_when_the_caret_moves()
    {
        using var rig = new Rig();
        var fake = new FakeRcSession { IsNcConnected = true, IsNcAuthenticated = true };
        DateTime now = new(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);
        using var index = new ServerClassIndex(() => fake, new OpenScriptRegistry(), () => now, ServerClassIndexOptions.Default);
        index.Refresh();
        fake.RaiseWeaponList([new RcWeapon("Bow", string.Empty, string.Empty)]);
        index.Sweep();
        rig.Editor.ClassSource = index;
        var raised = new List<DefinitionTarget>();
        rig.Editor.DefinitionRequested += (_, target) => raised.Add(target);

        string text = ServerFunction + "findweapon(\"Bow\").fire();\n}";
        await rig.TextAsync(text);
        int offset = text.IndexOf("fire", StringComparison.Ordinal) + 1;
        rig.Editor.SetCaret(offset);
        Assert.False(rig.Editor.GoToDefinition(offset));

        rig.Editor.SetCaret(0);
        fake.RaiseScript(ProtocolKind.Weapon, "Bow", "public function fire() { }\n");
        await Task.Delay(1500);
        TestUi.Settle();
        Assert.Empty(raised);
    }

    private const string OrmClass =
        "/**\n * Opens the tables of a database.\n * @param {string} dbName the database\n */\npublic function ORM(dbName) {\n  this.dbName = dbName;\n  return this;\n}\n"
        + "/**\n * Adds an entity to the database.\n * @param entity the entity\n */\npublic function registerEntity(entity) { }\n"
        + "public function findAll(table) { }\nfunction hidden() { }\n";

    [AvaloniaFact]
    public async Task The_type_an_import_brings_is_known_to_hover_completion_and_navigation()
    {
        using var rig = new Rig();
        var classes = new FakeClasses().Set("class_gsorm.orm", ClassState.Readable, OrmClass)
            .Set("class_gsorm.entity", ClassState.Readable, "public function Entity(tableName) { return this; }\npublic function field(name, type) { }\n");
        rig.Editor.ClassSource = classes;
        var raised = new List<DefinitionTarget>();
        rig.Editor.DefinitionRequested += (_, target) => raised.Add(target);
        string text = "import class_gsorm.orm;\nimport class_gsorm.entity;\n" + ServerFunction + "this.ORM = new ORM(\"players\");\n  this.ORM.\n}";
        await rig.TextAsync(text, "this.ORM.");

        // The hover over the type after "new" is the constructor of the imported class, never "No class named".
        int type = text.IndexOf("ORM(\"players\")", StringComparison.Ordinal);
        Assert.True(rig.Editor.ShowHover(type + 1));
        Assert.True(rig.Editor.IsHoverOpen);
        Assert.Contains("ORM(dbName)", rig.Editor.HoverText, StringComparison.Ordinal);
        Assert.Contains("Constructor from import class_gsorm.orm", rig.Editor.HoverText, StringComparison.Ordinal);
        Assert.Contains("Opens the tables of a database.", rig.Editor.HoverText, StringComparison.Ordinal);
        Assert.DoesNotContain("No class named", rig.Editor.HoverText, StringComparison.Ordinal);
        Shots.Save(TopLevel.GetTopLevel(rig.Editor.Hover.Root) ?? rig.Host, "import-hover");
        rig.Editor.FocusText();
        TestUi.PressKey(rig.Host, Key.Escape);

        // The members of the object come from the class.
        rig.Editor.SetCaret(text.IndexOf("this.ORM.", StringComparison.Ordinal) + "this.ORM.".Length);
        IReadOnlyList<string> rows = rig.Complete();
        Assert.Contains("registerEntity", rows);
        Assert.Contains("findAll", rows);
        Assert.DoesNotContain("hidden", rows);
        Shots.Save(rig.Host, "import-members");
        TestUi.PressKey(rig.Host, Key.Escape);

        // Ctrl+click on the type goes to the constructor in the class.
        CtrlClick(rig, type + 1);
        DefinitionTarget target = Assert.Single(raised);
        Assert.Equal((DefinitionKind.Class, "class_gsorm.orm", OrmClass.IndexOf("ORM(", StringComparison.Ordinal), 3), (target.Kind, target.ScriptName, target.Offset, target.Length));

        // No warning about the type or the object.
        Assert.Empty(ClassWarnings(rig));
    }

    private const string ConstantsScript =
        "// Drawing modes of seteffectmode: 0 light, 1 normal, 2 shadow.\nconst MODE_LIGHT = 0;\nconst MODE_NORMAL = 1;\nconst MODE_SHADOW = 2;\n"
        + "const WORLD_IMG = 18730;\nconst DEFAULT_IMAGE = \"light4.png\";\n// The index of the image in the level.\nconst SCRIPT_IMG = 200;\n"
        + "function onCreated() {\n  seteffectmode(MODE_LIGHT);\n  \n}\n//#CLIENTSIDE\nfunction onPlayerEnters() {\n  echo(MODE_LIGHT);\n}\n";

    [AvaloniaFact]
    public async Task The_constants_a_script_declares_are_known_to_completion_hover_and_navigation()
    {
        using var rig = new Rig();
        string text = ConstantsScript;
        await rig.TextAsync(text, "seteffectmode(MODE_LIGHT);\n  ");

        // Typing "echo(MODE_" opens the list with the three constants of the drawing modes.
        foreach (char typedCharacter in "echo(MODE_") TestUi.TypeText(rig.Host, typedCharacter.ToString());
        await TestUi.WaitUntilAsync(() => rig.Editor.IsCompletionOpen && rig.Editor.CompletionRows.Any(row => row.Item.InsertText == "MODE_SHADOW"), what: "the constants");
        string[] constants = rig.Editor.CompletionRows.Where(row => row.Item.Kind == CompletionItemKind.Constant).Select(row => row.Item.InsertText).ToArray();
        Assert.Equal(["MODE_LIGHT", "MODE_NORMAL", "MODE_SHADOW"], constants.Order().ToArray());
        CompletionRow light = rig.Editor.CompletionRows.First(row => row.Item.InsertText == "MODE_LIGHT");
        Assert.Equal("#", light.Badge);
        Assert.Equal("number", light.Type);
        Assert.Equal("const MODE_LIGHT = 0", light.Signature);
        Shots.Save(rig.Host, "const-completion");
        rig.Editor.CompletionList.SelectedItem = light;
        TestUi.PressKey(rig.Host, Key.Enter);
        Assert.Contains("  echo(MODE_LIGHT", rig.Editor.Text, StringComparison.Ordinal);
        string typed = rig.Editor.Text;
        await rig.Editor.AnalyzeNowAsync();

        // The hover over a use shows the declaration, its type and its comment.
        int use = typed.IndexOf("seteffectmode(MODE_LIGHT)", StringComparison.Ordinal) + "seteffectmode(".Length;
        Assert.True(rig.Editor.ShowHover(use + 1));
        Assert.Contains("const MODE_LIGHT = 0", rig.Editor.HoverText, StringComparison.Ordinal);
        Assert.Contains("Constant · number · Server side", rig.Editor.HoverText, StringComparison.Ordinal);
        Assert.Contains("Drawing modes of seteffectmode", rig.Editor.HoverText, StringComparison.Ordinal);
        Shots.Save(TopLevel.GetTopLevel(rig.Editor.Hover.Root) ?? rig.Host, "const-hover");
        rig.Editor.FocusText();
        TestUi.PressKey(rig.Host, Key.Escape);

        // F12 goes to the declaration; the uses are those of the server part, the client part's MODE_LIGHT is another name.
        rig.Editor.SetCaret(use + 2);
        TestUi.PressKey(rig.Host, Key.F12);
        Assert.Equal(typed.IndexOf("MODE_LIGHT", StringComparison.Ordinal), rig.Editor.Editor.SelectionStart);
        Assert.Equal("MODE_LIGHT".Length, rig.Editor.Editor.SelectionLength);
        TestUi.PressKey(rig.Host, Key.F12, RawInputModifiers.Shift);
        await TestUi.WaitUntilAsync(() => rig.Editor.IsUsagesOpen, what: "the usages");
        IReadOnlyList<string> usages = rig.Editor.UsageRows;
        Assert.Equal(3, usages.Count);
        Assert.Equal("script:2  const MODE_LIGHT = 0;", usages[0]);
        Assert.Equal("script:10  seteffectmode(MODE_LIGHT);", usages[1]);
        Assert.StartsWith("script:11  echo(MODE_LIGHT", usages[2], StringComparison.Ordinal);
        TestUi.PressKey(rig.Host, Key.Escape);

        // On the client side the server's constants are unknown: no hover, nothing offered.
        int clientUse = typed.LastIndexOf("MODE_LIGHT", StringComparison.Ordinal);
        Assert.False(rig.Editor.ShowHover(clientUse + 1) && rig.Editor.HoverText.Contains("const MODE_LIGHT", StringComparison.Ordinal));
        rig.Editor.FocusText();
        TestUi.PressKey(rig.Host, Key.Escape);
        rig.Editor.SetCaret(clientUse + "MODE_".Length);
        rig.Complete();
        Assert.DoesNotContain(rig.Editor.CompletionRows, row => row.Item.Kind == CompletionItemKind.Constant);
        TestUi.PressKey(rig.Host, Key.Escape);

        // No check reports a constant.
        Assert.DoesNotContain(rig.Editor.Diagnostics, item => item.Message.Contains("MODE_", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task F12_on_local_function_moves_caret()
    {
        using var rig = new Rig();
        string text = "function hello(a) {\n}\n" + ServerFunction + "hello(1);\n}";
        await rig.TextAsync(text, "  hel");
        TestUi.PressKey(rig.Host, Key.F12);
        Assert.Equal("function ".Length, rig.Editor.Editor.SelectionStart);
        Assert.Equal("hello".Length, rig.Editor.Editor.SelectionLength);

        // Nothing there: the caret stays and the status says so.
        rig.Editor.SetCaret(text.Length - 1);
        TestUi.PressKey(rig.Host, Key.F12);
        Assert.Equal(text.Length - 1, rig.Editor.Editor.CaretOffset);
        Assert.NotEqual(string.Empty, rig.Editor.NavigationStatus);
    }

    [AvaloniaFact]
    public async Task Shift_F12_lists_usages()
    {
        using var rig = new Rig();
        string text = "function hello() {\n}\n" + ServerFunction + "hello();\n  // hello in a comment\n  hello();\n}";
        await rig.TextAsync(text, "function hel");
        TestUi.PressKey(rig.Host, Key.F12, RawInputModifiers.Shift);
        await TestUi.WaitUntilAsync(() => rig.Editor.IsUsagesOpen, what: "the usages");
        Assert.Equal(["script:1  function hello() {", "script:4  hello();", "script:6  hello();"], rig.Editor.UsageRows);
        Assert.Equal("Open scripts and classes read so far only.", rig.Editor.UsagesFooter);

        TestUi.PressKey(rig.Host, Key.Down);
        TestUi.PressKey(rig.Host, Key.Enter);
        Assert.False(rig.Editor.IsUsagesOpen);
        Assert.Equal(text.IndexOf("  hello();", StringComparison.Ordinal) + 2, rig.Editor.Editor.SelectionStart);

        TestUi.PressKey(rig.Host, Key.F12, RawInputModifiers.Shift);
        await TestUi.WaitUntilAsync(() => rig.Editor.IsUsagesOpen, what: "the usages again");
        TestUi.PressKey(rig.Host, Key.Escape);
        Assert.False(rig.Editor.IsUsagesOpen);
    }

    [AvaloniaFact]
    public async Task Accepting_completion_records_usage()
    {
        using var rig = new Rig();
        var usage = new CompletionUsage();
        rig.Editor.Usage = usage;
        await rig.TextAsync(ServerFunction + "player.acc\n}", "player.acc");
        rig.Complete();
        rig.Editor.CompletionList.SelectedItem = rig.Editor.CompletionRows.First(row => row.Item.InsertText == "account");
        Assert.True(rig.Editor.AcceptCompletion());
        Assert.True(usage.Score("player.account") > 0);
        Assert.Equal(1, usage.Count);

        // The old engine's proposals have no key: nothing is counted.
        await rig.TextAsync(ServerFunction + "ec\n}", "  ec");
        rig.Env.SetOptions(options => options with { LspContext = false });
        rig.Complete();
        rig.Editor.CompletionList.SelectedItem = rig.Editor.CompletionRows.First(row => row.Item.InsertText == "echo");
        Assert.True(rig.Editor.AcceptCompletion());
        Assert.Equal(1, usage.Count);
    }

    [Fact]
    public void Usage_store_round_trips_and_keeps_bad_file()
    {
        string folder = Path.Combine(Path.GetTempPath(), "rc-usage-" + Guid.NewGuid().ToString("N"));
        try
        {
            string path = Path.Combine(folder, "editors", CompletionUsageStore.FileName);
            Assert.Equal(0, CompletionUsageStore.Load(path).Count);
            Assert.False(Directory.Exists(folder));

            var usage = new CompletionUsage();
            usage.Record("player.account");
            usage.Record("echo");
            CompletionUsageStore.Save(path, usage);
            CompletionUsage loaded = CompletionUsageStore.Load(path);
            Assert.Equal(usage.ToJson(), loaded.ToJson());
            Assert.DoesNotContain(Directory.GetFiles(Path.GetDirectoryName(path)!), file => file != path);

            // An empty table is a good file.
            CompletionUsageStore.Save(path, new CompletionUsage());
            Assert.Equal(0, CompletionUsageStore.Load(path).Count);
            Assert.True(File.Exists(path));

            // A file that cannot be read is kept, renamed aside, and the table starts empty.
            File.WriteAllText(path, "{ not json");
            Assert.Equal(0, CompletionUsageStore.Load(path).Count);
            Assert.False(File.Exists(path));
            string aside = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!));
            Assert.Equal("{ not json", File.ReadAllText(aside));

            File.WriteAllText(path, "{\"v\":2,\"s\":{}}");
            Assert.Equal(0, CompletionUsageStore.Load(path).Count);
            Assert.False(File.Exists(path));
            Assert.Equal(2, Directory.GetFiles(Path.GetDirectoryName(path)!).Length);

            // The shared table is one per file.
            Assert.Same(CompletionUsageStore.Shared(path), CompletionUsageStore.Shared(path));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    // ---- each option turns only its part off ----------------------------------------------------------------------------------

    private enum Part
    {
        Context,
        Finders,
        Hover,
        Signature,
        Classes,
        References,
        Definition,
        Usages,
        UsageRanking,
        Details,
        ParameterHints,
    }

    private static readonly Dictionary<Part, Func<RcOptions, RcOptions>> Off = new()
    {
        [Part.Context] = options => options with { LspContext = false },
        [Part.Finders] = options => options with { LspFinders = false },
        [Part.Hover] = options => options with { LspHover = false },
        [Part.Signature] = options => options with { LspSignature = false },
        [Part.Classes] = options => options with { LspClasses = false },
        [Part.References] = options => options with { LspReferences = false },
        [Part.Definition] = options => options with { LspDefinition = false },
        [Part.Usages] = options => options with { LspUsages = false },
        [Part.UsageRanking] = options => options with { LspUsageRanking = false },
        [Part.Details] = options => options with { LspDetails = false },
        [Part.ParameterHints] = options => options with { LspParameterHints = false },
    };

    // What else a part needs: the parts the test reads through completion need the completion by context, the reference warnings
    // need the classes of the server, and the use counts are made only by proposals of the context.
    private static readonly Dictionary<Part, Part[]> Needs = new()
    {
        [Part.Finders] = [Part.Context],
        [Part.Classes] = [Part.Context],
        [Part.UsageRanking] = [Part.Context],
        [Part.References] = [Part.Classes],
    };

    private static async Task<bool> WorksAsync(Rig rig, Part part)
    {
        ScriptEditorControl editor = rig.Editor;
        switch (part)
        {
            case Part.Context:
                await rig.TextAsync(ServerFunction + "player.\n}", "player.");
                return rig.Complete().Contains("account");
            case Part.Finders:
                await rig.TextAsync(ServerFunction + "findweapon(\"\");\n}", "findweapon(\"");
                return rig.Complete().Contains("Bow");
            case Part.Hover:
            {
                string text = ServerFunction + "player.account = 1;\n}";
                await rig.TextAsync(text);
                return editor.ShowHover(text.IndexOf("account", StringComparison.Ordinal) + 1) && editor.HoverText.Contains("TServerPlayer", StringComparison.Ordinal);
            }
            case Part.Signature:
                await rig.TextAsync(ServerFunction + "player.setlevel2(\n}", "setlevel2(");
                TestUi.TypeText(rig.Host, " ");
                editor.UpdateSignature();
                return editor.IsSignatureOpen && editor.SignatureText.Contains("setlevel2", StringComparison.Ordinal);
            case Part.Classes:
                await rig.TextAsync("join(\"Util\");\n" + ServerFunction + "this.\n}", "this.");
                return rig.Complete().Contains("hello");
            case Part.References:
                await rig.TextAsync("import Nope;\n" + ServerFunction + "\n}");
                return editor.Diagnostics.Any(item => item.Message.Contains("No class named", StringComparison.Ordinal));
            case Part.Definition:
            {
                string text = "function hello() {\n}\n" + ServerFunction + "hello();\n}";
                await rig.TextAsync(text, "  hel");
                TestUi.PressKey(rig.Host, Key.F12);
                return editor.Editor.SelectionStart == "function ".Length;
            }
            case Part.Usages:
                await rig.TextAsync("function hello() {\n}\n" + ServerFunction + "hello();\n}", "  hel");
                TestUi.PressKey(rig.Host, Key.F12, RawInputModifiers.Shift);

                // The usages are searched in the background: wait for them a bounded time (a fixed pause was a race).
                bool open = false;
                for (int attempt = 0; attempt < 100 && !open; attempt++)
                {
                    await Task.Delay(20);
                    TestUi.Settle();
                    open = editor.IsUsagesOpen;
                }
                TestUi.PressKey(rig.Host, Key.Escape);
                return open;
            case Part.UsageRanking:
            {
                var usage = new CompletionUsage();
                editor.Usage = usage;
                await rig.TextAsync(ServerFunction + "player.acc\n}", "player.acc");
                rig.Complete();
                editor.CompletionList.SelectedItem = editor.CompletionRows.FirstOrDefault(row => row.Item.InsertText == "account");
                editor.AcceptCompletion();
                return usage.Count > 0;
            }
            case Part.Details:
                await rig.TextAsync(ServerFunction + "player.acc\n}", "player.acc");
                rig.Complete();
                bool shown = editor.IsCompletionDetailsShown;
                TestUi.PressKey(rig.Host, Key.Escape);
                return shown;
            default:
                await rig.TextAsync(ServerFunction + "echo(\"a\");\n}");
                return editor.AreParameterHintsShown && editor.HintGenerator.Hints.Any(hint => hint.Text == "text:");
        }
    }

    [AvaloniaFact]
    public async Task Each_option_turns_only_its_part_off()
    {
        Part[] parts = Enum.GetValues<Part>();
        foreach (Part off in parts.Prepend((Part)(-1)))
        {
            using var rig = new Rig(off < 0 ? null : Off[off]);
            rig.Editor.ClassSource = new FakeClasses().Set("Util", ClassState.Readable, "function hello() { }");
            rig.Editor.Names = new Names(["Bow"]);
            foreach (Part part in parts)
            {
                bool expected = !(part == off || (Needs.TryGetValue(part, out Part[]? needs) && needs.Contains(off)));
                Assert.True(expected == await WorksAsync(rig, part), (off < 0 ? "all on" : off + " off") + ": " + part + " should " + (expected ? "work" : "be off"));
            }
        }

        // Everything is off with the language service off.
        using var none = new Rig(options => options with { Lsp = false });
        none.Editor.ClassSource = new FakeClasses().Set("Util", ClassState.Readable, "function hello() { }");
        none.Editor.Names = new Names(["Bow"]);
        foreach (Part part in parts)
        {
            Assert.False(await WorksAsync(none, part), "lsp off: " + part);
        }
    }

    [AvaloniaFact]
    public async Task Parameter_hints_follow_their_option()
    {
        using var rig = new Rig();
        string text = "function f(str) {\n}\n" + ServerFunction + "echo(\"a\");\n  f(1);\n  player.setlevel2(\"a\", 1, 2);\n}";
        await rig.TextAsync(text);
        Assert.True(rig.Editor.AreParameterHintsShown);
        Assert.Equal([("text:", text.IndexOf("\"a\"", StringComparison.Ordinal)), ("str:", text.IndexOf("f(1)", StringComparison.Ordinal) + 2)],
            rig.Editor.HintGenerator.Hints.Select(hint => (hint.Text, hint.Offset)));

        rig.Env.SetOptions(options => options with { LspParameterHints = false });
        Assert.False(rig.Editor.AreParameterHintsShown);
        Assert.Empty(rig.Editor.HintGenerator.Hints);
        await rig.Editor.AnalyzeNowAsync();
        Assert.Empty(rig.Editor.HintGenerator.Hints);

        rig.Env.SetOptions(options => options with { LspParameterHints = true });
        await rig.Editor.AnalyzeNowAsync();
        Assert.True(rig.Editor.AreParameterHintsShown);
        Assert.Equal(2, rig.Editor.HintGenerator.Hints.Count);

        // The theme gives the hints their colour.
        Assert.NotNull(rig.Editor.HintGenerator.Foreground);
    }

    [AvaloniaFact]
    public async Task Large_content_is_not_analysed()
    {
        using var rig = new Rig();
        var classes = new FakeClasses().Set("Util", ClassState.Readable, "function hello() { }");
        rig.Editor.ClassSource = classes;
        string text = "join(\"Util\");\nimport Nope;\n" + ServerFunction + "echo(\"a\");\n}\n//" + new string('x', EditorLimits.LargeContentBytes);
        rig.Editor.SetContent(text);
        await rig.Editor.AnalyzeNowAsync();
        await Task.Delay(400);
        TestUi.Settle();
        Assert.True(rig.Editor.IsLargeContent);
        Assert.Null(rig.Editor.CurrentModel);
        Assert.Equal(0, classes.Finds);
        Assert.False(rig.Editor.AreParameterHintsShown);
        Assert.Empty(rig.Editor.Diagnostics);
        rig.Editor.SetCaret(text.IndexOf("echo", StringComparison.Ordinal) + 2);
        rig.Editor.RequestCompletion();
        Assert.False(rig.Editor.IsCompletionOpen);
        TestUi.PressKey(rig.Host, Key.F12);
        TestUi.PressKey(rig.Host, Key.F12, RawInputModifiers.Shift);
        Assert.False(rig.Editor.IsUsagesOpen);
        Assert.Equal(0, classes.Finds);
    }

    [AvaloniaFact]
    public async Task Disposed_editor_ignores_class_changes()
    {
        using var rig = new Rig();
        var classes = new FakeClasses().Set("Util", ClassState.Readable, "function hello() { }");
        rig.Editor.ClassSource = classes;
        await rig.TextAsync("join(\"Util\");\n" + ServerFunction + "this.\n}", "this.");
        Assert.Equal(1, classes.Subscribers);

        rig.Editor.Shutdown();
        Assert.Equal(0, classes.Subscribers);
        int runs = rig.Editor.AnalysisRuns;
        int finds = classes.Finds;
        classes.RaiseChanged();
        await Task.Delay(500);
        TestUi.Settle();
        Assert.Equal(runs, rig.Editor.AnalysisRuns);
        Assert.Equal(finds, classes.Finds);
        Assert.False(rig.Editor.IsCompletionOpen);

        // Closed with its window: the same.
        using var other = new Rig();
        var second = new FakeClasses();
        other.Editor.ClassSource = second;
        Assert.Equal(1, second.Subscribers);
        other.Host.Close();
        TestUi.Settle();
        Assert.Equal(0, second.Subscribers);
    }

    // ---- threading and debounce ----------------------------------------------------------------------------------------------

    [AvaloniaFact]
    public async Task A_stale_model_is_never_used_for_a_newer_version()
    {
        using var rig = new Rig();
        using var gate = new ManualResetEventSlim(false);
        Func<string, DiagnosticsOptions, IReadOnlyList<Diagnostic>> analyze = rig.Editor.Analyzer;
        rig.Editor.Analyzer = (text, options) =>
        {
            gate.Wait(TimeSpan.FromSeconds(10));
            return analyze(text, options);
        };
        rig.Editor.SetContent("function oldName() {\n}\n" + ServerFunction + "this.\n}");
        Task running = rig.Editor.AnalyzeNowAsync();
        string newer = "function newName() {\n}\n" + ServerFunction + "this.\n}";
        rig.Editor.ReplaceText(newer);
        gate.Set();
        await running;
        Assert.True(rig.Editor.CurrentModel is null || rig.Editor.CurrentModel.Text == newer);

        rig.Editor.SetCaret(newer.IndexOf("this.", StringComparison.Ordinal) + 5);
        rig.Editor.RequestCompletion();
        Assert.Contains(rig.Editor.CompletionRows, row => row.Item.InsertText == "newName");
        Assert.DoesNotContain(rig.Editor.CompletionRows, row => row.Item.InsertText == "oldName");
        Assert.Equal(newer, rig.Editor.CurrentModel!.Text);
    }

    [AvaloniaFact]
    public async Task An_obsolete_analysis_result_is_dropped()
    {
        using var rig = new Rig();
        using var gate = new ManualResetEventSlim(false);
        Func<string, DiagnosticsOptions, IReadOnlyList<Diagnostic>> analyze = rig.Editor.Analyzer;
        rig.Editor.Analyzer = (text, options) =>
        {
            gate.Wait(TimeSpan.FromSeconds(10));
            return analyze(text, options);
        };
        rig.Editor.SetContent(ServerFunction + "echo(\"a\");\n}");
        Task running = rig.Editor.AnalyzeNowAsync();
        rig.Editor.ReplaceText(ServerFunction + "\n}");
        gate.Set();
        await running;
        Assert.Empty(rig.Editor.HintGenerator.Hints);
        Assert.True(rig.Editor.CurrentModel is null || rig.Editor.CurrentModel.Text == rig.Editor.Text);
    }

    [AvaloniaFact]
    public async Task Storms_of_changes_collapse_into_one_analysis()
    {
        using var rig = new Rig();
        var classes = new FakeClasses().Set("Util", ClassState.Readable, "function hello() { }");
        rig.Editor.ClassSource = classes;
        await rig.TextAsync("join(\"Util\");\n" + ServerFunction + "this.\n}", "this.");
        await Task.Delay(400);
        TestUi.Settle();
        int runs = rig.Editor.AnalysisRuns;
        for (int index = 0; index < 50; index++) classes.RaiseChanged();
        await Task.Delay(800);
        TestUi.Settle();
        Assert.Equal(runs + 1, rig.Editor.AnalysisRuns);
    }

    // ---- the window ------------------------------------------------------------------------------------------------------------

    [AvaloniaFact]
    public async Task Definition_in_another_script_opens_its_window_at_the_function()
    {
        using TestSession test = Helpers.Session();
        test.Fake.ClassList.Add(new RcClass("Util", string.Empty));
        // The index exists before the list answer arrives (an index made later asks for the list again and waits for it).
        ScriptsSession.For(test.Context);
        test.Fake.RaiseWeaponList([]);
        await ApiDefinitionCatalog.WhenLoadedAsync();
        const string utilText = "// tools\nfunction hello() { }";
        test.Fake.ClassList[0] = new RcClass("Util", utilText);
        EditorWindow bow = Helpers.OpenEditor(test, new ScriptRequest(ShellKind.Weapon, "Bow"));
        string weapon = "join(\"Util\");\n" + ServerFunction + "hello();\n}";
        test.Fake.RaiseScript(ProtocolKind.Weapon, "Bow", weapon);
        TestUi.Settle();
        bow.Editor.SetCaret(weapon.IndexOf("hello", StringComparison.Ordinal) + 2);
        bow.Editor.FocusText();
        TestUi.PressKey(bow, Key.F12);

        EditorWindow? util = null;
        await TestUi.WaitUntilAsync(() => (util = Helpers.Editors(test).FirstOrDefault(window => window.Target is ClassTarget)) is not null, what: "the class window");
        test.Fake.RaiseScript(ProtocolKind.Class, "Util", utilText);
        await TestUi.WaitUntilAsync(() => util!.Editor.Editor.SelectionLength == "hello".Length, what: "the function selected");
        Assert.Equal(utilText.IndexOf("hello", StringComparison.Ordinal), util!.Editor.Editor.SelectionStart);

        // A class that is not in the list opens nothing; the status line of the window says why.
        bow.Editor.ReplaceText("join(\"Nope\");\n" + ServerFunction + "\n}");
        bow.Editor.SetCaret(7);
        bow.Editor.FocusText();
        TestUi.PressKey(bow, Key.F12);
        Assert.Contains("No class named Nope", bow.StatusMessage, StringComparison.Ordinal);
        Assert.Equal(2, Helpers.Editors(test).Count);
    }

    [AvaloniaFact]
    public async Task Analysis_prefetches_the_classes_the_script_joins()
    {
        // Reference warnings and hints off: only the early reading after the analysis asks for the classes.
        using var rig = new Rig(options => options with { LspReferences = false, LspParameterHints = false });
        var fake = new FakeRcSession { IsNcConnected = true, IsNcAuthenticated = true };
        fake.ClassList.Add(new RcClass("Util", string.Empty));
        fake.ClassList.Add(new RcClass("Tools", string.Empty));
        using var index = new ServerClassIndex(() => fake, new OpenScriptRegistry(), () => DateTime.UtcNow, ServerClassIndexOptions.Default);
        index.Refresh();
        fake.RaiseWeaponList([]);
        rig.Editor.ClassSource = index;
        await rig.TextAsync("join(\"Util\");\nimport Tools;\njoin(\"../secret\");\n" + ServerFunction + "\n}");
        string[] asked = fake.CallsTo(nameof(IRcSession.RequestClassScriptAsync)).Select(call => call.Argument<string>(0)).ToArray();
        Assert.Equal(["Util", "Tools"], asked);

        // With the classes option off nothing is asked.
        using var off = new Rig(options => options with { LspClasses = false });
        var second = new FakeRcSession { IsNcConnected = true, IsNcAuthenticated = true };
        second.ClassList.Add(new RcClass("Util", string.Empty));
        using var other = new ServerClassIndex(() => second, new OpenScriptRegistry(), () => DateTime.UtcNow, ServerClassIndexOptions.Default);
        other.Refresh();
        second.RaiseWeaponList([]);
        off.Editor.ClassSource = other;
        await off.TextAsync("join(\"Util\");\n" + ServerFunction + "this.\n}", "this.");
        off.Complete();
        Assert.Empty(second.CallsTo(nameof(IRcSession.RequestClassScriptAsync)));
    }

    [AvaloniaFact]
    public async Task Usages_in_another_open_script_open_it_there()
    {
        using TestSession test = Helpers.Session();
        test.Fake.ClassList.Add(new RcClass("Util", string.Empty));
        ScriptsSession.For(test.Context);
        test.Fake.RaiseWeaponList([]);
        await ApiDefinitionCatalog.WhenLoadedAsync();
        EditorWindow util = Helpers.OpenEditor(test, new ScriptRequest(ShellKind.Class, "Util"));
        test.Fake.RaiseScript(ProtocolKind.Class, "Util", "public function hello() { }");
        EditorWindow bow = Helpers.OpenEditor(test, new ScriptRequest(ShellKind.Weapon, "Bow"));
        string weapon = "import Util;\n" + ServerFunction + "hello();\n}";
        test.Fake.RaiseScript(ProtocolKind.Weapon, "Bow", weapon);
        TestUi.Settle();

        util.Editor.SetCaret("public function hel".Length);
        util.Editor.FocusText();
        TestUi.PressKey(util, Key.F12, RawInputModifiers.Shift);
        await TestUi.WaitUntilAsync(() => util.Editor.IsUsagesOpen, what: "the usages");
        Assert.Equal(["Util:1  public function hello() { }", "Bow:3  hello();"], util.Editor.UsageRows);
        TestUi.PressKey(util, Key.Down);
        TestUi.PressKey(util, Key.Enter);
        await TestUi.WaitUntilAsync(() => bow.Editor.Editor.SelectionLength == "hello".Length, what: "the use selected in the weapon");
        Assert.Equal(weapon.IndexOf("hello", StringComparison.Ordinal), bow.Editor.Editor.SelectionStart);
    }

    [AvaloniaFact]
    public async Task Live_text_option_stops_publishing()
    {
        using TestSession test = Helpers.Session(options: options => options with { LspLiveText = false });
        test.Fake.ClassList.Add(new RcClass("Util", string.Empty));
        test.Fake.RaiseWeaponList([]);
        ScriptsSession scripts = ScriptsSession.For(test.Context);
        EditorWindow util = Helpers.OpenEditor(test, new ScriptRequest(ShellKind.Class, "Util"));
        test.Fake.RaiseScript(ProtocolKind.Class, "Util", "function first() { }");
        TestUi.Settle();
        // Fix round 1: off, the window says only that the class is open (no text), so the index never asks the server for it.
        Assert.True(scripts.OpenScripts.IsOpen(ProtocolKind.Class, "Util"));
        Assert.False(scripts.OpenScripts.TryGet(ProtocolKind.Class, "Util", out _));
        util.Editor.ReplaceText("function first() { }\nfunction added() { }");
        await Task.Delay(400);
        TestUi.Settle();
        Assert.False(scripts.OpenScripts.TryGet(ProtocolKind.Class, "Util", out _));

        // Turned on: the window publishes its text; turned off again: it takes it back.
        test.Environment.SetOptions(options => options with { LspLiveText = true });
        TestUi.Settle();
        Assert.True(scripts.OpenScripts.TryGet(ProtocolKind.Class, "Util", out string published));
        Assert.Contains("added", published, StringComparison.Ordinal);
        test.Environment.SetOptions(options => options with { LspLiveText = false });
        TestUi.Settle();
        Assert.True(scripts.OpenScripts.IsOpen(ProtocolKind.Class, "Util"));
        Assert.False(scripts.OpenScripts.TryGet(ProtocolKind.Class, "Util", out _));

        // Closed: forgotten.
        util.Close();
        TestUi.Settle();
        Assert.False(scripts.OpenScripts.IsOpen(ProtocolKind.Class, "Util"));
    }

    // ---- fix round 1 ---------------------------------------------------------------------------------------------------------

    [AvaloniaFact]
    public async Task Live_text_off_leaves_a_dirty_class_window_alone()
    {
        using TestSession test = Helpers.Session(options: options => options with { LspLiveText = false });
        test.Fake.ClassList.Add(new RcClass("Util", string.Empty));
        ScriptsSession scripts = ScriptsSession.For(test.Context);
        test.Fake.RaiseWeaponList([]);
        await ApiDefinitionCatalog.WhenLoadedAsync();
        EditorWindow util = Helpers.OpenEditor(test, new ScriptRequest(ShellKind.Class, "Util"));
        const string server = "function first() { }";
        test.Fake.RaiseScript(ProtocolKind.Class, "Util", server);
        TestUi.Settle();
        util.Editor.FocusText();
        util.Editor.SetCaret(server.Length);
        TestUi.TypeText(util, "\nfunction added() { }");
        Assert.True(util.IsDirty);
        Assert.True(util.Editor.Editor.Document.UndoStack.CanUndo);
        int requests = test.Fake.CallsTo(nameof(IRcSession.RequestClassScriptAsync)).Count;

        // Another editor reads the class: nothing is asked of the server and it never sees the live text.
        EditorWindow bow = Helpers.OpenEditor(test, new ScriptRequest(ShellKind.Weapon, "Bow"));
        string weapon = "join(\"Util\");\n" + ServerFunction + "this.\n}";
        test.Fake.RaiseScript(ProtocolKind.Weapon, "Bow", weapon);
        TestUi.Settle();
        bow.Editor.SetCaret(weapon.IndexOf("this.", StringComparison.Ordinal) + 5);
        bow.Editor.RequestCompletion();
        await bow.Editor.AnalyzeNowAsync();
        await Task.Delay(300);
        TestUi.Settle();
        Assert.DoesNotContain(bow.Editor.CompletionRows, row => row.Item.InsertText is "added" or "first");
        Assert.Equal(requests, test.Fake.CallsTo(nameof(IRcSession.RequestClassScriptAsync)).Count);

        // Even when the same server text arrives for someone else, the dirty window offers nothing and keeps its undo history.
        test.Fake.RaiseScript(ProtocolKind.Class, "Util", server);
        TestUi.Settle();
        Assert.False(util.IsReloadOffered);
        Assert.True(util.Editor.Editor.Document.UndoStack.CanUndo);
        Assert.Contains("added", util.Editor.Text, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task A_dot_or_colons_typed_while_the_list_is_open_show_members()
    {
        using var rig = new Rig();
        rig.Editor.ClassSource = new FakeClasses().Set("Util", ClassState.Readable, "public function hello() { }");
        await rig.TextAsync(ServerFunction + "\n}", ServerFunction);
        TestUi.TypeText(rig.Host, "pl");
        await TestUi.WaitUntilAsync(() => rig.Editor.IsCompletionOpen, what: "the list while typing");
        foreach (char letter in "ayer") TestUi.TypeText(rig.Host, letter.ToString());
        Assert.True(rig.Editor.IsCompletionOpen);
        TestUi.TypeText(rig.Host, ".");
        await TestUi.WaitUntilAsync(() => rig.Editor.CompletionRows.Any(row => row.Item.InsertText == "account"), what: "the members after the dot");

        // "::" with no list open: the public functions of the class.
        await rig.TextAsync(ServerFunction + "\n}", ServerFunction);
        TestUi.TypeText(rig.Host, "Util:");
        TestUi.TypeText(rig.Host, ":");
        await TestUi.WaitUntilAsync(() => rig.Editor.CompletionRows.Any(row => row.Item.InsertText == "hello"), what: "the functions after ::");

        // "(" with the list open: the list goes and the signature help comes.
        await rig.TextAsync(ServerFunction + "\n}", ServerFunction);
        TestUi.TypeText(rig.Host, "ec");
        await TestUi.WaitUntilAsync(() => rig.Editor.IsCompletionOpen, what: "the list for ec");
        TestUi.TypeText(rig.Host, "ho");
        TestUi.TypeText(rig.Host, "(");
        Assert.False(rig.Editor.IsCompletionOpen);
        await TestUi.WaitUntilAsync(() => rig.Editor.IsSignatureOpen && rig.Editor.SignatureText.Contains("echo", StringComparison.Ordinal), what: "the signature");
    }

    [AvaloniaFact]
    public async Task Typing_never_builds_a_big_model_on_the_ui_thread()
    {
        using var rig = new Rig();
        string filler = string.Concat(Enumerable.Repeat("// some words of a comment to make the script long enough\n", 720));
        string text = ServerFunction + "player.\n}\n" + filler;
        Assert.InRange(text.Length, 40 * 1024, ScriptEditorControl.ExplicitModelCharacters);
        int caret = text.IndexOf("player.", StringComparison.Ordinal) + 7;

        // Typing, the hover and the signature help: no model is built on the UI thread for this 40 Ki text.
        rig.Editor.SetContent(text);
        rig.Editor.SetCaret(caret);
        rig.Editor.FocusText();
        int builds = rig.Editor.UiThreadModelBuilds;
        rig.Editor.ShowHover(caret - 3);
        TestUi.TypeText(rig.Host, "ac");
        await TestUi.WaitUntilAsync(() => rig.Editor.IsCompletionOpen, what: "the list while typing");
        rig.Editor.UpdateSignature();
        Assert.Equal(builds, rig.Editor.UiThreadModelBuilds);

        // Ctrl+Space on a new version of it: built at once, and the members are there.
        rig.Editor.ReplaceText(text);
        TestUi.PressKey(rig.Host, Key.Escape);
        rig.Editor.ReplaceText(text.Replace("player.", "player.ac", StringComparison.Ordinal) + " ");
        rig.Editor.SetCaret(caret + 2);
        TestUi.PressKey(rig.Host, Key.Space, RawInputModifiers.Control);
        Assert.Equal(builds + 1, rig.Editor.UiThreadModelBuilds);
        Assert.Contains(rig.Editor.CompletionRows, row => row.Item.InsertText == "account");

        // Over 128 Ki even an explicit request waits for the background model: the old completion, and F12 says so.
        string big = text + string.Concat(Enumerable.Repeat(filler, 3));
        Assert.True(big.Length > ScriptEditorControl.ExplicitModelCharacters);
        rig.Editor.SetContent(big);
        rig.Editor.SetCaret(caret);
        rig.Editor.FocusText();
        builds = rig.Editor.UiThreadModelBuilds;
        rig.Editor.RequestCompletion();
        Assert.DoesNotContain(rig.Editor.CompletionRows, row => row.Item.InsertText == "account");
        TestUi.PressKey(rig.Host, Key.Escape);
        TestUi.PressKey(rig.Host, Key.F12);
        Assert.Contains("still being analysed", rig.Editor.NavigationStatus, StringComparison.Ordinal);
        Assert.Equal(builds, rig.Editor.UiThreadModelBuilds);

        // The background model arrives: the members come back.
        await rig.Editor.AnalyzeNowAsync();
        Assert.NotNull(rig.Editor.CurrentModel);
        Assert.Contains("account", rig.Complete());
    }

    [AvaloniaFact]
    public async Task Classes_option_off_does_not_listen_to_the_classes()
    {
        using var rig = new Rig(options => options with { LspClasses = false });
        var classes = new FakeClasses().Set("Util", ClassState.Readable, "function hello() { }");
        rig.Editor.ClassSource = classes;
        Assert.Equal(0, classes.Subscribers);
        await rig.TextAsync("join(\"Util\");\n" + ServerFunction + "\n}");
        int runs = rig.Editor.AnalysisRuns;
        classes.RaiseChanged();
        await Task.Delay(500);
        TestUi.Settle();
        Assert.Equal(runs, rig.Editor.AnalysisRuns);

        rig.Env.SetOptions(options => options with { LspClasses = true });
        Assert.Equal(1, classes.Subscribers);
        rig.Env.SetOptions(options => options with { LspClasses = false });
        Assert.Equal(0, classes.Subscribers);
    }

    [AvaloniaFact]
    public async Task The_usages_list_leaves_keys_to_the_find_bar()
    {
        using var rig = new Rig();
        await rig.TextAsync("function hello() {\n}\n" + ServerFunction + "hello();\n}", "function hel");
        TestUi.PressKey(rig.Host, Key.F12, RawInputModifiers.Shift);
        await TestUi.WaitUntilAsync(() => rig.Editor.IsUsagesOpen, what: "the usages");
        rig.Editor.ShowFind(false);
        TestUi.Settle();
        TestUi.PressKey(rig.Host, Key.Escape);
        Assert.False(rig.Editor.IsFindOpen);
        Assert.True(rig.Editor.IsUsagesOpen);
    }

    [AvaloniaFact]
    public async Task Closing_the_window_saves_the_use_counts()
    {
        using TestSession test = Helpers.Session();
        await ApiDefinitionCatalog.WhenLoadedAsync();
        EditorWindow bow = Helpers.OpenEditor(test, new ScriptRequest(ShellKind.Weapon, "Bow"));
        string weapon = ServerFunction + "player.acc\n}";
        test.Fake.RaiseScript(ProtocolKind.Weapon, "Bow", weapon);
        TestUi.Settle();
        bow.Editor.SetCaret(weapon.IndexOf("player.acc", StringComparison.Ordinal) + 10);
        bow.Editor.RequestCompletion();
        bow.Editor.CompletionList.SelectedItem = bow.Editor.CompletionRows.First(row => row.Item.InsertText == "account");
        Assert.True(bow.Editor.AcceptCompletion());
        Assert.Same(CompletionUsageStore.Shared(CompletionUsageStore.PathIn(test.Services.Paths)), bow.Editor.Usage);

        bow.Close();
        string path = CompletionUsageStore.PathIn(test.Services.Paths);
        await TestUi.WaitUntilAsync(() => File.Exists(path), what: "the use counts on disk");
        await TestUi.WaitUntilAsync(() => CompletionUsageStore.Load(path).Score("player.account") > 0, what: "the count saved");
    }

    [Fact]
    public void Usage_store_leaves_a_file_it_could_not_read_alone()
    {
        // A file locked for a moment is no bad file: it is neither moved aside nor written over in this run.
        if (!OperatingSystem.IsWindows()) return;
        string folder = Path.Combine(Path.GetTempPath(), "rc-usage-" + Guid.NewGuid().ToString("N"));
        try
        {
            string path = Path.Combine(folder, CompletionUsageStore.FileName);
            var usage = new CompletionUsage();
            usage.Record("player.account");
            CompletionUsageStore.Save(path, usage);
            string saved = File.ReadAllText(path);

            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.Equal(0, CompletionUsageStore.Load(path).Count);
            }

            Assert.True(File.Exists(path));
            Assert.Single(Directory.GetFiles(folder));
            CompletionUsageStore.Save(path, new CompletionUsage());
            Assert.Equal(saved, File.ReadAllText(path));

            // Read again once it can be: the counts are back and saving works again.
            Assert.True(CompletionUsageStore.Load(path).Score("player.account") > 0);
            CompletionUsageStore.Save(path, new CompletionUsage());
            Assert.Equal(0, CompletionUsageStore.Load(path).Count);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    [AvaloniaFact]
    public async Task A_dot_typed_in_a_long_script_shows_the_members_when_the_model_arrives()
    {
        using var rig = new Rig();
        string filler = string.Concat(Enumerable.Repeat("// some words of a comment to make the script long enough\n", 720));
        string text = ServerFunction + "\n}\n" + filler;
        Assert.True(text.Length > ScriptEditorControl.TypingModelCharacters);
        rig.Editor.SetContent(text);
        rig.Editor.SetCaret(ServerFunction.Length);
        rig.Editor.FocusText();
        int builds = rig.Editor.UiThreadModelBuilds;

        TestUi.TypeText(rig.Host, "player.");
        await TestUi.WaitUntilAsync(() => rig.Editor.IsCompletionOpen && rig.Editor.CompletionRows.Any(row => row.Item.InsertText == "account"),
            what: "the members once the background model is there");
        Assert.Equal(builds, rig.Editor.UiThreadModelBuilds);

        // The caret moved away before the model came: nothing opens there.
        TestUi.PressKey(rig.Host, Key.Escape);
        TestUi.TypeText(rig.Host, "account;\n  player.");
        TestUi.PressKey(rig.Host, Key.Left);
        await rig.Editor.AnalyzeNowAsync();
        TestUi.Settle();
        Assert.False(rig.Editor.IsCompletionOpen);
    }

    // ---- Ctrl over a name: the link to its definition ----------------------------------------------------------------------

    // Moves the pointer over the character at an offset, with Ctrl held or not.
    private static void PointAt(Rig rig, int offset, bool control)
    {
        TextView view = rig.Editor.Editor.TextArea.TextView;
        view.EnsureVisualLines();
        TextLocation location = rig.Editor.Editor.Document.GetLocation(offset);
        Point inView = view.GetVisualPosition(new TextViewPosition(location), VisualYPosition.LineMiddle) - view.ScrollOffset + new Point(2, 0);
        Point point = view.TranslatePoint(inView, rig.Host) ?? throw new InvalidOperationException("no point");
        rig.Host.MouseMove(point, control ? RawInputModifiers.Control : RawInputModifiers.None);
        TestUi.Settle();
    }

    // Whether the text at an offset is drawn underlined.
    private static bool IsUnderlined(Rig rig, int offset)
    {
        TextView view = rig.Editor.Editor.TextArea.TextView;
        view.EnsureVisualLines();
        int line = rig.Editor.Editor.Document.GetLineByOffset(offset).LineNumber;
        VisualLine? visual = view.GetVisualLine(line);
        if (visual is null) return false;
        int column = offset - visual.FirstDocumentLine.Offset;
        VisualLineElement? element = visual.Elements.FirstOrDefault(item => column >= item.RelativeTextOffset && column < item.RelativeTextOffset + item.DocumentLength);
        return element?.TextRunProperties.TextDecorations is { Count: > 0 } decorations
            && decorations.Any(decoration => decoration.Location == TextDecorationLocation.Underline);
    }

    [AvaloniaFact]
    public async Task Ctrl_over_an_argument_with_a_parameter_name_before_it_underlines_it()
    {
        using var rig = new Rig();
        string text = "function hello(pairs) {\n}\nfunction other() {\n}\n" + ServerFunction + "hello(other());\n}";
        await rig.TextAsync(text);
        TextView view = rig.Editor.Editor.TextArea.TextView;
        int argument = text.IndexOf("other());", StringComparison.Ordinal);
        int line = rig.Editor.Editor.Document.GetLineByOffset(argument).LineNumber;
        await TestUi.WaitUntilAsync(() => view.GetVisualLine(line)?.Elements.Any(element => element is ParameterHintElement) == true, what: "the parameter name");

        PointAt(rig, argument + 2, control: true);
        Assert.Equal((argument, 5), rig.Editor.LinkRange);
        Assert.True(IsUnderlined(rig, argument));
        PointAt(rig, argument + 2, control: false);
        Assert.Null(rig.Editor.LinkRange);
        Assert.False(IsUnderlined(rig, argument));
    }

    [AvaloniaFact]
    public async Task Ctrl_over_a_name_that_can_be_followed_underlines_it()
    {
        using var rig = new Rig();
        string text = "function hello() {\n}\n" + ServerFunction + "hello();\n  nothingHere();\n}";
        await rig.TextAsync(text);
        int call = text.IndexOf("hello();", StringComparison.Ordinal) + 1;
        int unknown = text.IndexOf("nothingHere", StringComparison.Ordinal) + 1;

        // Without Ctrl: nothing.
        PointAt(rig, call, control: false);
        Assert.Null(rig.Editor.LinkRange);
        Assert.False(IsUnderlined(rig, call));

        // Ctrl held over the call: the name is underlined and the pointer is a hand.
        PointAt(rig, call, control: true);
        Assert.Equal((call - 1, "hello".Length), rig.Editor.LinkRange);
        Assert.True(IsUnderlined(rig, call));
        Assert.True(rig.Editor.IsLinkCursorShown);

        // Ctrl released: gone.
        TestUi.ReleaseKey(rig.Host, Key.LeftCtrl);
        Assert.Null(rig.Editor.LinkRange);
        Assert.False(IsUnderlined(rig, call));
        Assert.False(rig.Editor.IsLinkCursorShown);

        // The text view has its own I-beam again, not a local value put over it (that would leave the default arrow for good).
        TextView view = rig.Editor.Editor.TextArea.TextView;
        Assert.False(view.IsSet(InputElement.CursorProperty));
        Assert.NotNull(view.Cursor);
        PointAt(rig, call, control: false);
        Assert.NotNull(view.Cursor);

        // Ctrl pressed again with the pointer still there: back.
        TestUi.HoldKey(rig.Host, Key.LeftCtrl, RawInputModifiers.Control);
        Assert.Equal((call - 1, "hello".Length), rig.Editor.LinkRange);
        TestUi.ReleaseKey(rig.Host, Key.LeftCtrl);

        // A name nothing defines: no link.
        PointAt(rig, unknown, control: true);
        Assert.Null(rig.Editor.LinkRange);
        Assert.False(IsUnderlined(rig, unknown));

        // An edit takes it away.
        PointAt(rig, call, control: true);
        Assert.NotNull(rig.Editor.LinkRange);
        rig.Editor.Editor.Document.Insert(text.Length, " ");
        TestUi.Settle();
        Assert.Null(rig.Editor.LinkRange);
        Assert.False(rig.Editor.IsLinkCursorShown);
    }

    [AvaloniaFact]
    public async Task No_link_with_go_to_definition_off()
    {
        using var rig = new Rig(options => options with { LspDefinition = false });
        string text = "function hello() {\n}\n" + ServerFunction + "hello();\n}";
        await rig.TextAsync(text);
        int call = text.IndexOf("hello();", StringComparison.Ordinal) + 1;
        PointAt(rig, call, control: true);
        Assert.Null(rig.Editor.LinkRange);
        Assert.False(IsUnderlined(rig, call));
        Assert.False(rig.Editor.IsLinkCursorShown);
    }
}
