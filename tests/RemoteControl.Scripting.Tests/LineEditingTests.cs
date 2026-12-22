namespace RemoteControl.Scripting.Tests;

/// <summary>
/// The line commands over texts written with their carets: <c>|</c> is a caret, <c>[</c> and <c>]</c> would clash with scripts, so a
/// selection is written <c>‹...›</c> with its caret at the end.
/// </summary>
public sealed class LineEditingTests
{
    private static (string Text, IReadOnlyList<TextSelection> Selections) Read(string marked)
    {
        var text = new System.Text.StringBuilder();
        var selections = new List<TextSelection>();
        int start = 0;
        foreach (char c in marked)
        {
            if (c == '|') selections.Add(new TextSelection(text.Length, text.Length));
            else if (c == '‹') start = text.Length;
            else if (c == '›') selections.Add(new TextSelection(start, text.Length));
            else text.Append(c);
        }
        return (text.ToString(), selections);
    }

    private static string Write(string text, IReadOnlyList<TextSelection> selections)
    {
        var marks = selections.SelectMany(selection => selection.IsEmpty ? new[] { (selection.Caret, '|') } : [(selection.Start, '‹'), (selection.End, '›')]);
        foreach ((int offset, char mark) in marks.OrderByDescending(mark => mark.Item1).ThenBy(mark => mark.Item2 == '›' ? 1 : 0)) text = text.Insert(offset, mark.ToString());
        return text;
    }

    private static string Run(string marked, Func<string, IReadOnlyList<TextSelection>, LineEditResult> command)
    {
        (string text, IReadOnlyList<TextSelection> selections) = Read(marked);
        LineEditResult result = command(text, selections);
        for (int index = 1; index < result.Edits.Count; index++) Assert.True(result.Edits[index].Offset >= result.Edits[index - 1].Offset + result.Edits[index - 1].Length);
        return Write(LineEditing.Apply(text, result.Edits), result.Selections);
    }

    [Theory]
    [InlineData("a\nb|b\nc", 1, "a\nc\nb|b")]
    [InlineData("a\nb|b\nc", -1, "b|b\na\nc")]
    [InlineData("a|\nb", -1, "a|\nb")]
    [InlineData("a\nb|", 1, "a\nb|")]
    [InlineData("a\n‹b\nc›\nd\n", 1, "a\nd\n‹b\nc›\n")]
    [InlineData("a\n‹b\n›c\nd", 1, "a\nc\n‹b\n›d")]
    [InlineData("|a\nb\n|c\nd", 1, "b\n|a\nd\n|c")]
    [InlineData("a|\r\nb\r\nc", 1, "b\r\na|\r\nc")]
    [InlineData("|a\nx\n|b", -1, "|a\n|b\nx")]
    public void Lines_move_with_their_carets(string before, int direction, string after) => Assert.Equal(after, Run(before, (text, carets) => LineEditing.MoveLines(text, carets, direction)));

    [Theory]
    [InlineData("a|a\nb", 1, "aa\na|a\nb")]
    [InlineData("a|a\nb", -1, "a|a\naa\nb")]
    [InlineData("x\n‹a\nb›", 1, "x\na\nb\n‹a\nb›")]
    [InlineData("|a\nx\n|b", 1, "a\n|a\nx\nb\n|b")]
    public void Lines_are_copied(string before, int direction, string after) => Assert.Equal(after, Run(before, (text, carets) => LineEditing.CopyLines(text, carets, direction)));

    [Theory]
    [InlineData("x‹ab›y", "xab‹ab›y")]
    [InlineData("a|b\nc", "ab\na|b\nc")]
    [InlineData("‹a› ‹b›", "a‹a› b‹b›")]
    public void Selections_are_duplicated(string before, string after) => Assert.Equal(after, Run(before, LineEditing.Duplicate));

    [Theory]
    [InlineData("aaa\nbb|b\nccc", "aaa\ncc|c")]
    [InlineData("aaa\nbb|b", "aa|a")]
    [InlineData("aa|a", "|")]
    [InlineData("‹a\nb›\nc", "c|")]
    [InlineData("a|\nb\nc|\nd", "b|\nd|")]
    [InlineData("a\n|", "|a")]
    public void Lines_are_deleted(string before, string after) => Assert.Equal(after, Run(before, LineEditing.DeleteLines));

    [Theory]
    [InlineData("  a|;", "  // a|;")]
    [InlineData("  // a|;", "  a|;")]
    [InlineData("  //a|;", "  a|;")]
    [InlineData("‹  a\n\n    b›", "‹  // a\n\n  //   b›")]
    [InlineData("‹// a\nb›", "‹// // a\n// b›")]
    [InlineData("‹a\n//#CLIENTSIDE\nb›", "‹// a\n//#CLIENTSIDE\n// b›")]
    [InlineData("//#CLIENT|SIDE", "//#CLIENT|SIDE")]
    [InlineData("|", "// |")]
    public void Lines_are_commented_and_back(string before, string after) => Assert.Equal(after, Run(before, (text, carets) => LineEditing.CommentLines(text, carets, "//", CommentChange.Toggle)));

