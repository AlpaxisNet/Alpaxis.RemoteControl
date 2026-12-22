namespace RemoteControl.Scripting;

/// <summary>A caret with its selection.</summary>
/// <param name="Anchor">Where the selection was started.</param>
/// <param name="Caret">Where the caret is; the same as <paramref name="Anchor"/> when nothing is selected.</param>
public readonly record struct TextSelection(int Anchor, int Caret)
{
    /// <summary>The first selected offset.</summary>
    public int Start => Math.Min(Anchor, Caret);

    /// <summary>The offset after the last selected one.</summary>
    public int End => Math.Max(Anchor, Caret);

    /// <summary>Whether nothing is selected.</summary>
    public bool IsEmpty => Anchor == Caret;
}

/// <summary>One replacement in a text.</summary>
/// <param name="Offset">Where it starts, in the text before any of the edits.</param>
/// <param name="Length">How many characters are removed.</param>
/// <param name="Text">What is inserted.</param>
public readonly record struct TextEdit(int Offset, int Length, string Text);

/// <summary>What a command does to a text.</summary>
/// <param name="Edits">The edits, in ascending order and never overlapping; empty when only the selections change.</param>
/// <param name="Selections">The carets afterwards, in the changed text; the first is the main one.</param>
public sealed record LineEditResult(IReadOnlyList<TextEdit> Edits, IReadOnlyList<TextSelection> Selections);

/// <summary>What a comment command does.</summary>
public enum CommentChange
{
    /// <summary>Removes the comment marks when every line has one, else adds them.</summary>
    Toggle,

    /// <summary>Adds comment marks.</summary>
    Add,

    /// <summary>Removes comment marks.</summary>
    Remove,
}

/// <summary>What a letter case command does.</summary>
public enum CaseChange
{
    /// <summary>All upper case.</summary>
    Upper,

    /// <summary>All lower case.</summary>
    Lower,

    /// <summary>Lower case when everything is upper case, else upper case.</summary>
    Toggle,

    /// <summary>Every letter to its other case.</summary>
    Swap,
}

/// <summary>
/// The line commands of code editors (move, copy, delete, comment, indent and join lines, and so on) over a <see cref="string"/>,
/// independent of any control. Each takes the text and every caret, and returns small edits with the new carets, so that one undo step
/// and all the carets of multi-caret editing work the same way. A command that does nothing returns no edits and the same carets.
/// </summary>
public static class LineEditing
{
    /// <summary>The most carets a command makes.</summary>
    public const int MaximumCarets = 5000;

    private const string Directive = "//#";

    /// <summary>Moves the lines of the carets one line up or down; the carets go with them.</summary>
    /// <param name="text">The text.</param>
    /// <param name="selections">The carets.</param>
    /// <param name="direction">1 for down, -1 for up.</param>
    /// <returns>The result.</returns>
    public static LineEditResult MoveLines(string text, IReadOnlyList<TextSelection> selections, int direction)
    {
        var lines = new Lines(text);
        var edits = new List<TextEdit>();
        var shifts = new List<(Block Block, int Shift)>();
        foreach (Block block in Blocks(lines, selections))
        {
            // The neighbour jumps over the block, so the block itself (and the folds in it) stays untouched.
            if (direction > 0)
            {
                if (block.Last + 1 >= lines.Count) continue;
                string neighbour = lines.Content(block.Last + 1);
                string delimiter = lines.Delimiter(block.Last);
                edits.Add(new TextEdit(lines.Start(block.First), 0, neighbour + delimiter));
                edits.Add(new TextEdit(lines.End(block.Last), delimiter.Length + neighbour.Length, string.Empty));
                shifts.Add((block, neighbour.Length + delimiter.Length));
            }
            else
            {
                if (block.First == 0) continue;
                string neighbour = lines.Content(block.First - 1);
                string delimiter = lines.Delimiter(block.First - 1);
                edits.Add(new TextEdit(lines.Start(block.First - 1), neighbour.Length + delimiter.Length, string.Empty));
                edits.Add(new TextEdit(lines.End(block.Last), 0, delimiter + neighbour));
                shifts.Add((block, -(neighbour.Length + delimiter.Length)));
            }
        }
        if (edits.Count == 0) return Nothing(selections);
        return new LineEditResult(edits, selections.Select(selection =>
        {
            Block own = BlockOf(lines, selection);
            int shift = shifts.FirstOrDefault(item => item.Block.First <= own.First && own.Last <= item.Block.Last).Shift;
            return new TextSelection(Math.Clamp(selection.Anchor + shift, 0, text.Length), Math.Clamp(selection.Caret + shift, 0, text.Length));
        }).ToArray());
    }

