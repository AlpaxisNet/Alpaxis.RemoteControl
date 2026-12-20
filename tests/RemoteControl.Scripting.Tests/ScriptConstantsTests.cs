using System.Diagnostics;
using System.Text;
using RemoteControl.Scripting.Intelligence;
using RemoteControl.Scripting.Semantics;

namespace RemoteControl.Scripting.Tests;

// The constants a script declares (const NAME = value;) and the side of the script its constants and enums belong to. The server
// compiles the part before //#CLIENTSIDE and the part after it as two scripts; a constant is replaced by its value when its part
// is compiled, from its declaration on, and is written with the case of its declaration.
public sealed class ScriptConstantsTests
{
    private sealed class FakeClassSource : IClassSource
    {
        private readonly Dictionary<string, ClassSummary> _classes = new(StringComparer.OrdinalIgnoreCase);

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

        public ClassLookup FindClass(string name) =>
            _classes.TryGetValue(name, out ClassSummary? summary)
                ? new ClassLookup(ClassState.Readable, summary.Name, summary)
                : new ClassLookup(ClassState.Missing, name, null);

        public ClassLookup FindWeapon(string name) => new(ClassState.Missing, name, null);

        public ClassLookup FindNpc(string name) => new(ClassState.Missing, name, null);
    }

    private static readonly ApiDefinitionSet Api = ApiDefinitionSet.Create(
    [
        new ApiDefinition("echo", "function", ["text"], scope: "server", description: "Writes to the RC chat."),
        new ApiDefinition("seteffectmode", "function", ["mode"], scope: "script"),
    ]);

    // The script of the user's report. Its lines end in "\n" whatever the checkout made of the line breaks of this file; the
    // tests of the model run it with "\r\n" too.
    private static readonly string Report = """
        // Drawing modes of seteffectmode: 0 light, 1 normal, 2 shadow.
        const MODE_LIGHT = 0;
        const MODE_NORMAL = 1;
        const MODE_SHADOW = 2;
        const WORLD_IMG = 18730;
        const DEFAULT_IMAGE = "light4.png";
        // The index of the image in the level.
        const SCRIPT_IMG = 200;
        function onCreated() {
          echo(|);
        }
        """.ReplaceLineEndings("\n");

    // The line breaks a script may have: the model reads both alike.
    public static TheoryData<string> LineBreaks => new() { "\n", "\r\n" };

    private static IntelligenceContext Context(string text, IClassSource? classes = null) =>
        new(ScriptModel.Build(text), Api, classes ?? NoClassSource.Instance, NoGameNames.Instance);

    private static (string Text, int Caret) Split(string textWithCaret)
    {
        int caret = textWithCaret.IndexOf('|', StringComparison.Ordinal);
        Assert.True(caret >= 0, "the text needs a caret marker");
        return (textWithCaret.Remove(caret, 1), caret);
    }

    private static CompletionResult? Complete(string textWithCaret, IClassSource? classes = null, CompletionTrigger trigger = CompletionTrigger.UserRequested)
    {
        (string text, int caret) = Split(textWithCaret);
        return ScriptIntelligence.Complete(Context(text, classes), caret, trigger);
    }

    private static string[] Names(string textWithCaret, IClassSource? classes = null) =>
        Complete(textWithCaret, classes)?.Items.Select(item => item.InsertText).ToArray() ?? [];

    private static string[] Constants(string textWithCaret, IClassSource? classes = null) =>
        Complete(textWithCaret, classes)?.Items.Where(item => item.Kind == CompletionItemKind.Constant).Select(item => item.InsertText).ToArray() ?? [];

    private static HoverContent? HoverAt(string text, string word, int occurrence = 0, IClassSource? classes = null)
    {
        int at = -1;
        for (int i = 0; i <= occurrence; i++)
        {
            at = text.IndexOf(word, at + 1, StringComparison.Ordinal);
        }

        Assert.True(at >= 0, word + " is in the text");
        return ScriptIntelligence.Hover(Context(text, classes), at + 1);
    }

    private static int Nth(string text, string word, int occurrence)
    {
        int at = -1;
        for (int i = 0; i <= occurrence; i++)
        {
            at = text.IndexOf(word, at + 1, StringComparison.Ordinal);
        }

        return at;
    }

