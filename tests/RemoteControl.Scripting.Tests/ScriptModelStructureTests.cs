using System.Diagnostics;
using System.Text;
using RemoteControl.Scripting.Semantics;

namespace RemoteControl.Scripting.Tests;

public sealed class ScriptModelStructureTests
{
    // The text without its "|" and the offset where the "|" was.
    private static (string Text, int Caret) Caret(string marked)
    {
        int caret = marked.IndexOf('|', StringComparison.Ordinal);
        Assert.True(caret >= 0, "the text has no caret");
        return (marked.Remove(caret, 1), caret);
    }

    [Fact]
    public void Finds_functions_with_visibility_params_and_side()
    {
        string text = "public function a(x, y){}\nprivate function b(){}\nfunction c(){}\n//#CLIENTSIDE\nfunction d(){}\n";

        ScriptModel model = ScriptModel.Build(text);

        Assert.Equal(["a", "b", "c", "d"], model.Functions.Select(f => f.Name));
        Assert.Equal(
            [FunctionVisibility.Public, FunctionVisibility.Private, FunctionVisibility.Implicit, FunctionVisibility.Implicit],
            model.Functions.Select(f => f.Visibility));
        Assert.Equal(["x", "y"], model.Functions[0].Parameters);
        Assert.Empty(model.Functions[1].Parameters);
        Assert.Equal(
            [ScriptSide.Server, ScriptSide.Server, ScriptSide.Server, ScriptSide.Client],
            model.Functions.Select(f => f.Side));
        Assert.Equal(text.IndexOf("//#CLIENTSIDE", StringComparison.Ordinal), model.ClientOffset);

        FunctionInfo a = model.Functions[0];
        Assert.Equal(text.IndexOf("function a", StringComparison.Ordinal), a.Start);
        Assert.Equal(text.IndexOf("a(", StringComparison.Ordinal), a.NameStart);
        Assert.Equal(text.IndexOf('{'), a.BodyStart);
        Assert.Equal(text.IndexOf('}') + 1, a.BodyEnd);
        Assert.Equal(a.BodyEnd, a.End);
    }

    [Fact]
    public void Visibility_words_compare_without_case()
    {
        ScriptModel model = ScriptModel.Build("PUBLIC function a(){} Private function b(){}");

        Assert.Equal([FunctionVisibility.Public, FunctionVisibility.Private], model.Functions.Select(f => f.Visibility));
    }

    [Fact]
    public void Implicit_after_two_modifiers()
    {
        ScriptModel model = ScriptModel.Build("public static function f() {}");

        Assert.Equal(FunctionVisibility.Implicit, Assert.Single(model.Functions).Visibility);
    }

    [Fact]
    public void A_function_needs_a_name_followed_by_a_parenthesis()
    {
        ScriptModel model = ScriptModel.Build("function () {} function g {} function Class::h() {} function k() {}");

        Assert.Equal(["k"], model.Functions.Select(f => f.Name));
    }

    [Theory]
    [InlineData("function f() {}", -1)]
    [InlineData("function f() {}\n//#CLIENTSIDE\n", 16)]
    [InlineData("a;\r\n  //#clientside\r\nb;", 4)]
    [InlineData("a;\n//#CLIENTSIDE\n//#CLIENTSIDE\n", 3)]
    [InlineData("a; //#CLIENTSIDE\nb;", -1)]
    public void Client_offset_is_the_first_line_starting_with_the_marker(string text, int expected)
    {
        ScriptModel model = ScriptModel.Build(text);

        Assert.Equal(expected, model.ClientOffset);
        Assert.Equal(expected < 0 ? ScriptSide.Server : ScriptSide.Client, model.SideAt(text.Length));
        if (expected > 0)
        {
            Assert.Equal(ScriptSide.Server, model.SideAt(expected - 1));
            Assert.Equal(ScriptSide.Client, model.SideAt(expected));
        }
    }

    [Fact]
    public void Function_has_jsdoc()
    {
        string text = "/** Adds. @param a x */\nfunction f(a) {}\n// plain\nfunction g() {}\n/** Doc */ public function h() {}\n/** lost */ // last\nfunction k() {}";

        ScriptModel model = ScriptModel.Build(text);

        Assert.Equal("a", model.Functions[0].Doc.Params[0].Name);
        Assert.Equal("x", model.Functions[0].Doc.Params[0].Text);
        Assert.Equal("Adds.", model.Functions[0].Doc.Summary);
        Assert.True(model.Functions[1].Doc.IsEmpty);
        Assert.Equal("Doc", model.Functions[2].Doc.Summary);
        Assert.True(model.Functions[3].Doc.IsEmpty);
    }