    /// <summary>Copies the lines of the carets above or below themselves; the carets are on the upper or the lower copy.</summary>
    /// <param name="text">The text.</param>
    /// <param name="selections">The carets.</param>
    /// <param name="direction">1 to go to the lower copy, -1 to stay on the upper one.</param>
    /// <returns>The result.</returns>
    public static LineEditResult CopyLines(string text, IReadOnlyList<TextSelection> selections, int direction)
    {
        var lines = new Lines(text);
        var edits = new List<TextEdit>();
        var added = new List<(Block Block, int Before, int Length)>();
        int before = 0;
        foreach (Block block in Blocks(lines, selections))
        {
            string copy = text[lines.Start(block.First)..lines.End(block.Last)] + lines.NewLine;
            edits.Add(new TextEdit(lines.Start(block.First), 0, copy));
            added.Add((block, before, copy.Length));
            before += copy.Length;
        }
        return new LineEditResult(edits, selections.Select(selection =>
        {
            Block own = BlockOf(lines, selection);
            (_, int earlier, int length) = added.First(item => item.Block.First <= own.First && own.Last <= item.Block.Last);
            int shift = earlier + (direction > 0 ? length : 0);
            return new TextSelection(selection.Anchor + shift, selection.Caret + shift);
        }).ToArray());
    }

    /// <summary>Copies each selection after itself and selects the copy; a caret without a selection copies its line.</summary>
    /// <param name="text">The text.</param>
    /// <param name="selections">The carets.</param>
    /// <returns>The result.</returns>
    public static LineEditResult Duplicate(string text, IReadOnlyList<TextSelection> selections)
    {
        if (selections.All(selection => selection.IsEmpty)) return CopyLines(text, selections, 1);
        TextSelection[] chosen = selections.Where(selection => !selection.IsEmpty).ToArray();
        TextEdit[] edits = chosen.OrderBy(selection => selection.End).Select(selection => new TextEdit(selection.End, 0, text[selection.Start..selection.End])).ToArray();
        return new LineEditResult(edits, chosen.Select(selection =>
        {
            int shift = edits.Where(edit => edit.Offset <= selection.End).Sum(edit => edit.Text.Length);
            return new TextSelection(selection.Anchor + shift, selection.Caret + shift);
        }).ToArray());
    }

    /// <summary>Deletes the lines of the carets; each caret goes to the line that takes their place, at the same column.</summary>
    /// <param name="text">The text.</param>
    /// <param name="selections">The carets.</param>
    /// <returns>The result.</returns>
    public static LineEditResult DeleteLines(string text, IReadOnlyList<TextSelection> selections)
    {
        var lines = new Lines(text);
        var edits = new List<TextEdit>();
        var columns = new List<int>();
        foreach (Block block in Blocks(lines, selections))
        {
            int start = lines.Start(block.First);
            int end = lines.Next(block.Last);
            // The last line has no line end of its own: the one before it goes.
            if (block.Last == lines.Count - 1 && block.First > 0) start = lines.End(block.First - 1);
            edits.Add(new TextEdit(start, end - start, string.Empty));
            TextSelection owner = selections.First(selection => BlockOf(lines, selection) is var own && own.First >= block.First && own.Last <= block.Last);
            columns.Add(owner.Caret - lines.Start(lines.IndexOf(owner.Caret)));
        }
        string after = Apply(text, edits);
        var changed = new Lines(after);
        var carets = new List<TextSelection>();
        for (int index = 0, removed = 0; index < edits.Count; index++)
        {
            bool last = edits[index].Offset + edits[index].Length == text.Length && edits[index].Offset > 0 && index == edits.Count - 1;
            int line = changed.IndexOf(Math.Clamp(edits[index].Offset - removed, 0, after.Length));
            if (last) line = changed.Count - 1;
            int offset = changed.Start(line) + Math.Min(columns[index], changed.Content(line).Length);
            carets.Add(new TextSelection(offset, offset));
            removed += edits[index].Length;
        }
        return new LineEditResult(edits.Where(edit => edit.Length > 0).ToArray(), carets.Distinct().ToArray());
    }

