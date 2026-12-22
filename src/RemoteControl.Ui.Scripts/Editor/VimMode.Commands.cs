using System.Globalization;
using System.Text.RegularExpressions;
using AvaloniaEdit.Document;
using RemoteControl.Scripting;

namespace RemoteControl.Ui.Scripts;

// The line that : / and ? open, the range before a command (:%s, :1,5s, :'<,'>s), and :s with its question for every match (flag c).
internal sealed partial class VimMode
{
    // So many edits are made as one change of the text between the first and the last.
    private const int ManyEdits = 2000;

    private static string? s_lastCommand;
    private static string? s_lastSubstitution;
    private static string? s_lastPattern;

    private Confirmation? _confirm;

    private void RunPrompt()
    {
        char kind = _prompt[0];
        string command = _prompt[1..];
        SetMode(_promptFrom);
        if (kind != ':')
        {
            if (command.Length > 0) SearchFor(new Search(command, false, kind == '?'));
            else if (s_search is not null) s_search = s_search with { Backwards = kind == '?' };
            if (s_search is not null) Feed('n');
            return;
        }
        // The commands are about lines: a selection ends.
        if (IsVisual) Escape();
        command = command.Trim();
        if (command.Length > 0) s_lastCommand = command;
        RunCommandLine(command);
        if (_mode == Mode.Normal) Clamp();
    }

    // The last search is also the pattern of :s//new/: the same plain text, with capitals that count only when it has one.
    private static void SearchFor(Search search)
    {
        s_search = search;
        string plain = search.Query.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("^", "\\^", StringComparison.Ordinal).Replace("$", "\\$", StringComparison.Ordinal);
        s_lastPattern = "\\V" + (search.Whole ? "\\<" + plain + "\\>" : search.Query.Any(char.IsUpper) ? plain : "\\c" + plain);
    }

    private Verdict CommandAgain(int times)
    {
        if (s_lastCommand is not { } command) return Verdict.Invalid;
        if (IsVisual) Escape();
        for (int time = 0; time < times && !_failed && _mode == Mode.Normal; time++) RunCommandLine(command);
        return Verdict.Done;
    }

    private void RunCommandLine(string command)
    {
        int at = 0;
        if (!ReadRange(command, ref at, out (int First, int Last)? range)) return;
        string name = command[at..].TrimStart();
        switch (name)
        {
            case "":
                if (range is { } lines)
                {
                    _jump = MarkAt(_editor.CaretOffset);
                    _owner.SetCaret(FirstOfLine(Text, lines.Last));
                    _editor.TextArea.Caret.BringCaretToView();
                }
                return;
            case "w" or "write" or "w!": _owner.RequestSave(); return;
            case "q" or "quit" or "q!": _owner.RequestClose(false); return;
            case "wq" or "x" or "wq!" or "x!": _owner.RequestClose(true); return;
            case "noh" or "nohlsearch": _owner.ShowMessage(string.Empty); return;
        }
        if (name.StartsWith("substitute", StringComparison.Ordinal)) name = "s" + name["substitute".Length..];
        if (name[0] == 's' && (name.Length == 1 || !char.IsLetterOrDigit(name[1])))
        {
            int current = _editor.TextArea.Caret.Line;
            Substitute(name[1..], range ?? (current, current));
            return;
        }
        Fail("Not an editor command: " + command);
    }

    private void Fail(string message)
    {
        _failed = true;
        _owner.ShowMessage(message);
    }

    // ---- ranges ------------------------------------------------------------------------------------------------------------