    [Fact]
    public void A_doc_comment_before_other_code_is_not_the_functions()
    {
        ScriptModel model = ScriptModel.Build("/** Not mine */ temp.a = 1; function f() {}");

        Assert.True(Assert.Single(model.Functions).Doc.IsEmpty);
    }

    [Fact]
    public void Enum_members_and_values()
    {
        string text = "enum Color { Red = \"r\", Green, Blue = 1 + 2 }";

        ScriptModel model = ScriptModel.Build(text);

        EnumInfo color = Assert.Single(model.Enums);
        Assert.Equal("Color", color.Name);
        Assert.Equal(text.IndexOf("Color", StringComparison.Ordinal), color.NameStart);
        Assert.Equal(
            [new EnumMember("Red", "\"r\""), new EnumMember("Green", null), new EnumMember("Blue", "1 + 2")],
            color.Members);
    }

    [Fact]
    public void Enum_without_name_and_enum_without_members()
    {
        ScriptModel model = ScriptModel.Build("enum { A, B } enum Empty { } function f() {}");

        EnumInfo unnamed = Assert.Single(model.Enums);
        Assert.Equal("", unnamed.Name);
        Assert.Equal(["A", "B"], unnamed.Members.Select(m => m.Name));
        Assert.Equal(["f"], model.Functions.Select(f => f.Name));
        Assert.Single(model.Scopes, s => s.Kind == ScopeKind.Function);
    }

    [Fact]
    public void Scopes_nest()
    {
        (string text, int caret) = Caret("function f() { with (a.b) { new GuiWindowCtrl(\"W\") { | } } }");

        ScriptModel model = ScriptModel.Build(text);

        ScopeBlock gui = model.ScopeAt(caret);
        Assert.Equal(ScopeKind.Gui, gui.Kind);
        Assert.Equal("GuiWindowCtrl", gui.TypeName);
        Assert.Equal("gui:" + gui.Start, gui.Key);

        ScopeBlock with = Assert.Single(model.Scopes, s => s.Kind == ScopeKind.With);
        Assert.Equal("a.b", with.Receiver);
        Assert.Equal("with:" + with.Start, with.Key);
        Assert.True(with.Start < gui.Start && gui.End < with.End);

        ScopeBlock function = Assert.Single(model.Scopes, s => s.Kind == ScopeKind.Function);
        Assert.Equal("fn:0", function.Key);
        Assert.True(function.Start < with.Start && with.End < function.End);

        ScopeBlock script = model.Scopes[0];
        Assert.Equal(ScopeKind.Script, script.Kind);
        Assert.Equal("script", script.Key);
        Assert.Equal(0, script.Start);
        Assert.Equal(text.Length, script.End);

        Assert.Same(with, model.ScopeAt(with.Start + 1));
        Assert.Same(function, model.ScopeAt(with.End));
        Assert.Same(script, model.ScopeAt(text.Length));
        Assert.Same(script, model.ScopeAt(0));
        Assert.Equal("f", model.FunctionAt(caret)?.Name);
        Assert.Null(model.FunctionAt(text.Length));
    }

    [Fact]
    public void Gui_scope_needs_a_gui_class_and_a_body()
    {
        ScriptModel model = ScriptModel.Build("new TStaticVar() { } new guibuttonctrl(\"b\") { } new GuiTextCtrl(\"t\");");

        ScopeBlock gui = Assert.Single(model.Scopes, s => s.Kind == ScopeKind.Gui);
        Assert.Equal("guibuttonctrl", gui.TypeName);
    }

    [Fact]
    public void An_unclosed_block_reaches_the_end_of_the_text()
    {
        (string text, int caret) = Caret("function f() {\n  with (player) {\n    |");

        ScriptModel model = ScriptModel.Build(text);

        Assert.Equal(ScopeKind.With, model.ScopeAt(caret).Kind);
        Assert.Equal("player", model.ScopeAt(caret).Receiver);
        Assert.Equal(text.Length, model.ScopeAt(caret).End);
        Assert.Equal(text.Length, model.Functions[0].BodyEnd);
        Assert.Equal("f", model.FunctionAt(caret)?.Name);
    }