    /// <summary>
    /// Comments the lines of the carets, or takes the comment marks away. Blank lines are left alone, the marks go at the indentation
    /// all lines share, and a directive such as <c>//#CLIENTSIDE</c> is never touched: it divides the script and is no comment.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="selections">The carets.</param>
    /// <param name="mark">The comment mark, such as <c>//</c>.</param>
    /// <param name="change">What to do.</param>
    /// <returns>The result.</returns>
    public static LineEditResult CommentLines(string text, IReadOnlyList<TextSelection> selections, string mark, CommentChange change)
    {
        var lines = new Lines(text);
        int[] covered = Blocks(lines, selections).SelectMany(block => Enumerable.Range(block.First, block.Last - block.First + 1))
            .Where(line => !lines.Content(line).TrimStart().StartsWith(Directive, StringComparison.Ordinal)).ToArray();
        int[] written = covered.Where(line => lines.Content(line).AsSpan().Trim().Length > 0).ToArray();
        int[] chosen = written.Length > 0 ? written : covered;
        if (chosen.Length == 0) return Nothing(selections);
        bool remove = change == CommentChange.Remove || change == CommentChange.Toggle && chosen.All(line => lines.Content(line).TrimStart().StartsWith(mark, StringComparison.Ordinal));
        var edits = new List<TextEdit>();
        if (remove)
        {
            foreach (int line in chosen)
            {
                string content = lines.Content(line);
                int at = Indentation(content);
                if (!content.AsSpan(at).StartsWith(mark, StringComparison.Ordinal)) continue;
                int length = mark.Length + (at + mark.Length < content.Length && content[at + mark.Length] == ' ' ? 1 : 0);
                edits.Add(new TextEdit(lines.Start(line) + at, length, string.Empty));
            }
        }
        else
        {
            int column = chosen.Min(line => Indentation(lines.Content(line)));
            foreach (int line in chosen) edits.Add(new TextEdit(lines.Start(line) + column, 0, mark + " "));
        }
        return new LineEditResult(edits, Map(selections, edits));
    }

    /// <summary>Puts each selection (or the line of a caret without one) between comment marks, or takes them away.</summary>
    /// <param name="text">The text.</param>
    /// <param name="selections">The carets.</param>
    /// <returns>The result.</returns>
    public static LineEditResult ToggleBlockComment(string text, IReadOnlyList<TextSelection> selections)
    {
        var lines = new Lines(text);
        var edits = new List<TextEdit>();
        int free = 0;
        foreach (TextSelection selection in selections.OrderBy(selection => selection.Start))
        {
            int start = selection.Start;
            int end = selection.End;
            if (selection.IsEmpty)
            {
                int line = lines.IndexOf(selection.Caret);
                start = lines.Start(line) + Indentation(lines.Content(line));
                end = Math.Max(start, lines.Start(line) + lines.Content(line).TrimEnd().Length);
            }
            if (start < free) continue;
            free = end + 1;
            ReadOnlySpan<char> inner = text.AsSpan(start, end - start);
            ReadOnlySpan<char> trimmed = inner.Trim();
            if (trimmed.Length >= 4 && trimmed.StartsWith("/*", StringComparison.Ordinal) && trimmed.EndsWith("*/", StringComparison.Ordinal))
            {
                int open = start + inner.Length - inner.TrimStart().Length;
                int close = start + inner.TrimEnd().Length - 2;
                int openLength = open + 2 < close && text[open + 2] == ' ' ? 3 : 2;
                int closeStart = close - 1 >= open + openLength && text[close - 1] == ' ' ? close - 1 : close;
                edits.Add(new TextEdit(open, openLength, string.Empty));
                edits.Add(new TextEdit(closeStart, close + 2 - closeStart, string.Empty));
            }
            else
            {
                // A comment cannot hold another: its end would close this one too early.
                if (inner.Contains("*/", StringComparison.Ordinal)) continue;
                if (start == end) edits.Add(new TextEdit(start, 0, "/*  */"));
                else
                {
                    edits.Add(new TextEdit(start, 0, "/* "));
                    edits.Add(new TextEdit(end, 0, " */"));
                }
            }
        }
        if (edits.Count == 0) return Nothing(selections);
        if (selections is [{ IsEmpty: true } only] && edits is [{ Text: "/*  */" } empty] && empty.Offset <= only.Caret)
        {
            // Inside the marks of an empty comment, ready to type.
            int caret = empty.Offset + 3;
            return new LineEditResult(edits, [new TextSelection(caret, caret)]);
        }
        return new LineEditResult(edits, Map(selections, edits));
    }

