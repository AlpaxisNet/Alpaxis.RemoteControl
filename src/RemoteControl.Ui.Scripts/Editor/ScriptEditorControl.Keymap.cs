using Avalonia.Input;
using AvaloniaEdit.Document;
using RemoteControl.Core;
using RemoteControl.Scripting;
using RemoteControl.Scripting.Semantics;

namespace RemoteControl.Ui.Scripts;

// The keys of another code editor (options scriptkeybinds and scriptkeymap, off until switched on): a keymap says which command a key
// runs, and the commands are here. The Neovim keymap has modes instead, in VimMode. Keys a keymap does not use do what they always did.
public sealed partial class ScriptEditorControl
{
    private readonly List<TextSelection> _expandedFrom = [];
    private Keymap? _keymap;
    private VimMode? _vim;
    private KeyStroke? _chord;
    private Key? _heldKey;
    private TextSelection? _expandedTo;

    /// <summary>The keymap in use, or null while the option is off.</summary>
    internal Keymap? Keymap => _keymap;

    /// <summary>The modes of the Neovim keymap, or null with any other.</summary>
    internal VimMode? Vim => _vim;

    /// <summary>What the keymap waits for or which mode it is in, for the line of the window; empty when there is nothing to say.</summary>
    internal string KeymapStatus => _chord is { } first ? first + " ..." : _vim?.Status ?? string.Empty;

    /// <summary>Raised when <see cref="KeymapStatus"/> changed.</summary>
    internal event EventHandler? KeymapStatusChanged;

    /// <summary>Raised when the user asks to close the window from the keyboard (<c>:q</c>); true to save first (<c>:wq</c>).</summary>
    internal event EventHandler<bool>? CloseRequested;

    internal void RaiseKeymapStatus() => KeymapStatusChanged?.Invoke(this, EventArgs.Empty);

    internal void RequestSave() => SaveRequested?.Invoke(this, EventArgs.Empty);

    internal void RequestClose(bool save) => CloseRequested?.Invoke(this, save);

    internal void ShowMessage(string message) => Say(message);

    private void ApplyKeymap(RcOptions options)
    {
        Keymap? keymap = Keymap.For(options);
        if (ReferenceEquals(keymap, _keymap)) return;
        _keymap = keymap;
        _chord = null;
        _vim?.Leave();
        _vim = keymap is { HasModes: true } ? new VimMode(this) : null;
        RaiseKeymapStatus();
    }

    // Whether the keymap took the key. The bars of the control (find, go to line) only get the commands that open or drive them.
    private bool OnKeymapKey(KeyEventArgs e)
    {
        if (_keymap is null) return false;
        bool inText = IsTextFocused();
        // A macro is every key pressed in the text, also those the modes do not use.
        if (inText) _vim?.Record(e);
        // What is typed after : or / belongs to that line, whatever the keys do elsewhere.
        if (_vim is { IsPrompting: true }) return inText && _vim.OnKey(e);
        if (KeyStroke.From(e) is not { } stroke) return false;
        if (_chord is { } first)
        {
            // The second key of two; any other ends the wait, and does nothing else.
            _chord = null;
            RaiseKeymapStatus();
            if (!inText || _keymap.Find(first, stroke) is not { } chosen) return true;
            RunCommand(chosen);
            _vim?.OnCommand();
            return true;
        }
        if (inText && _keymap.StartsChord(stroke))
        {
            _chord = stroke;
            RaiseKeymapStatus();
            return true;
        }
        // The keys of a profile come before the modes, which get every other key.
        if (_keymap.Find(stroke) is not { } command) return _vim is not null && inText && _vim.OnKey(e);
        if (!inText && !WorksInBars(command)) return false;
        // A key that is held down asks for one save, not for one with every repetition.
        bool once = command is EditorCommand.Save or EditorCommand.Close;
        if (once && _heldKey == e.Key) return true;
        if (once) _heldKey = e.Key;
        RunCommand(command);
        if (inText) _vim?.OnCommand();
        return true;
    }

    private static bool WorksInBars(EditorCommand command) => command is EditorCommand.Find or EditorCommand.Replace or EditorCommand.FindNext or EditorCommand.FindPrevious or EditorCommand.GoToLine or EditorCommand.Save;