    // The lines before a command, null when it has none; false (and a message) when they cannot be read.
    private bool ReadRange(string command, ref int at, out (int First, int Last)? range)
    {
        range = null;
        if (command.StartsWith('%'))
        {
            at = 1;
            range = (1, _editor.Document.LineCount);
            return true;
        }
        int start = at;
        if (!ReadLine(command, ref at, out int? first)) return false;
        if (at >= command.Length || command[at] is not (',' or ';'))
        {
            if (at > start) range = (first!.Value, first.Value);
            return true;
        }
        at++;
        if (!ReadLine(command, ref at, out int? last)) return false;
        int current = _editor.TextArea.Caret.Line;
        (int one, int other) = (first ?? current, last ?? current);
        range = (Math.Min(one, other), Math.Max(one, other));
        return true;
    }

    // A line: a number, . $ or a mark, with +n and -n after it.
    private bool ReadLine(string command, ref int at, out int? line)
    {
        line = null;
        while (at < command.Length && command[at] == ' ') at++;
        if (at >= command.Length) return true;
        if (char.IsAsciiDigit(command[at])) line = Digits(command, ref at);
        else if (command[at] is '.' or '$') line = command[at++] == '$' ? _editor.Document.LineCount : _editor.TextArea.Caret.Line;
        else if (command[at] == '\'')
        {
            char name = at + 1 < command.Length ? command[at + 1] : ' ';
            if (MarkOffset(name) is not { } mark)
            {
                Fail("There is no mark " + name + ".");
                return false;
            }
            at += 2;
            line = _editor.Document.GetLineByOffset(mark).LineNumber;
        }
        while (at < command.Length && command[at] is '+' or '-')
        {
            int sign = command[at++] == '+' ? 1 : -1;
            int by = at < command.Length && char.IsAsciiDigit(command[at]) ? Digits(command, ref at) : 1;
            line = (line ?? _editor.TextArea.Caret.Line) + sign * by;
        }
        if (line is { } number) line = Math.Clamp(number, 1, _editor.Document.LineCount);
        return true;
    }