    /// <summary>Indents the lines of the carets by one step (blank lines are left alone).</summary>
    /// <param name="text">The text.</param>
    /// <param name="selections">The carets.</param>
    /// <param name="unit">One step: a tab or spaces.</param>
    /// <returns>The result.</returns>
    public static LineEditResult Indent(string text, IReadOnlyList<TextSelection> selections, string unit)
    {
        var lines = new Lines(text);
        TextEdit[] edits = Blocks(lines, selections).SelectMany(block => Enumerable.Range(block.First, block.Last - block.First + 1))
            .Where(line => lines.Content(line).Length > 0).Select(line => new TextEdit(lines.Start(line), 0, unit)).ToArray();
        return new LineEditResult(edits, Map(selections, edits));
    }

    /// <summary>Takes one step of indentation from the lines of the carets.</summary>
    /// <param name="text">The text.</param>
    /// <param name="selections">The carets.</param>
    /// <param name="width">How many spaces one step has.</param>
    /// <returns>The result.</returns>
    public static LineEditResult Outdent(string text, IReadOnlyList<TextSelection> selections, int width)
    {
        var lines = new Lines(text);
        var edits = new List<TextEdit>();
        foreach (int line in Blocks(lines, selections).SelectMany(block => Enumerable.Range(block.First, block.Last - block.First + 1)))
        {
            string content = lines.Content(line);
            int length = 0;
            while (length < content.Length && length < width && content[length] == ' ') length++;
            if (length < content.Length && length < width && content[length] == '\t') length++;
            if (length > 0) edits.Add(new TextEdit(lines.Start(line), length, string.Empty));
        }
        return new LineEditResult(edits, Map(selections, edits));
    }

    /// <summary>Makes a new line under or above the line of each caret, indented like it, with the caret on it.</summary>
    /// <param name="text">The text.</param>
    /// <param name="selections">The carets.</param>
    /// <param name="above">Above instead of under.</param>
    /// <param name="indent">Whether the new line takes the indentation.</param>
    /// <returns>The result.</returns>
    public static LineEditResult InsertLine(string text, IReadOnlyList<TextSelection> selections, bool above, bool indent)
    {
        var lines = new Lines(text);
        var edits = new List<TextEdit>();
        var carets = new List<TextSelection>();
        int before = 0;
        foreach (int line in selections.Select(selection => lines.IndexOf(selection.Caret)).Distinct().Order())
        {
            string content = lines.Content(line);
            string space = indent ? content[..Indentation(content)] : string.Empty;
            int offset = above ? lines.Start(line) : lines.End(line);
            edits.Add(new TextEdit(offset, 0, above ? space + lines.NewLine : lines.NewLine + space));
            int caret = offset + before + (above ? space.Length : lines.NewLine.Length + space.Length);
            carets.Add(new TextSelection(caret, caret));
            before += space.Length + lines.NewLine.Length;
        }
        return new LineEditResult(edits, carets);
    }