    [Fact]
    public void Imports_and_joins_with_owners()
    {
        string text = "import a.b;\njoin(\"X\");\nfunction f() {\n  temp.o.join(\"Y\");\n  with (temp.o) {\n    join(\"Z\");\n  }\n}\nthiso.join(\"T\");";

        ScriptModel model = ScriptModel.Build(text);

        Assert.Equal(5, model.Joins.Count);
        JoinInfo import = model.Joins[0];
        Assert.Equal(new JoinInfo("a.b", true, "script", "", text.IndexOf("a.b", StringComparison.Ordinal), 3), import);

        JoinInfo x = model.Joins[1];
        Assert.Equal(new JoinInfo("X", false, "script", "", text.IndexOf("X", StringComparison.Ordinal), 1), x);

        JoinInfo y = model.Joins[2];
        Assert.Equal("Y", y.ClassName);
        Assert.Equal("temp.o", y.Receiver);
        Assert.Equal("fn:0", y.OwnerKey);

        ScopeBlock with = Assert.Single(model.Scopes, s => s.Kind == ScopeKind.With);
        JoinInfo z = model.Joins[3];
        Assert.Equal("Z", z.ClassName);
        Assert.Equal("", z.Receiver);
        Assert.Equal("with:" + with.Start, z.OwnerKey);

        JoinInfo t = model.Joins[4];
        Assert.Equal("T", t.ClassName);
        Assert.Equal("", t.Receiver);
        Assert.Equal("script", t.OwnerKey);
    }

    [Fact]
    public void Joins_and_imports_in_a_function_belong_to_the_script_unless_in_a_with_or_gui_block()
    {
        string text = "function f() {\n  join(\"Q\");\n  this.join(\"R\");\n  import c.d;\n"
            + "  new GuiWindowCtrl(\"W\") {\n    this.join(\"G\");\n    import e;\n  }\n  temp.o.join(\"V\");\n}";

        ScriptModel model = ScriptModel.Build(text);

        ScopeBlock gui = Assert.Single(model.Scopes, s => s.Kind == ScopeKind.Gui);
        Assert.Equal(["Q", "R", "c.d", "G", "e", "V"], model.Joins.Select(j => j.ClassName));
        Assert.Equal(
            ["script", "script", "script", "gui:" + gui.Start, "gui:" + gui.Start, "fn:0"],
            model.Joins.Select(j => j.OwnerKey));
        Assert.Equal("temp.o", model.Joins[5].Receiver);
    }

    [Fact]
    public void Joins_and_imports_compare_without_case_and_ignore_what_is_not_a_class()
    {
        string text = "IMPORT \"Lib\";\nfunction f() { Join(\"A\"); this.join(\"B\"); temp.x = join; join(temp.name); join(\"\"); x.import(\"C\"); }";

        ScriptModel model = ScriptModel.Build(text);

        Assert.Equal(["Lib", "A", "B"], model.Joins.Select(j => j.ClassName));
        Assert.True(model.Joins[0].IsImport);
        Assert.Equal(text.IndexOf("Lib", StringComparison.Ordinal), model.Joins[0].Start);
        Assert.Equal("script", model.Joins[1].OwnerKey);
        Assert.Equal("", model.Joins[2].Receiver);
        Assert.Equal("script", model.Joins[2].OwnerKey);
    }

    [Fact]
    public void An_import_brings_the_type_named_by_the_last_part_of_its_class()
    {
        // As the server reads "import": the type is the part after the last dot, without a "class_" start, any case; the first
        // import of a type wins; only "import name;" at the start of a line counts (a string is no import of the server).
        string text = "import class_gsorm.orm;\n  IMPORT class_gsorm.Entity; // the entity\nimport tools.class_Helper;\n"
            + "import other.ORM;\nimport \"quoted\";\nimport plain;\nfunction f() { temp.x = 1; import inner.Late;\n}\nimport unfinished.Part\n";

        ScriptModel model = ScriptModel.Build(text);

        Assert.Equal(["orm", "Entity", "Helper", "plain"], model.ImportedTypes.Select(type => type.TypeName));
        Assert.Equal(["class_gsorm.orm", "class_gsorm.Entity", "tools.class_Helper", "plain"], model.ImportedTypes.Select(type => type.ClassName));
        Assert.Equal("class_gsorm.orm", model.FindImportedType("ORM")?.ClassName);
        Assert.Equal("class_gsorm.Entity", model.FindImportedType("entity")?.ClassName);
        Assert.Equal("tools.class_Helper", model.FindImportedType("HELPER")?.ClassName);
        Assert.Null(model.FindImportedType("quoted"));
        Assert.Null(model.FindImportedType("Late"));
        Assert.Null(model.FindImportedType("Part"));
        Assert.Null(model.FindImportedType("class_gsorm"));
        Assert.Null(model.FindImportedType(""));
        Assert.Equal(text.IndexOf("class_gsorm.orm", StringComparison.Ordinal), model.ImportedTypes[0].Start);

        Assert.Equal("orm", ScriptModel.ImportTypeName("class_gsorm.orm"));
        Assert.Equal("Thing", ScriptModel.ImportTypeName("CLASS_Thing"));
        Assert.Equal("", ScriptModel.ImportTypeName("class_"));

        // Nothing for a text without imports, a large one, or unfinished code.
        Assert.Empty(ScriptModel.Build("function f() { new ORM(1); }").ImportedTypes);
        Assert.Empty(ScriptModel.Build("import ").ImportedTypes);
        Assert.Empty(ScriptModel.Build("import a.;").ImportedTypes);
    }