    /// <summary>Runs a command at the carets.</summary>
    /// <param name="command">The command.</param>
    internal void RunCommand(EditorCommand command)
    {
        HidePopups();
        string mark = _mode == ScriptEditorMode.Configuration ? "#" : "//";
        switch (command)
        {
            case EditorCommand.MoveLinesUp: Edit((text, carets) => LineEditing.MoveLines(text, carets, -1)); break;
            case EditorCommand.MoveLinesDown: Edit((text, carets) => LineEditing.MoveLines(text, carets, 1)); break;
            case EditorCommand.CopyLinesUp: Edit((text, carets) => LineEditing.CopyLines(text, carets, -1)); break;
            case EditorCommand.CopyLinesDown: Edit((text, carets) => LineEditing.CopyLines(text, carets, 1)); break;
            case EditorCommand.Duplicate: Edit(LineEditing.Duplicate); break;
            case EditorCommand.DeleteLines: Edit(LineEditing.DeleteLines); break;
            case EditorCommand.InsertLineBelow: Edit((text, carets) => LineEditing.InsertLine(text, carets, false, _editor.TextArea.IndentationStrategy is not null)); break;
            case EditorCommand.InsertLineAbove: Edit((text, carets) => LineEditing.InsertLine(text, carets, true, _editor.TextArea.IndentationStrategy is not null)); break;
            case EditorCommand.JoinLines: Edit(LineEditing.JoinLines); break;
            case EditorCommand.IndentLines: Edit((text, carets) => LineEditing.Indent(text, carets, IndentUnit)); break;
            case EditorCommand.OutdentLines: Edit((text, carets) => LineEditing.Outdent(text, carets, _editor.Options.IndentationSize)); break;
            case EditorCommand.ToggleLineComment: Edit((text, carets) => LineEditing.CommentLines(text, carets, mark, CommentChange.Toggle)); break;
            case EditorCommand.AddLineComment: Edit((text, carets) => LineEditing.CommentLines(text, carets, mark, CommentChange.Add)); break;
            case EditorCommand.RemoveLineComment: Edit((text, carets) => LineEditing.CommentLines(text, carets, mark, CommentChange.Remove)); break;
            // Configuration texts have no comment that spans lines.
            case EditorCommand.ToggleBlockComment: if (_mode != ScriptEditorMode.Configuration) Edit(LineEditing.ToggleBlockComment); break;
            case EditorCommand.UpperCase: Edit((text, carets) => LineEditing.ChangeCase(text, carets, CaseChange.Upper)); break;
            case EditorCommand.LowerCase: Edit((text, carets) => LineEditing.ChangeCase(text, carets, CaseChange.Lower)); break;
            case EditorCommand.ToggleCase: Edit((text, carets) => LineEditing.ChangeCase(text, carets, CaseChange.Toggle)); break;
            case EditorCommand.DeleteToLineEnd: Edit((text, carets) => LineEditing.DeleteToLineEdge(text, carets, false)); break;
            case EditorCommand.DeleteToLineStart: Edit((text, carets) => LineEditing.DeleteToLineEdge(text, carets, true)); break;
            case EditorCommand.Redo: if (!IsReadOnly) _editor.Redo(); break;
            case EditorCommand.Format: Format(); break;
            case EditorCommand.SelectLines: SetCarets(LineEditing.SelectLines(Text, _carets.All())); break;
            case EditorCommand.SelectNextOccurrence: _carets.SelectNextOccurrence(); break;
            case EditorCommand.DropLastOccurrence: _carets.RemoveLast(); break;
            case EditorCommand.SelectAllOccurrences: SetCarets(LineEditing.AllOccurrences(Text, _carets.All()[0])); break;
            case EditorCommand.AddCaretAbove: _carets.AddAdjacent(-1, false); break;
            case EditorCommand.AddCaretBelow: _carets.AddAdjacent(1, false); break;
            case EditorCommand.SplitIntoLines: SetCarets(LineEditing.SplitIntoLines(Text, _carets.All(), true)); break;
            case EditorCommand.CaretsAtLineEnds: SetCarets(LineEditing.SplitIntoLines(Text, _carets.All(), false)); break;
            case EditorCommand.ExpandSelection: ExpandSelection(); break;
            case EditorCommand.ShrinkSelection: ShrinkSelection(); break;
            case EditorCommand.GoToBracket:
                if (CodePairs.Partner(Text, _editor.CaretOffset) is { } partner) MoveTo(partner);
                break;
            case EditorCommand.PreviousFunction: GoToFunction(-1); break;
            case EditorCommand.NextFunction: GoToFunction(1); break;
            case EditorCommand.GoToLine: ShowGoToLine(); break;
            case EditorCommand.GoToDefinition: GoToDefinition(_editor.CaretOffset); break;
            case EditorCommand.ShowUsages: ShowUsages(); break;
            case EditorCommand.ShowHover: ShowHover(_editor.CaretOffset); break;
            case EditorCommand.Find: ShowFind(false); break;
            case EditorCommand.Replace: ShowFind(true); break;
            case EditorCommand.FindNext or EditorCommand.FindPrevious:
                if (string.IsNullOrEmpty(_findBox.Text)) _findBox.Text = s_lastFind;
                if (string.IsNullOrEmpty(_findBox.Text)) ShowFind(false);
                else FindNext(command == EditorCommand.FindPrevious);
                break;
            case EditorCommand.Fold: _folding.FoldAt(_editor.CaretOffset); break;
            case EditorCommand.Unfold: _folding.UnfoldAt(_editor.CaretOffset); break;
            case EditorCommand.FoldAll: _folding.FoldAll(); break;
            case EditorCommand.UnfoldAll: _folding.UnfoldAll(); break;
            case EditorCommand.Undo: if (!IsReadOnly) _editor.Undo(); break;
            case EditorCommand.ShowCompletion: AskForCompletion(); break;
            case EditorCommand.Save: RequestSave(); break;
            case EditorCommand.Close: RequestClose(false); break;
        }
    }