    [Theory]
    [MemberData(nameof(LineBreaks))]
    public void The_model_records_each_constant_with_its_value_type_and_comment(string lineBreak)
    {
        (string text, _) = Split(Report.ReplaceLineEndings(lineBreak));
        ScriptModel model = ScriptModel.Build(text);

        Assert.Equal(["MODE_LIGHT", "MODE_NORMAL", "MODE_SHADOW", "WORLD_IMG", "DEFAULT_IMAGE", "SCRIPT_IMG"], model.Constants.Select(constant => constant.Name).ToArray());

        ConstantInfo light = model.Constants[0];
        Assert.Equal(text.IndexOf("MODE_LIGHT", StringComparison.Ordinal), light.NameStart);
        Assert.Equal("0", light.Literal);
        Assert.Equal("number", light.Type);
        Assert.Equal("0", light.Value);
        Assert.Equal(ScriptSide.Server, light.Side);
        Assert.Equal("Drawing modes of seteffectmode: 0 light, 1 normal, 2 shadow.", light.Doc);
        // The declaration ends after its ";", before the line break, however long the break is.
        Assert.Equal(text.IndexOf("0;", light.NameStart, StringComparison.Ordinal) + "0;".Length, light.End);
        Assert.Equal(text.IndexOf("const MODE_NORMAL", StringComparison.Ordinal) - lineBreak.Length, light.End);

        // A comment belongs to the declaration right under it only.
        Assert.Equal(string.Empty, model.Constants[1].Doc);

        ConstantInfo image = model.Constants[4];
        Assert.Equal("\"light4.png\"", image.Literal);
        Assert.Equal("string", image.Type);
        Assert.Equal("The index of the image in the level.", model.Constants[5].Doc);
    }

    [Theory]
    [MemberData(nameof(LineBreaks))]
    public void The_model_reads_literals_expressions_and_documentation_comments(string lineBreak)
    {
        string text = """
            /** The speed of a walk, in tiles per second. */
            const SPEED = -0.5;
            const ON = true;
            const NOTHING = null;
            const TWICE = SPEED * 2;
            function f() {
              const INSIDE = 'x';
            }
            const UNFINISHED = 3
            const NEXT = 4;
            """.ReplaceLineEndings(lineBreak);
        ScriptModel model = ScriptModel.Build(text);
        Dictionary<string, ConstantInfo> byName = model.Constants.ToDictionary(constant => constant.Name);

        Assert.Equal("-0.5", byName["SPEED"].Literal);
        Assert.Equal("number", byName["SPEED"].Type);
        Assert.Equal("The speed of a walk, in tiles per second.", byName["SPEED"].Doc);
        Assert.Equal(("true", "bool"), (byName["ON"].Literal, byName["ON"].Type));
        Assert.Equal(("null", "null"), (byName["NOTHING"].Literal, byName["NOTHING"].Type));
        Assert.Null(byName["TWICE"].Literal);
        Assert.Equal(string.Empty, byName["TWICE"].Type);
        Assert.Equal("SPEED * 2", byName["TWICE"].Value);

        // A declaration inside a function is a constant of the script too; a missing semicolon ends the value at the next statement.
        Assert.Equal("'x'", byName["INSIDE"].Literal);
        Assert.Equal("3", byName["UNFINISHED"].Value);
        Assert.Equal("4", byName["NEXT"].Value);
    }

    [Fact]
    public void What_is_not_a_declaration_is_no_constant()
    {
        string text = """
            // const IN_COMMENT = 1;
            echo("const IN_STRING = 2;");
            CONST UPPER = 3;
            const NO_VALUE;
            const = 4;
            const 5 = 6;
            """.ReplaceLineEndings("\n");
        Assert.Empty(ScriptModel.Build(text).Constants);
    }