    private static int Digits(string command, ref int at)
    {
        int start = at;
        while (at < command.Length && char.IsAsciiDigit(command[at])) at++;
        return int.TryParse(command.AsSpan(start, at - start), NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? Math.Min(number, 100_000_000) : 100_000_000;
    }

    // ---- :s ----------------------------------------------------------------------------------------------------------------

    private void Substitute(string arguments, (int First, int Last) lines)
    {
        // :s alone is the last one again, on this line.
        if (arguments.Length == 0)
        {
            if (s_lastSubstitution is null)
            {
                Fail("There is no substitution yet.");
                return;
            }
            arguments = s_lastSubstitution;
        }
        if (VimSubstitution.Parse(arguments, s_lastPattern, out string problem) is not { } substitution)
        {
            Fail(problem);
            return;
        }
        s_lastSubstitution = arguments;
        s_lastPattern = substitution.Pattern;
        TextDocument document = _editor.Document;
        VimSubstitutionResult found;
        try
        {
            found = substitution.Find(Text, document.GetLineByNumber(lines.First).Offset, document.GetLineByNumber(lines.Last).Offset);
        }
        catch (RegexMatchTimeoutException)
        {
            Fail("The pattern takes too long on this text: " + substitution.Pattern);
            return;
        }
        if (found.Edits.Count == 0)
        {
            if (!substitution.Quiet) Fail("Pattern not found: " + substitution.Pattern);
            return;
        }
        if (substitution.CountOnly)
        {
            _owner.ShowMessage(Counted(found.Edits.Count, "match", "matches", found.Lines));
            return;
        }
        if (!CanEdit()) return;
        if (substitution.Confirm)
        {
            _confirm = new Confirmation(found.Edits, document.Version, Print.Of(Text));
            Ask();
            return;
        }
        Apply(found.Edits);
        TextEdit last = found.Edits[^1];
        int moved = 0;
        for (int index = 0; index < found.Edits.Count - 1; index++) moved += found.Edits[index].Text.Length - found.Edits[index].Length;
        _owner.SetCaret(VimText.FirstNonBlank(Text, last.Offset + moved + last.Text.Length));
        _edited = MarkAt(_editor.CaretOffset);
        _editor.TextArea.Caret.BringCaretToView();
        _owner.ShowMessage(Counted(found.Edits.Count, "substitution", "substitutions", found.Lines));
    }

    private void Apply(IReadOnlyList<TextEdit> edits)
    {
        TextDocument document = _editor.Document;
        if (edits.Count == 0) return;
        if (edits.Count > ManyEdits)
        {
            string text = Text;
            int start = edits[0].Offset;
            int end = edits[^1].Offset + edits[^1].Length;
            document.Replace(start, end - start, LineEditing.Apply(text[start..end], edits.Select(edit => edit with { Offset = edit.Offset - start }).ToArray()));
            return;
        }
        using (document.RunUpdate())
        {
            for (int index = edits.Count - 1; index >= 0; index--) document.Replace(edits[index].Offset, edits[index].Length, edits[index].Text);
        }
    }

    private static string Counted(int count, string one, string many, int lines) => count + " " + (count == 1 ? one : many) + " on " + lines + (lines == 1 ? " line" : " lines");

    // Shows the next match and asks for it.
    private void Ask()
    {
        Confirmation confirm = _confirm!;
        TextEdit edit = confirm.Edits[confirm.At];
        _editor.TextArea.ClearSelection();
        int start = edit.Offset + confirm.Moved;
        _owner.Folding.Reveal(start);
        if (edit.Length > 0) _editor.TextArea.Selection = AvaloniaEdit.Editing.Selection.Create(_editor.TextArea, start, start + edit.Length);
        _editor.TextArea.Caret.Offset = start;
        _editor.TextArea.Caret.BringCaretToView();
        string with = edit.Text.ReplaceLineEndings(" ");
        confirm.Question = "Replace with \"" + (with.Length > 30 ? with[..30] + "..." : with) + "\"? y n a q l";
        SetMode(Mode.Confirm);
    }

    // y this one, n not this one, a all that are left, q no more, l this one and no more.
    private void Answer(char key)
    {
        if (_confirm is not { } confirm || !ReferenceEquals(confirm.Version, _editor.Document.Version))
        {
            // The text is another one than what was asked about.
            EndConfirm();
            return;
        }
        if (key is not ('y' or 'n' or 'a' or 'q' or 'l')) return;
        if (key is 'y' or 'a' or 'l')
        {
            int until = key == 'a' ? confirm.Edits.Count : confirm.At + 1;
            TextEdit[] edits = confirm.Edits.Skip(confirm.At).Take(until - confirm.At).Select(edit => edit with { Offset = edit.Offset + confirm.Moved }).ToArray();
            Apply(edits);
            confirm.Moved += edits.Sum(edit => edit.Text.Length - edit.Length);
            confirm.Made += edits.Length;
            confirm.Version = _editor.Document.Version;
            confirm.At = until;
        }
        else confirm.At++;
        if (key is 'y' or 'n' && confirm.At < confirm.Edits.Count) Ask();
        else EndConfirm();
    }

    private void EndConfirm()
    {
        Confirmation? confirm = _confirm;
        _confirm = null;
        int caret = _editor.CaretOffset;
        SetMode(Mode.Normal);
        _owner.SetCaret(caret);
        Clamp();
        if (confirm is null) return;
        // One u takes back all that was said yes to.
        RememberSession(confirm.Before);
        if (confirm.Made > 0) _edited = MarkAt(_editor.CaretOffset);
        _owner.ShowMessage(confirm.Made + (confirm.Made == 1 ? " substitution" : " substitutions"));
    }

    private sealed class Confirmation(IReadOnlyList<TextEdit> edits, ITextSourceVersion version, Print before)
    {
        public IReadOnlyList<TextEdit> Edits { get; } = edits;

        public ITextSourceVersion Version { get; set; } = version;

        public Print Before { get; } = before;

        public string Question { get; set; } = string.Empty;

        public int At { get; set; }

        public int Moved { get; set; }

        public int Made { get; set; }
    }
}