    /// <summary>One step of indentation as the options say: a tab or spaces.</summary>
    internal string IndentUnit => _editor.Options.ConvertTabsToSpaces ? new string(' ', _editor.Options.IndentationSize) : "\t";

    /// <summary>Changes the text at every caret as one undo step; nothing in a text that cannot be changed.</summary>
    /// <param name="command">The change.</param>
    /// <returns>Whether the text changed.</returns>
    internal bool Edit(Func<string, IReadOnlyList<TextSelection>, LineEditResult> command) => !IsReadOnly && Apply(command(Text, _carets.All()));

    private bool Apply(LineEditResult result)
    {
        if (result.Edits.Count == 0) return false;
        TextDocument document = _editor.Document;
        using (document.RunUpdate())
        {
            for (int index = result.Edits.Count - 1; index >= 0; index--)
            {
                TextEdit edit = result.Edits[index];
                document.Replace(edit.Offset, edit.Length, edit.Text);
            }
        }
        SetCarets(result.Selections);
        return true;
    }

    private void SetCarets(IReadOnlyList<TextSelection> carets)
    {
        if (carets.Count == 0) return;
        _carets.Set(carets);
        _editor.TextArea.Caret.BringCaretToView();
    }

    private void MoveTo(int offset)
    {
        _carets.Clear();
        SetCaret(offset);
        _editor.TextArea.Caret.BringCaretToView();
    }

    private void ExpandSelection()
    {
        TextSelection current = _carets.All()[0];
        TextSelection larger = LineEditing.Expand(Text, current);
        if (larger == current) return;
        // What was selected before is remembered only while nothing else changes the selection.
        if (_expandedTo != current) _expandedFrom.Clear();
        _expandedFrom.Add(current);
        _expandedTo = larger;
        SetCarets([larger]);
    }

    private void ShrinkSelection()
    {
        if (_expandedFrom.Count == 0 || _expandedTo != _carets.All()[0]) return;
        TextSelection smaller = _expandedFrom[^1];
        _expandedFrom.RemoveAt(_expandedFrom.Count - 1);
        _expandedTo = smaller;
        SetCarets([smaller]);
    }

    private void GoToFunction(int direction)
    {
        if (_mode != ScriptEditorMode.Script || Text.Length > ExplicitModelCharacters) return;
        int caret = _editor.CaretOffset;
        int[] names = (CurrentModel ?? ScriptModel.Build(Text)).Functions.Select(function => function.NameStart).Order().ToArray();
        int target = direction > 0 ? names.FirstOrDefault(name => name > caret, -1) : names.LastOrDefault(name => name < caret, -1);
        if (target >= 0) MoveTo(target);
    }
}