    [Fact]
    public void Constants_and_enums_belong_to_the_side_they_are_declared_on()
    {
        string text = "const S = 1;\nenum ServerEnum { A }\n//#CLIENTSIDE\nconst C = 2;\nenum ClientEnum { B }\n";
        ScriptModel model = ScriptModel.Build(text);
        Assert.Equal([ScriptSide.Server, ScriptSide.Client], model.Constants.Select(constant => constant.Side).ToArray());
        Assert.Equal([ScriptSide.Server, ScriptSide.Client], model.Enums.Select(enumeration => enumeration.Side).ToArray());

        // Without the marker the whole script is the server's.
        Assert.All(ScriptModel.Build("const S = 1;\nenum E { A }\nfunction f() { const T = 2; }").Constants, constant => Assert.Equal(ScriptSide.Server, constant.Side));
    }

    [Fact]
    public void Completion_offers_the_constants_with_their_type_and_value()
    {
        Assert.Equal(["MODE_LIGHT", "MODE_NORMAL", "MODE_SHADOW"], Constants(Report.Replace("echo(|", "echo(MODE_|", StringComparison.Ordinal)).Order().ToArray());

        CompletionItem light = Complete(Report.Replace("echo(|", "echo(MODE_L|", StringComparison.Ordinal))!.Items[0];
        Assert.Equal("MODE_LIGHT", light.InsertText);
        Assert.Equal(CompletionItemKind.Constant, light.Kind);
        Assert.Equal("Constant", light.KindLabel);
        Assert.StartsWith("const MODE_LIGHT = 0", light.Summary, StringComparison.Ordinal);
        Assert.Contains("Type: number", light.Info, StringComparison.Ordinal);
        Assert.Contains("Drawing modes of seteffectmode", light.Info, StringComparison.Ordinal);

        CompletionItem image = Complete(Report.Replace("echo(|", "echo(DEFAULT_I|", StringComparison.Ordinal))!.Items[0];
        Assert.Equal("DEFAULT_IMAGE", image.InsertText);
        Assert.StartsWith("const DEFAULT_IMAGE = \"light4.png\"", image.Summary, StringComparison.Ordinal);
        Assert.Contains("Type: string", image.Info, StringComparison.Ordinal);

        // While typing (the list opens by itself after two characters) the constants are there too.
        (string text, int caret) = Split(Report.Replace("echo(|", "echo(MO|", StringComparison.Ordinal));
        CompletionResult? typed = ScriptIntelligence.Complete(Context(text), caret, CompletionTrigger.Interactive);
        Assert.Contains(typed!.Items, item => item.InsertText == "MODE_SHADOW");
    }

    [Fact]
    public void Completion_offers_constants_in_every_expression_and_ranks_them_with_the_variables()
    {
        foreach (string place in new[] { "if (MODE_|", "temp.x = MODE_|", "while (temp.i < MODE_|", "return MODE_|", "temp.a = {MODE_|", "seteffectmode(1, MODE_|" })
        {
            Assert.Equal(["MODE_LIGHT", "MODE_NORMAL", "MODE_SHADOW"], Constants(Report.Replace("echo(|);", place, StringComparison.Ordinal)).Order().ToArray());
        }

        // A constant and a variable that match alike are in the same group, before the functions of the script and the API.
        string text = Report.Replace("echo(|);", "temp.modeX = 1;\n  mode|", StringComparison.Ordinal) + "\nfunction modeFunction() { }";
        string[] names = Names(text);
        Assert.True(Array.IndexOf(names, "MODE_LIGHT") >= 0);
        Assert.True(Array.IndexOf(names, "MODE_LIGHT") < Array.IndexOf(names, "modeFunction"));
    }