    [Theory]
    [InlineData("a ‹b› c", "a ‹/* b */› c")]
    [InlineData("a ‹/* b */› c", "a ‹b› c")]
    [InlineData("  a|;", "  /* a|; */")]
    [InlineData("  |", "  /* | */")]
    [InlineData("‹a /* b */ c›", "‹a /* b */ c›")]
    public void A_block_comment_goes_around_the_selection_and_away(string before, string after) => Assert.Equal(after, Run(before, LineEditing.ToggleBlockComment));

    [Fact]
    public void Lines_are_indented_and_outdented()
    {
        Assert.Equal("‹  a\n\n    b›", Run("‹a\n\n  b›", (text, carets) => LineEditing.Indent(text, carets, "  ")));
        Assert.Equal("‹a\nb\nc\n d›", Run("‹  a\n b\n\tc\n   d›", (text, carets) => LineEditing.Outdent(text, carets, 2)));
    }

    [Theory]
    [InlineData("  a|b\nc", false, "  ab\n  |\nc")]
    [InlineData("  a|b\nc", true, "  |\n  ab\nc")]
    [InlineData("|a\r\n|b", false, "a\r\n|\r\nb\r\n|")]
    public void A_line_is_made_under_and_above(string before, bool above, string after) => Assert.Equal(after, Run(before, (text, carets) => LineEditing.InsertLine(text, carets, above, true)));

    [Theory]
    [InlineData("a|\n  b\nc", "a| b\nc")]
    [InlineData("‹a\nb\nc›", "‹a b c›")]
    [InlineData("f(|\n)", "f(|)")]
    [InlineData("a|\n\nb", "a|\nb")]
    [InlineData("a|", "a|")]
    [InlineData("‹a\n  \n  b›", "‹a b›")]
    public void Lines_are_joined(string before, string after) => Assert.Equal(after, Run(before, LineEditing.JoinLines));

    [Theory]
    [InlineData("a wo|rd", CaseChange.Upper, "a WO|RD")]
    [InlineData("‹WORD›", CaseChange.Toggle, "‹word›")]
    [InlineData("‹Word›", CaseChange.Toggle, "‹WORD›")]
    [InlineData("‹Word›", CaseChange.Swap, "‹wORD›")]
    public void The_case_changes(string before, CaseChange change, string after) => Assert.Equal(after, Run(before, (text, carets) => LineEditing.ChangeCase(text, carets, change)));

    [Fact]
    public void Text_is_deleted_to_the_edges_of_the_line()
    {
        Assert.Equal("ab|\nx", Run("ab|cd\nx", (text, carets) => LineEditing.DeleteToLineEdge(text, carets, false)));
        Assert.Equal("|cd\nx", Run("ab|cd\nx", (text, carets) => LineEditing.DeleteToLineEdge(text, carets, true)));
    }

    [Fact]
    public void Whole_lines_are_selected_and_the_next_one_with_them()
    {
        (string text, IReadOnlyList<TextSelection> carets) = Read("a\nb|b\nc\nd");
        carets = LineEditing.SelectLines(text, carets);
        Assert.Equal("a\n‹bb\n›c\nd", Write(text, carets));
        Assert.Equal("a\n‹bb\nc\n›d", Write(text, LineEditing.SelectLines(text, carets)));
    }

    [Fact]
    public void A_selection_is_split_into_lines()
    {
        (string text, IReadOnlyList<TextSelection> carets) = Read("a‹a\nbb\nc›c");
        Assert.Equal("a‹a›\n‹bb›\n‹c›c", Write(text, LineEditing.SplitIntoLines(text, carets, true)));
        Assert.Equal("aa|\nbb|\ncc|", Write(text, LineEditing.SplitIntoLines(text, carets, false)));
    }

    [Fact]
    public void Every_occurrence_is_selected()
    {
        (string text, IReadOnlyList<TextSelection> carets) = Read("foo fo|o food foo");
        Assert.Equal("‹foo› ‹foo› food ‹foo›", Write(text, LineEditing.AllOccurrences(text, carets[0])));
        (text, carets) = Read("‹foo› food");
        Assert.Equal("‹foo› ‹foo›d", Write(text, LineEditing.AllOccurrences(text, carets[0])));
        Assert.Empty(LineEditing.AllOccurrences("a  b", new TextSelection(2, 2)));
    }

    [Fact]
    public void The_selection_grows_step_by_step()
    {
        (string text, IReadOnlyList<TextSelection> carets) = Read("x;\n  f(a, \"b c|\");\n");
        TextSelection selection = carets[0];
        var steps = new List<string>();
        for (int step = 0; step < 8; step++)
        {
            selection = LineEditing.Expand(text, selection);
            steps.Add(text[selection.Start..selection.End]);
        }
        Assert.Equal(["c", "b c", "\"b c\"", "a, \"b c\"", "(a, \"b c\")", "f(a, \"b c\");", "  f(a, \"b c\");\n", text], steps);
    }

    [Theory]
    [InlineData("a(b[1])", 1, 6)]
    [InlineData("a(b[1])", 6, 1)]
    [InlineData("a(b[1])", 2, 1 + 5)]
    [InlineData("(\")\")", 0, 4)]
    [InlineData("( // )\n)", 0, 7)]
    public void Brackets_find_their_partner(string text, int from, int to) => Assert.Equal(to, CodePairs.Partner(text, from));

    [Fact]
    public void A_bracket_without_a_partner_goes_nowhere() => Assert.Null(CodePairs.Partner("a ( b", 2));
}