    /// <summary>Joins the lines of each caret into one, or its line with the next one, with one space between them.</summary>
    /// <param name="text">The text.</param>
    /// <param name="selections">The carets.</param>
    /// <returns>The result; a caret without a selection goes to where the lines were joined.</returns>
    public static LineEditResult JoinLines(string text, IReadOnlyList<TextSelection> selections)
    {
        var lines = new Lines(text);
        var edits = new List<TextEdit>();
        var joints = new List<(Block Block, int Edit)>();
        foreach (Block block in Blocks(lines, selections))
        {
            int last = Math.Min(lines.Count - 1, Math.Max(block.Last, block.First + 1));
            for (int line = block.First; line < last; line++)
            {
                int start = lines.Start(line) + lines.Content(line).TrimEnd().Length;
                string next = lines.Content(line + 1);
                int indentation = Indentation(next);
                // A line that is all blanks is counted from its start, so that this edit and the next one never overlap.
                if (edits.Count > 0) start = Math.Max(start, edits[^1].Offset + edits[^1].Length);
                bool space = start > lines.Start(block.First) && indentation < next.Length && next[indentation] != ')';
                edits.Add(new TextEdit(start, lines.Start(line + 1) + indentation - start, space ? " " : string.Empty));
            }
            if (edits.Count > 0 && last > block.First) joints.Add((block, edits.Count - 1));
        }
        if (edits.Count == 0) return Nothing(selections);
        return new LineEditResult(edits, selections.Select(selection =>
        {
            if (!selection.IsEmpty) return Map([selection], edits)[0];
            Block own = BlockOf(lines, selection);
            foreach ((Block block, int edit) in joints)
            {
                if (own.First < block.First || own.Last > block.Last) continue;
                int at = edits[edit].Offset + edits.Take(edit).Sum(item => item.Text.Length - item.Length);
                return new TextSelection(at, at);
            }
            return Map([selection], edits)[0];
        }).Distinct().ToArray());
    }

    /// <summary>Changes the letter case of each selection, or of the word at a caret without one.</summary>
    /// <param name="text">The text.</param>
    /// <param name="selections">The carets.</param>
    /// <param name="change">The change.</param>
    /// <returns>The result.</returns>
    public static LineEditResult ChangeCase(string text, IReadOnlyList<TextSelection> selections, CaseChange change)
    {
        TextRange[] ranges = selections.Select(selection => selection.IsEmpty ? WordAt(text, selection.Caret) ?? new TextRange(selection.Caret, 0) : new TextRange(selection.Start, selection.End - selection.Start))
            .Where(range => range.Length > 0).Distinct().OrderBy(range => range.Start).ToArray();
        if (ranges.Length == 0) return Nothing(selections);
        bool lower = change == CaseChange.Lower || change == CaseChange.Toggle && ranges.All(range => !text.AsSpan(range.Start, range.Length).ContainsAnyInRange('a', 'z'));
        var edits = new List<TextEdit>();
        foreach (TextRange range in ranges)
        {
            string old = text.Substring(range.Start, range.Length);
            string changed = change == CaseChange.Swap ? string.Concat(old.Select(c => char.IsUpper(c) ? char.ToLowerInvariant(c) : char.ToUpperInvariant(c))) : lower ? old.ToLowerInvariant() : old.ToUpperInvariant();
            if (changed != old) edits.Add(new TextEdit(range.Start, range.Length, changed));
        }
        return new LineEditResult(edits, selections);
    }

    /// <summary>Deletes from each caret to the end or the start of its line (a selection is deleted instead).</summary>
    /// <param name="text">The text.</param>
    /// <param name="selections">The carets.</param>
    /// <param name="toStart">To the start of the line instead of its end.</param>
    /// <returns>The result.</returns>
    public static LineEditResult DeleteToLineEdge(string text, IReadOnlyList<TextSelection> selections, bool toStart)
    {
        var lines = new Lines(text);
        var edits = new List<TextEdit>();
        foreach (TextSelection selection in selections.OrderBy(selection => selection.Start))
        {
            int line = lines.IndexOf(selection.Caret);
            int start = selection.IsEmpty && toStart ? lines.Start(line) : selection.Start;
            int end = selection.IsEmpty && !toStart ? lines.End(line) : selection.End;
            if (edits.Count > 0) start = Math.Max(start, edits[^1].Offset + edits[^1].Length);
            if (end > start) edits.Add(new TextEdit(start, end - start, string.Empty));
        }
        return new LineEditResult(edits, Map(selections, edits).Select(selection => new TextSelection(selection.Caret, selection.Caret)).Distinct().ToArray());
    }

    /// <summary>Selects the whole lines of each caret with their line ends; doing it again takes the next line too.</summary>
    /// <param name="text">The text.</param>
    /// <param name="selections">The carets.</param>
    /// <returns>The new carets.</returns>
    public static IReadOnlyList<TextSelection> SelectLines(string text, IReadOnlyList<TextSelection> selections)
    {
        var lines = new Lines(text);
        return selections.Select(selection =>
        {
            Block block = BlockOf(lines, selection);
            var whole = new TextSelection(lines.Start(block.First), lines.Next(block.Last));
            return !selection.IsEmpty && selection.Start == whole.Start && selection.End == whole.End && block.Last + 1 < lines.Count ? new TextSelection(whole.Start, lines.Next(block.Last + 1)) : whole;
        }).Distinct().ToArray();
    }