    [Fact]
    public void Completion_offers_no_constant_after_a_dot_in_a_string_or_in_a_comment()
    {
        Assert.Empty(Constants(Report.Replace("echo(|", "echo(this.MODE_|", StringComparison.Ordinal)));
        Assert.Empty(Constants(Report.Replace("echo(|", "echo(\"MODE_|", StringComparison.Ordinal)));
        Assert.Empty(Constants(Report.Replace("echo(|", "echo(); // MODE_|", StringComparison.Ordinal)));
        Assert.Empty(Constants(Report.Replace("echo(|", "echo(/* MODE_|", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_prefix_that_matches_nothing_offers_nothing()
    {
        CompletionResult? result = Complete(Report.Replace("echo(|", "echo(QZXW_|", StringComparison.Ordinal));
        Assert.NotNull(result);
        Assert.Empty(result.Items);
    }

    [Fact]
    public void A_constant_is_known_only_after_its_declaration_and_with_its_case()
    {
        // The server compiles the script in order: a name before its declaration is an ordinary variable.
        string text = "function early() {\n  echo(LATE_|);\n}\nconst LATE_ONE = 1;\nfunction later() { }";
        Assert.Empty(Constants(text));
        Assert.Equal(["LATE_ONE"], Constants(text.Replace("  echo(LATE_|);", "  echo(1);", StringComparison.Ordinal).Replace("function later() { }", "function later() { echo(LATE_|); }", StringComparison.Ordinal)));

        // Completion matches without case but inserts the declared spelling; hover and definition need that spelling.
        Assert.Equal(["MODE_LIGHT"], Constants(Report.Replace("echo(|", "echo(mode_li|", StringComparison.Ordinal)));
        string lower = Report.Replace("echo(|)", "echo(mode_light)", StringComparison.Ordinal);
        Assert.False(HoverAt(lower, "mode_light")?.Blocks[0].Text.StartsWith("const", StringComparison.Ordinal) ?? false);
        Assert.Null(Navigation.Definition(Context(lower), Nth(lower, "mode_light", 0) + 1));
    }

    [Fact]
    public void A_constant_is_known_only_on_its_side()
    {
        const string Both = "const SERVER_A = 1;\nfunction onCreated() { echo(SERVER_A); }\n//#CLIENTSIDE\nconst CLIENT_B = 2;\nfunction onPlayerEnters() { echo(CLIENT_B); }\n";

        // Client constant used on the client: offered, described, found.
        Assert.Equal(["CLIENT_B"], Constants(Both + "function f() { echo(CLIENT_|); }"));
        Assert.StartsWith("const CLIENT_B = 2", HoverAt(Both, "CLIENT_B", 1)!.Blocks[0].Text, StringComparison.Ordinal);
        Assert.Equal(Nth(Both, "CLIENT_B", 0), Navigation.Definition(Context(Both), Nth(Both, "CLIENT_B", 1) + 1)!.Offset);

        // Server constant used on the server: the same.
        Assert.Equal(["SERVER_A"], Constants(Both.Replace("echo(SERVER_A)", "echo(SERVER_|)", StringComparison.Ordinal)));
        Assert.StartsWith("const SERVER_A = 1", HoverAt(Both, "SERVER_A", 1)!.Blocks[0].Text, StringComparison.Ordinal);
        Assert.Equal(Nth(Both, "SERVER_A", 0), Navigation.Definition(Context(Both), Nth(Both, "SERVER_A", 1) + 1)!.Offset);

        // Client constant used on the server, server constant used on the client: unknown, and nothing is said about them.
        string crossed = "function onCreated() { echo(CLIENT_B); }\nconst SERVER_A = 1;\n//#CLIENTSIDE\nconst CLIENT_B = 2;\nfunction onPlayerEnters() { echo(SERVER_A); }\n";
        Assert.Empty(Constants(crossed.Replace("echo(CLIENT_B)", "echo(CLIENT_|)", StringComparison.Ordinal)));
        Assert.Empty(Constants(crossed.Replace("echo(SERVER_A)", "echo(SERVER_|)", StringComparison.Ordinal)));
        Assert.Null(HoverAt(crossed, "CLIENT_B", 0));
        Assert.Null(HoverAt(crossed, "SERVER_A", 1));
        Assert.Null(Navigation.Definition(Context(crossed), Nth(crossed, "CLIENT_B", 0) + 1));
        Assert.Null(Navigation.Definition(Context(crossed), Nth(crossed, "SERVER_A", 1) + 1));
        Assert.DoesNotContain(Gs2Diagnostics.Analyze(crossed), diagnostic => diagnostic.Message.Contains("CLIENT_B", StringComparison.Ordinal) || diagnostic.Message.Contains("SERVER_A", StringComparison.Ordinal));
    }

    [Fact]
    public void An_enum_is_known_only_on_its_side()
    {
        const string Text = "enum ServerColors { RED, GREEN }\nenum { SERVER_FREE }\nfunction onCreated() { echo(ServerColors.RED); }\n//#CLIENTSIDE\nenum ClientShapes { ROUND, SQUARE }\nenum { CLIENT_FREE }\nfunction onPlayerEnters() { echo(ClientShapes.ROUND); }\n";

        // On its side: the enum, its members after "Name.", the members of an enum without a name; hover and definition.
        Assert.Contains("ServerColors", Names(Text.Replace("echo(ServerColors.RED)", "echo(Server|)", StringComparison.Ordinal)));
        Assert.Contains("SERVER_FREE", Names(Text.Replace("echo(ServerColors.RED)", "echo(SERVER_F|)", StringComparison.Ordinal)));
        Assert.Equal(["GREEN", "RED"], Names(Text.Replace("echo(ServerColors.RED)", "echo(ServerColors.|)", StringComparison.Ordinal)).Order().ToArray());
        Assert.Contains("ClientShapes", Names(Text.Replace("echo(ClientShapes.ROUND)", "echo(Client|)", StringComparison.Ordinal)));
        Assert.Equal(["ROUND", "SQUARE"], Names(Text.Replace("echo(ClientShapes.ROUND)", "echo(ClientShapes.|)", StringComparison.Ordinal)).Order().ToArray());
        Assert.StartsWith("ROUND", HoverAt(Text, "ROUND", 1)!.Blocks[0].Text, StringComparison.Ordinal);
        Assert.Equal(Nth(Text, "ROUND", 0), Navigation.Definition(Context(Text), Nth(Text, "ROUND", 1) + 1)!.Offset);
        Assert.Equal(Nth(Text, "RED", 0), Navigation.Definition(Context(Text), Nth(Text, "RED", 1) + 1)!.Offset);

        // On the other side: nothing.
        string crossed = Text.Replace("echo(ServerColors.RED)", "echo(ClientShapes.ROUND)", StringComparison.Ordinal)
            .Replace("function onPlayerEnters() { echo(ClientShapes.ROUND); }", "function onPlayerEnters() { echo(ServerColors.RED); }", StringComparison.Ordinal);
        Assert.DoesNotContain("ClientShapes", Names(crossed.Replace("echo(ClientShapes.ROUND)", "echo(Client|)", StringComparison.Ordinal)));
        Assert.DoesNotContain("CLIENT_FREE", Names(crossed.Replace("echo(ClientShapes.ROUND)", "echo(CLIENT_F|)", StringComparison.Ordinal)));
        Assert.Empty(Names(crossed.Replace("echo(ClientShapes.ROUND)", "echo(ClientShapes.|)", StringComparison.Ordinal)));
        Assert.DoesNotContain("ServerColors", Names(crossed.Replace("echo(ServerColors.RED)", "echo(Server|)", StringComparison.Ordinal)));
        Assert.DoesNotContain("SERVER_FREE", Names(crossed.Replace("echo(ServerColors.RED)", "echo(SERVER_F|)", StringComparison.Ordinal)));
        Assert.Empty(Names(crossed.Replace("echo(ServerColors.RED)", "echo(ServerColors.|)", StringComparison.Ordinal)));
        // In the crossed text the server part uses ClientShapes.ROUND before the client part declares it.
        Assert.Null(HoverAt(crossed, "ROUND", 0));
        Assert.Null(HoverAt(crossed, "RED", 1));
        Assert.Null(HoverAt(crossed, "ClientShapes", 0));
        Assert.Null(Navigation.Definition(Context(crossed), Nth(crossed, "ROUND", 0) + 1));
        Assert.Null(Navigation.Definition(Context(crossed), Nth(crossed, "RED", 1) + 1));
    }

    [Fact]
    public void Hover_on_a_use_or_the_declaration_shows_the_constant()
    {
        string text = Report.Replace("echo(|)", "echo(MODE_LIGHT)", StringComparison.Ordinal);
        foreach (int occurrence in new[] { 0, 1 })
        {
            HoverContent hover = HoverAt(text, "MODE_LIGHT", occurrence)!;
            Assert.Equal(Nth(text, "MODE_LIGHT", occurrence), hover.WordStart);
            Assert.Equal("MODE_LIGHT".Length, hover.WordLength);
            Assert.Equal("const MODE_LIGHT = 0", hover.Blocks[0].Text);
            Assert.True(hover.Blocks[0].Bold);
            Assert.Equal("Constant · number · Server side", hover.Blocks[1].Text);
            Assert.Equal("Drawing modes of seteffectmode: 0 light, 1 normal, 2 shadow.", hover.Blocks[2].Text);
        }

        string image = text.Replace("echo(MODE_LIGHT)", "echo(DEFAULT_IMAGE)", StringComparison.Ordinal);
        HoverContent hoverImage = HoverAt(image, "DEFAULT_IMAGE", 1)!;
        Assert.Equal("const DEFAULT_IMAGE = \"light4.png\"", hoverImage.Blocks[0].Text);
        Assert.Equal("Constant · string · Server side", hoverImage.Blocks[1].Text);
        Assert.Equal(2, hoverImage.Blocks.Count);
    }

    [Fact]
    public void Definition_and_usages_of_a_constant()
    {
        string text = "const MODE_LIGHT = 0;\nfunction onCreated() {\n  echo(MODE_LIGHT);\n  if (temp.m == MODE_LIGHT) echo(\"MODE_LIGHT\");\n}\n//#CLIENTSIDE\nfunction onPlayerEnters() { echo(MODE_LIGHT); }\n";
        IntelligenceContext context = Context(text);
        DefinitionTarget target = Navigation.Definition(context, Nth(text, "MODE_LIGHT", 1) + 3)!;
        Assert.Equal(DefinitionKind.ScriptSymbol, target.Kind);
        Assert.Equal(Nth(text, "MODE_LIGHT", 0), target.Offset);
        Assert.Equal("MODE_LIGHT".Length, target.Length);
        Assert.Equal("Constant MODE_LIGHT", target.Description);

        // F12 on the declaration stays there.
        Assert.Equal(target.Offset, Navigation.Definition(context, Nth(text, "MODE_LIGHT", 0) + 1)!.Offset);

        // The uses: the declaration and the uses on its side, not the string, not the other side.
        IReadOnlyList<UsageHit> all = Navigation.Usages("MODE_LIGHT", DefinitionKind.ScriptSymbol, "s", [new ScriptText(DefinitionKind.ScriptSymbol, "s", text)]);
        IReadOnlyList<UsageHit> uses = Navigation.UsagesOfDeclaration(context.Model, target, Navigation.KeyOf(DefinitionKind.ScriptSymbol, "s"), all);
        Assert.Equal([Nth(text, "MODE_LIGHT", 0), Nth(text, "MODE_LIGHT", 1), Nth(text, "MODE_LIGHT", 2)], uses.Select(hit => hit.Offset).ToArray());

        // Hits of anything else pass as they are.
        string functions = "function hello() { }\nfunction onCreated() { hello(); }\n";
        IntelligenceContext functionContext = Context(functions);
        DefinitionTarget function = Navigation.Definition(functionContext, Nth(functions, "hello", 1) + 1)!;
        IReadOnlyList<UsageHit> hits = Navigation.Usages("hello", DefinitionKind.ScriptSymbol, "s", [new ScriptText(DefinitionKind.ScriptSymbol, "s", functions)]);
        Assert.Equal(hits, Navigation.UsagesOfDeclaration(functionContext.Model, function, Navigation.KeyOf(DefinitionKind.ScriptSymbol, "s"), hits));
    }

    [Fact]
    public void Usages_of_an_enum_keep_to_its_side()
    {
        string text = "enum Colors { RED }\nfunction onCreated() { echo(Colors.RED); }\n//#CLIENTSIDE\nfunction onPlayerEnters() { echo(Colors.RED); }\n";
        IntelligenceContext context = Context(text);
        DefinitionTarget target = Navigation.Definition(context, Nth(text, "RED", 1) + 1)!;
        IReadOnlyList<UsageHit> all = Navigation.Usages("RED", DefinitionKind.ScriptSymbol, "s", [new ScriptText(DefinitionKind.ScriptSymbol, "s", text)]);
        Assert.Equal(3, all.Count);
        Assert.Equal([Nth(text, "RED", 0), Nth(text, "RED", 1)], Navigation.UsagesOfDeclaration(context.Model, target, Navigation.KeyOf(DefinitionKind.ScriptSymbol, "s"), all).Select(hit => hit.Offset).ToArray());
    }

    [Fact]
    public void No_check_reports_a_constant_or_an_assignment_to_one()
    {
        // The server takes "MODE_LIGHT = 3;" without an error (the constant's value stands where its name is written), so the
        // editor reports it no more than any other use.
        string text = Report.Replace("echo(|);", "echo(MODE_LIGHT + WORLD_IMG);\n  MODE_LIGHT = 3;\n  if (MODE_SHADOW == 2) seteffectmode(MODE_NORMAL);", StringComparison.Ordinal);
        IReadOnlyList<Diagnostic> diagnostics = Gs2Diagnostics.Analyze(text);
        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Message.Contains("MODE_", StringComparison.Ordinal) || diagnostic.Message.Contains("WORLD_IMG", StringComparison.Ordinal));
        Assert.Empty(ReferenceChecks.Check(Context(text, new FakeClassSource())));
    }

    [Fact]
    public void Constants_of_a_joined_or_imported_class_are_not_offered()
    {
        // The server replaces a constant by its value when it compiles the script that declares it: a class that is joined or
        // imported is compiled on its own, so its constants never reach the script.
        var classes = new FakeClassSource()
            .Add("Base", "const BASE_LIMIT = 10;\npublic function limit() { return BASE_LIMIT; }")
            .Add("Imported", "const IMPORTED_LIMIT = 10;\npublic function Imported() { return this; }");
        string text = "join(\"Base\");\nimport Imported;\nfunction onCreated() {\n  echo(|);\n}";
        Assert.Empty(Constants(text.Replace("echo(|", "echo(BASE_|", StringComparison.Ordinal), classes));
        Assert.Empty(Constants(text.Replace("echo(|", "echo(IMPORTED_|", StringComparison.Ordinal), classes));
        string used = text.Replace("echo(|)", "echo(BASE_LIMIT)", StringComparison.Ordinal);
        Assert.Null(HoverAt(used, "BASE_LIMIT", 0, classes));
    }

    [Fact]
    public void A_large_script_with_many_constants_stays_bounded()
    {
        var builder = new StringBuilder();
        for (int i = 0; i < 5000; i++)
        {
            builder.Append("// Constant number ").Append(i).Append(".\nconst CONSTANT_").Append(i).Append(" = ").Append(i).Append(";\n");
        }

        builder.Append("function onCreated() {\n  echo(CONSTANT_4999);\n  echo(CONSTANT_49|);\n}\n");
        string filler = "// " + new string('x', 200) + "\n";
        while (builder.Length + filler.Length < EditorLimits.LargeContentBytes - 16)
        {
            builder.Append(filler);
        }

        string withCaret = builder.ToString();
        var watch = Stopwatch.StartNew();
        (string text, int caret) = Split(withCaret);
        IntelligenceContext context = Context(text);
        Assert.Equal(5000, context.Model.Constants.Count);
        CompletionResult? result = ScriptIntelligence.Complete(context, caret, CompletionTrigger.UserRequested);
        Assert.Contains(result!.Items, item => item.InsertText == "CONSTANT_4999");
        int use = text.IndexOf("echo(CONSTANT_4999)", StringComparison.Ordinal) + 6;
        Assert.StartsWith("const CONSTANT_4999 = 4999", ScriptIntelligence.Hover(context, use)!.Blocks[0].Text, StringComparison.Ordinal);
        Assert.Equal(text.IndexOf("CONSTANT_4999", StringComparison.Ordinal), Navigation.Definition(context, use)!.Offset);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), "took " + watch.Elapsed);

        // At the large-content limit nothing is analysed.
        string large = text + new string(' ', EditorLimits.LargeContentBytes);
        Assert.Empty(ScriptModel.Build(large).Constants);
    }
}