    [Fact]
    public void A_name_built_from_parts_is_no_join()
    {
        // The string must be the whole argument: a name built at run time is not a class the script names.
        foreach (string built in (string[])
        [
            "join(\"base_\" @ this.kind);", "join(\"a\" @ \"b\");", "this.join(\"Ut\" @ \"ils\");",
            "function f() { temp.o.join(\"p\" @ n); }", "join(\"a\" + b);", "join(\"a\".x);", "join(\"a\" SPC b);",
            "join(\"a\", b);", "import \"a\" @ b;", "join(c ? \"a\" : \"b\");",
        ])
        {
            Assert.Empty(ScriptModel.Build(built).Joins);
        }

        // The whole string, also with spaces before ")" and while it is being typed.
        foreach (string whole in (string[]) ["join(\"X\");", "join(\"X\" );", "join(\"X\"", "join(\"X", "join(\"X\")", "import \"X\";", "import \"X\""])
        {
            JoinInfo join = Assert.Single(ScriptModel.Build(whole).Joins);
            Assert.Equal("X", join.ClassName);
        }
    }

    [Fact]
    public void Receiver_of_a_call_chain_is_kept()
    {
        ScriptModel model = ScriptModel.Build("function f() { findplayer(\"Bob\").join(\"P\"); }");

        JoinInfo join = Assert.Single(model.Joins);
        Assert.Equal("findplayer(\"Bob\")", join.Receiver);
        Assert.Equal("fn:0", join.OwnerKey);

        // A receiver too long to keep, or with brackets that do not match, is no join at all rather than a join of the wrong owner.
        string longName = "temp." + new string('a', 300);
        Assert.Empty(ScriptModel.Build("function f() { " + longName + ".join(\"P\"); }").Joins);
        Assert.Empty(ScriptModel.Build("function f() { x).join(\"P\"); }").Joins);
    }

    public static TheoryData<string> UnfinishedInputs() =>
    [
        "",
        "function",
        "function f(",
        "function f(a,",
        "function f(a) {",
        "public function",
        "with",
        "with (",
        "with (a",
        "with (a) {",
        "new GuiX() {",
        "new GuiX(",
        "new",
        "temp.s = \"unterminated",
        "temp.s = 'x",
        "/*",
        "/** doc",
        "@",
        "enum",
        "enum E {",
        "enum E { A =",
        "join(",
        "temp.o.join(\"",
        ".join(\"X\")",
        "import",
        "}}}{{",
        "//#CLIENTSIDE",
        "\uD83D",
    ];

    [Theory]
    [MemberData(nameof(UnfinishedInputs))]
    public void Unfinished_code_does_not_throw(string text)
    {
        ScriptModel model = ScriptModel.Build(text);

        Assert.Equal(text, model.Text);
        Assert.Equal(ScopeKind.Script, model.Scopes[0].Kind);
        for (int offset = 0; offset <= text.Length; offset++)
        {
            Assert.NotNull(model.ScopeAt(offset));
            model.FunctionAt(offset);
            model.SideAt(offset);
        }

        Assert.Equal(ScopeKind.Script, model.ScopeAt(-5).Kind);
        Assert.Equal(ScopeKind.Script, model.ScopeAt(text.Length + 5).Kind);
    }