    /// <summary>Makes a caret on every line of each selection.</summary>
    /// <param name="text">The text.</param>
    /// <param name="selections">The carets.</param>
    /// <param name="keepSelected">Whether the selected part of each line stays selected; otherwise the carets go to the line ends.</param>
    /// <returns>The new carets.</returns>
    public static IReadOnlyList<TextSelection> SplitIntoLines(string text, IReadOnlyList<TextSelection> selections, bool keepSelected)
    {
        var lines = new Lines(text);
        var carets = new List<TextSelection>();
        foreach (TextSelection selection in selections)
        {
            if (selection.IsEmpty)
            {
                carets.Add(selection);
                continue;
            }
            Block block = BlockOf(lines, selection);
            for (int line = block.First; line <= block.Last && carets.Count < MaximumCarets; line++)
            {
                int end = keepSelected ? Math.Min(selection.End, lines.End(line)) : lines.End(line);
                carets.Add(new TextSelection(keepSelected ? Math.Max(selection.Start, lines.Start(line)) : end, end));
            }
        }
        return carets.Distinct().ToArray();
    }

    /// <summary>Selects every place where the selected text (or the whole word at the caret) is.</summary>
    /// <param name="text">The text.</param>
    /// <param name="selection">The main caret.</param>
    /// <returns>The new carets, the main one first; empty when there is nothing to look for.</returns>
    public static IReadOnlyList<TextSelection> AllOccurrences(string text, TextSelection selection)
    {
        TextRange? chosen = selection.IsEmpty ? WordAt(text, selection.Caret) : new TextRange(selection.Start, selection.End - selection.Start);
        if (chosen is not { Length: > 0 } range) return [];
        string query = text.Substring(range.Start, range.Length);
        var carets = new List<TextSelection> { new(range.Start, range.End) };
        for (int at = text.IndexOf(query, StringComparison.Ordinal); at >= 0 && carets.Count < MaximumCarets; at = text.IndexOf(query, at, StringComparison.Ordinal))
        {
            int end = at + query.Length;
            bool whole = !selection.IsEmpty || (at == 0 || !IsWord(text[at - 1])) && (end == text.Length || !IsWord(text[end]));
            if (at != range.Start && whole && (end <= range.Start || at >= range.End)) carets.Add(new TextSelection(at, end));
            at = end;
        }
        return carets;
    }

    /// <summary>
    /// The next larger thing around a selection: the word, the string, what is inside brackets, the brackets with it, the lines, and
    /// in the end the whole text.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="selection">The selection.</param>
    /// <returns>The larger selection, or the same one when everything is selected.</returns>
    public static TextSelection Expand(string text, TextSelection selection)
    {
        var lines = new Lines(text);
        int start = selection.Start;
        int end = selection.End;
        var best = new TextSelection(0, text.Length);
        void Offer(int from, int to)
        {
            if (from <= start && to >= end && to - from > end - start && to - from < best.End - best.Start) best = new TextSelection(from, to);
        }
        if (WordAt(text, start) is { } word) Offer(word.Start, word.End);
        foreach (CodePair pair in CodePairs.Find(text))
        {
            Offer(pair.Open + 1, pair.Close);
            Offer(pair.Open, pair.Close + 1);
        }
        Block block = BlockOf(lines, selection);
        Offer(lines.Start(block.First) + Indentation(lines.Content(block.First)), lines.Start(block.Last) + lines.Content(block.Last).TrimEnd().Length);
        Offer(lines.Start(block.First), lines.Next(block.Last));
        return best;
    }

    /// <summary>The word (letters, digits, <c>_</c> and <c>$</c>) at an offset, or the one that ends there.</summary>
    /// <param name="text">The text.</param>
    /// <param name="offset">The offset.</param>
    /// <returns>The word, or null.</returns>
    public static TextRange? WordAt(string text, int offset)
    {
        int start = Math.Clamp(offset, 0, text.Length);
        int end = start;
        while (start > 0 && IsWord(text[start - 1])) start--;
        while (end < text.Length && IsWord(text[end])) end++;
        return end > start ? new TextRange(start, end - start) : null;
    }