    [Fact]
    public void Unfinished_code_still_yields_what_is_recognisable()
    {
        FunctionInfo open = Assert.Single(ScriptModel.Build("function f(a, b").Functions);
        Assert.Equal(["a", "b"], open.Parameters);
        Assert.Equal(-1, open.BodyStart);

        string body = "function f(a) {";
        FunctionInfo unclosed = Assert.Single(ScriptModel.Build(body).Functions);
        Assert.Equal(body.Length - 1, unclosed.BodyStart);
        Assert.Equal(body.Length, unclosed.BodyEnd);

        string gui = "new GuiX() {";
        Assert.Equal("GuiX", ScriptModel.Build(gui).ScopeAt(gui.Length).TypeName);

        string with = "with (a) {";
        Assert.Equal(ScopeKind.With, ScriptModel.Build(with).ScopeAt(with.Length).Kind);

        EnumInfo e = Assert.Single(ScriptModel.Build("enum E { A =").Enums);
        Assert.Equal([new EnumMember("A", null)], e.Members);

        Assert.Equal("X", Assert.Single(ScriptModel.Build("join(\"X").Joins).ClassName);

        // A string that never ends does not hide the function written before it.
        Assert.Equal(["f"], ScriptModel.Build("function f() { temp.s = \"abc; }").Functions.Select(f => f.Name));
    }

    [Fact]
    public void Deeply_nested_braces_are_bounded()
    {
        string braces = new('{', 10_000);
        ScriptModel plain = ScriptModel.Build(braces);
        Assert.True(plain.Scopes.Count <= 4096);

        var nested = new StringBuilder();
        for (int i = 0; i < 10_000; i++)
        {
            nested.Append("with (a) {");
        }

        ScriptModel model = ScriptModel.Build(nested.ToString());

        Assert.Equal(4096, model.Scopes.Count);
        Assert.Equal(ScopeKind.With, model.ScopeAt(nested.Length).Kind);
    }

    [Fact]
    public void Functions_are_capped()
    {
        var text = new StringBuilder();
        for (int i = 0; i < 20_100; i++)
        {
            text.Append("function f").Append(i).Append("(){}\n");
        }

        ScriptModel model = ScriptModel.Build(text.ToString());

        Assert.Equal(20_000, model.Functions.Count);
        Assert.Equal("f19999", model.Functions[^1].Name);
        Assert.Equal("f19999", model.FunctionAt(model.Functions[^1].BodyStart + 1)?.Name);
    }

    [Fact]
    public void Is_complete_only_when_nothing_was_cut()
    {
        Assert.True(ScriptModel.Build("function a() {}\n").IsComplete);
        Assert.True(ScriptModel.Build(string.Empty).IsComplete);

        // The cap of functions reached: what came after the last one kept is not known, so the model is not complete.
        static string Many(int count)
        {
            var text = new StringBuilder();
            for (int i = 0; i < count; i++)
            {
                text.Append("function f").Append(i).Append("(){}\n");
            }

            return text.ToString();
        }

        Assert.True(ScriptModel.Build(Many(19_999)).IsComplete);
        Assert.False(ScriptModel.Build(Many(20_000)).IsComplete);
        Assert.False(ScriptModel.Build(Many(20_001)).IsComplete);

        // A text too large to analyse has an empty model that is not complete either.
        Assert.False(ScriptModel.Build("function a() {}\n" + new string(' ', EditorLimits.LargeContentBytes)).IsComplete);
    }

    [Fact]
    public void Large_text_is_not_slow()
    {
        var text = new StringBuilder();
        int index = 0;
        while (text.Length < EditorLimits.LargeContentBytes)
        {
            text.Append("/** Doc */ public function f").Append(index++)
                .Append("(a, b) {\n  with (temp.o) { join(\"c\"); new GuiButtonCtrl(\"x\") { width = 3; } }\n  temp.s = \"x\";\n}\n");
        }

        string source = text.ToString(0, EditorLimits.LargeContentBytes - 1);
        ScriptModel.Build("function warm() {}");

        Stopwatch watch = Stopwatch.StartNew();
        ScriptModel model = ScriptModel.Build(source);
        watch.Stop();

        // A bound against a quadratic blow-up, not a speed measure: 10 s so that a slow, busy CI runner does not fail it.
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"built in {watch.Elapsed}");
        Assert.NotEmpty(model.Functions);
        Assert.Equal(4096, model.Scopes.Count);
    }

    [Fact]
    public void Large_content_is_not_analysed()
    {
        string source = "function f() {}\n" + new string(' ', EditorLimits.LargeContentBytes);

        ScriptModel model = ScriptModel.Build(source);

        Assert.Empty(model.Functions);
        Assert.Single(model.Scopes);
    }

    [Fact]
    public void Build_can_be_cancelled()
    {
        using var source = new CancellationTokenSource();
        source.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => ScriptModel.Build("function f() {}", source.Token));
    }
}