    /// <summary>The text after some edits.</summary>
    /// <param name="text">The text.</param>
    /// <param name="edits">The edits, ascending.</param>
    /// <returns>The changed text.</returns>
    public static string Apply(string text, IReadOnlyList<TextEdit> edits)
    {
        var result = new System.Text.StringBuilder(text.Length);
        int from = 0;
        foreach (TextEdit edit in edits)
        {
            result.Append(text, from, edit.Offset - from).Append(edit.Text);
            from = edit.Offset + edit.Length;
        }
        return result.Append(text, from, text.Length - from).ToString();
    }

    private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';

    private static int Indentation(string line)
    {
        int count = 0;
        while (count < line.Length && line[count] is ' ' or '\t') count++;
        return count;
    }

    private static LineEditResult Nothing(IReadOnlyList<TextSelection> selections) => new([], selections);

    // Where carets are after some edits. A caret at an insertion goes behind it; the start of a selection stays before it.
    private static TextSelection[] Map(IReadOnlyList<TextSelection> selections, IReadOnlyList<TextEdit> edits) => selections.Select(selection =>
    {
        if (selection.IsEmpty)
        {
            int caret = Map(selection.Caret, edits, true);
            return new TextSelection(caret, caret);
        }
        bool forward = selection.Caret > selection.Anchor;
        return new TextSelection(Map(selection.Anchor, edits, !forward), Map(selection.Caret, edits, forward));
    }).ToArray();

    private static int Map(int offset, IReadOnlyList<TextEdit> edits, bool afterInsertion)
    {
        int shift = 0;
        foreach (TextEdit edit in edits)
        {
            if (edit.Offset > offset || edit.Offset == offset && !afterInsertion) break;
            int end = edit.Offset + edit.Length;
            if (offset < end) return edit.Offset + shift + edit.Text.Length;
            shift += edit.Text.Length - edit.Length;
        }
        return offset + shift;
    }

    private readonly record struct Block(int First, int Last);

    // The lines a caret covers; the line a selection only reaches the start of is not one of them.
    private static Block BlockOf(Lines lines, TextSelection selection)
    {
        int first = lines.IndexOf(selection.Start);
        int last = lines.IndexOf(selection.End);
        if (last > first && lines.Start(last) == selection.End) last--;
        return new Block(first, last);
    }

    // The lines of all carets, in order, with those that touch made one.
    private static List<Block> Blocks(Lines lines, IReadOnlyList<TextSelection> selections)
    {
        var blocks = new List<Block>();
        foreach (Block block in selections.Select(selection => BlockOf(lines, selection)).OrderBy(block => block.First))
        {
            if (blocks.Count > 0 && block.First <= blocks[^1].Last + 1) blocks[^1] = new Block(blocks[^1].First, Math.Max(blocks[^1].Last, block.Last));
            else blocks.Add(block);
        }
        return blocks;
    }

    // The lines of a text, with the line ends of Windows, Unix and old Macs.
    private sealed class Lines
    {
        private readonly string _text;
        private readonly List<int> _starts = [0];
        private readonly List<int> _ends = [];

        public Lines(string text)
        {
            _text = text;
            for (int index = 0; index < text.Length; index++)
            {
                if (text[index] is not ('\r' or '\n')) continue;
                _ends.Add(index);
                if (text[index] == '\r' && index + 1 < text.Length && text[index + 1] == '\n') index++;
                _starts.Add(index + 1);
            }
            _ends.Add(text.Length);
        }

        public int Count => _starts.Count;

        public string NewLine => Count > 1 ? Delimiter(0) : "\n";

        public int Start(int line) => _starts[line];

        public int End(int line) => _ends[line];

        public int Next(int line) => line + 1 < Count ? _starts[line + 1] : _text.Length;

        public string Content(int line) => _text[_starts[line].._ends[line]];

        public string Delimiter(int line) => _text[_ends[line]..Next(line)];

        public int IndexOf(int offset)
        {
            int index = _starts.BinarySearch(offset);
            return index >= 0 ? index : ~index - 1;
        }
    }
}
