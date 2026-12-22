using Avalonia.Input;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using RemoteControl.Scripting;
using RemoteControl.Ui.Common;

namespace RemoteControl.Ui.Scripts;

/// <summary>
/// The Neovim keymap of the script editor: normal, insert, visual, visual line and visual block mode with counts, registers, the operators
/// <c>d c y &gt; &lt; gc g~ gu gU</c> over movements and text objects, <c>.</c>, searching with <c>/ ? n N * #</c>, macros (<c>q @</c>), marks
/// (<c>m ' `</c>), and the commands <c>:w :q :wq :x :noh</c>, <c>:line</c> and <c>:s</c> over a range. What is typed so far is kept as text and
/// read again from its start with every key, so a command is simply repeated by reading its text again. Keys it does not use (Ctrl+S, Ctrl+C,
/// Alt keys) do what they do without it. Ctrl+V starts visual block mode as in Neovim, so pasting is Ctrl+Shift+V, or Ctrl+V while inserting.
/// Used on the UI thread.
/// </summary>
internal sealed partial class VimMode
{
    private const char Left = '\uE000';
    private const char Right = '\uE001';
    private const char Up = '\uE002';
    private const char Down = '\uE003';
    private const char Home = '\uE004';
    private const char End = '\uE005';
    private const char HalfDown = '\u0004';
    private const char HalfUp = '\u0015';
    private const char PageDown = '\u0006';
    private const char PageUp = '\u0002';
    private const char ScrollDown = '\u0005';
    private const char ScrollUp = '\u0019';
    private const char Redo = '\u0012';
    private const char BlockKey = '\u0016';
    private const int MaximumCount = 100_000;
    private const int MaximumSessions = 500;

    // The registers and the last search are those of the program, so that text goes from one script window to another.
    private static readonly Dictionary<char, Register> s_registers = [];
    private static Search? s_search;

    private readonly ScriptEditorControl _owner;
    private readonly TextEditor _editor;
    private readonly List<(Print Before, Print After)> _sessions = [];
    private Mode _mode;
    private Mode _promptFrom;
    private string _pending = string.Empty;
    private string _prompt = string.Empty;
    private string _status = string.Empty;
    private int _anchor;
    private int _cursor;
    private int _column;
    private int _columnAt = -1;
    private (char Key, char Wanted)? _lineFind;
    private TextSelection? _shown;
    private Change? _last;
    private Span? _span;
    private bool _changed;
    private bool _repeating;
    private bool _keepScroll;
    private bool _keepColumn;
    private Print _before;
    private TextAnchor? _insertStart;
    private int _insertCount;
    private int _insertLength;
    private int? _insertReturn;

    /// <summary>Starts in normal mode.</summary>
    /// <param name="owner">The editor.</param>
    public VimMode(ScriptEditorControl owner)
    {
        _owner = owner;
        _editor = owner.Editor;
        Reset();
    }

    private enum Mode
    {
        Normal,
        Insert,
        Visual,
        VisualLine,
        VisualBlock,
        Prompt,
        Confirm,
    }

    private enum Verdict
    {
        Incomplete,
        Done,
        Invalid,
    }

    /// <summary>The mode with the keys typed so far, or the command line being typed.</summary>
    public string Status => _status;

    /// <summary>Whether a command line, a search or the answer to a question is being typed.</summary>
    public bool IsPrompting => _mode is Mode.Prompt or Mode.Confirm;

    private string Text => _editor.Document.Text;

    private bool IsVisual => _mode is Mode.Visual or Mode.VisualLine or Mode.VisualBlock;

    /// <summary>Back to normal mode, with nothing remembered of the text before (a new text was opened).</summary>
    public void Reset()
    {
        _sessions.Clear();
        _pending = string.Empty;
        _shown = null;
        _insertStart = null;
        _columnAt = -1;
        _confirm = null;
        SetMode(Mode.Normal);
        // The marks are places of the text before.
        _marks.Clear();
        _visual = null;
        _jump = _edited = null;
    }

    /// <summary>Gives the editor back as it is without the keymap.</summary>
    public void Leave()
    {
        if (IsVisual) _editor.TextArea.ClearSelection();
        _owner.Carets.Clear();
        _editor.TextArea.OverstrikeMode = false;
    }

    /// <summary>The program selected a place to show it (a definition, a match): the selection is not one the user made.</summary>
    public void OnShown()
    {
        if (_mode == Mode.Insert) return;
        _pending = string.Empty;
        _shown = _owner.Carets.All()[0];
        SetMode(Mode.Normal);
    }

    /// <summary>A command of a keybind profile ran at the carets: keys typed before it are forgotten, and a selection it made is visual mode.</summary>
    public void OnCommand()
    {
        _pending = string.Empty;
        _columnAt = -1;
        if (_mode != Mode.Insert)
        {
            Sync();
            if (_mode == Mode.Normal && _owner.Carets.Count == 0) Clamp();
        }
        ShowStatus();
    }

    /// <summary>A key was pressed in the text.</summary>
    /// <param name="e">The key.</param>
    /// <returns>Whether it was used; keys that type a character come again through <see cref="OnText"/>.</returns>
    public bool OnKey(KeyEventArgs e)
    {
        if (KeyStroke.From(e) is not { } stroke || stroke.Modifiers.HasFlag(KeyModifiers.Alt)) return false;
        bool control = stroke.Modifiers.HasFlag(KeyModifiers.Control);
        bool shift = stroke.Modifiers.HasFlag(KeyModifiers.Shift);
        if (e.Key == Key.Escape || control && !shift && stroke.Name == "[")
        {
            Escape();
            return true;
        }
        if (_mode == Mode.Confirm) return control || e.Key == Key.Tab || Special(e.Key) != '\0';
        if (control && shift && e.Key == Key.V)
        {
            if (_mode != Mode.Prompt) PasteClipboard();
            return true;
        }
        if (_mode == Mode.Insert)
        {
            if (!control || shift || e.Key != Key.W) return false;
            DeleteWordBefore();
            return true;
        }
        if (_mode == Mode.Prompt)
        {
            switch (e.Key)
            {
                case Key.Enter: RunPrompt(); return true;
                case Key.Back:
                    if (_prompt.Length <= 1) Escape();
                    else
                    {
                        _prompt = _prompt[..^1];
                        ShowStatus();
                    }
                    return true;
                default: return control || Special(e.Key) != '\0' || e.Key == Key.Tab;
            }
        }
        if (control)
        {
            char command = shift ? '\0' : e.Key switch
            {
                Key.D => HalfDown,
                Key.U => HalfUp,
                Key.F => PageDown,
                Key.B => PageUp,
                Key.E => ScrollDown,
                Key.Y => ScrollUp,
                Key.R => Redo,
                Key.V => BlockKey,
                _ => '\0',
            };
            if (command == '\0') return false;
            Feed(command);
            return true;
        }
        if (e.Key == Key.Tab) return true;
        char special = Special(e.Key);
        // Shift with an arrow selects as it always does; the selection is taken as visual mode with the next key.
        if (special == '\0' || shift && special is Left or Right or Up or Down or Home or End or PageDown or PageUp) return false;
        Feed(special);
        return true;
    }

    /// <summary>Text was typed.</summary>
    /// <param name="text">The text.</param>
    /// <returns>Whether it was used; in insert mode it is typed into the script.</returns>
    public bool OnText(string text)
    {
        Record(text);
        if (_mode == Mode.Insert) return false;
        for (int index = 0; index < text.Length; index++)
        {
            if (_mode == Mode.Insert)
            {
                _editor.TextArea.PerformTextInput(text[index..]);
                break;
            }
            if (!char.IsControl(text[index])) Feed(text[index]);
        }
        return true;
    }

    private static char Special(Key key) => key switch
    {
        Key.Left => Left,
        Key.Right => Right,
        Key.Up => Up,
        Key.Down => Down,
        Key.Home => Home,
        Key.End => End,
        Key.PageDown => PageDown,
        Key.PageUp => PageUp,
        Key.Enter => '\r',
        Key.Back => Left,
        Key.Delete => 'x',
        Key.Insert => 'i',
        _ => '\0',
    };

    // ---- modes -------------------------------------------------------------------------------------------------------------

    private void SetMode(Mode mode)
    {
        if (IsVisual && mode is not (Mode.Visual or Mode.VisualLine or Mode.VisualBlock) && !_repeating) RememberVisual();
        _mode = mode;
        // Writing over the text has the block caret, which is the one of normal mode.
        _editor.TextArea.OverstrikeMode = mode != Mode.Insert;
        ShowStatus();
    }

    private void ShowStatus()
    {
        string status = _mode switch
        {
            Mode.Insert => "-- INSERT --",
            Mode.Visual => "-- VISUAL --",
            Mode.VisualLine => "-- VISUAL LINE --",
            Mode.VisualBlock => "-- VISUAL BLOCK --",
            Mode.Prompt => _prompt,
            Mode.Confirm => _confirm?.Question ?? string.Empty,
            _ => "-- NORMAL --",
        };
        string typed = string.Concat(_pending.Where(c => c is > ' ' and < Left));
        if (_recording is not null) status += "  recording @" + _recordingTo;
        if (typed.Length > 0) status += "  " + typed;
        if (status == _status) return;
        _status = status;
        _owner.RaiseKeymapStatus();
    }

    private void Escape()
    {
        _owner.HidePopups();
        _pending = string.Empty;
        if (_mode == Mode.Insert) LeaveInsert();
        else if (_mode == Mode.Confirm) EndConfirm();
        else if (_mode == Mode.Prompt && _promptFrom is Mode.Visual or Mode.VisualLine or Mode.VisualBlock)
        {
            // The selection is still there, and so are the carets of a block.
            SetMode(_promptFrom);
            return;
        }
        else
        {
            Sync();
            int caret = IsVisual ? _cursor : _editor.CaretOffset;
            SetMode(Mode.Normal);
            _owner.SetCaret(caret);
        }
        _owner.Carets.Clear();
        if (_mode == Mode.Normal) Clamp();
        ShowStatus();
    }

    private void Feed(char key)
    {
        if (_mode == Mode.Confirm)
        {
            Answer(key);
            return;
        }
        if (_mode == Mode.Prompt)
        {
            _prompt += key;
            ShowStatus();
            return;
        }
        Sync();
        _pending += key;
        _changed = false;
        _span = null;
        _keepScroll = false;
        _keepColumn = false;
        _before = Print.Of(Text);
        string keys = _pending;
        Verdict verdict = Execute(keys);
        if (verdict != Verdict.Incomplete)
        {
            _pending = string.Empty;
            if (verdict == Verdict.Invalid) _failed = true;
            if (_changed && !_repeating) _last = new Change(keys, _span, string.Empty);
            if (_changed) _edited = MarkAt(_editor.CaretOffset);
            if (_mode == Mode.Normal) Clamp();
            // The column of j and k is that of the caret again as soon as anything else moved it.
            _columnAt = _keepColumn ? _editor.CaretOffset : -1;
            if (!_keepScroll && !_playing) _editor.TextArea.Caret.BringCaretToView();
        }
        ShowStatus();
        if (_frames.Count > 0) Play();
    }

    // Takes over what the mouse or a key of the editor did since the last command: a selection is visual mode, none is normal mode.
    private void Sync()
    {
        if (_pending.Length > 0) return;
        TextSelection selection = _owner.Carets.All()[0];
        if (_shown is { } shown)
        {
            _shown = null;
            if (shown == selection && !selection.IsEmpty)
            {
                _owner.SetCaret(selection.Start);
                return;
            }
        }
        if (_mode == Mode.VisualBlock && _blockShown == (selection, _owner.Carets.Count)) return;
        if (IsVisual)
        {
            (int start, int end) = _mode == Mode.VisualBlock ? (-1, -1) : VisualRange();
            if (selection.Start == start && selection.End == end && !selection.IsEmpty) return;
            if (selection.IsEmpty)
            {
                SetMode(Mode.Normal);
                return;
            }
        }
        if (selection.IsEmpty) return;
        bool forward = selection.Caret >= selection.Anchor;
        _anchor = forward ? selection.Start : selection.End - 1;
        _cursor = forward ? selection.End - 1 : selection.Start;
        SetMode(Mode.Visual);
    }

    // In normal mode the caret is on a character, never behind the last one of the line.
    private void Clamp()
    {
        int caret = _editor.CaretOffset;
        DocumentLine line = _editor.Document.GetLineByOffset(caret);
        int last = Math.Max(line.Offset, line.EndOffset - 1);
        if (caret > last) _editor.CaretOffset = last;
    }

    private (int Start, int End) VisualRange()
    {
        string text = Text;
        int first = Math.Clamp(Math.Min(_anchor, _cursor), 0, text.Length);
        int last = Math.Clamp(Math.Max(_anchor, _cursor), 0, text.Length);
        // Of a block these are its lines; what is in it says Segments.
        if (_mode is Mode.VisualLine or Mode.VisualBlock) return (VimText.LineStart(text, first), VimText.NextLine(text, last));
        // On a line end the whole of it is selected.
        return (first, last == VimText.LineEnd(text, last) ? VimText.NextLine(text, last) : last + 1);
    }

    private void ShowVisual()
    {
        if (_mode == Mode.VisualBlock)
        {
            ShowBlock();
            return;
        }
        _owner.Carets.Clear();
        _owner.Folding.Reveal(_cursor);
        (int start, int end) = VisualRange();
        if (start == end) _editor.TextArea.ClearSelection();
        else _editor.TextArea.Selection = Selection.Create(_editor.TextArea, start, end);
        _editor.TextArea.Caret.Offset = Math.Clamp(_cursor, 0, _editor.Document.TextLength);
    }

    // ---- reading commands --------------------------------------------------------------------------------------------------

    private Verdict Execute(string keys)
    {
        int at = 0;
        int count = Number(keys, ref at);
        char register = '\0';
        if (at < keys.Length && keys[at] == '"')
        {
            if (at + 1 >= keys.Length) return Verdict.Incomplete;
            register = keys[at + 1];
            at += 2;
            int more = Number(keys, ref at);
            if (more > 0) count = Math.Min(MaximumCount, Math.Max(1, count) * more);
        }
        if (at >= keys.Length) return Verdict.Incomplete;
        if (keys[at] is 'g' or 'z' or 'Z' && at + 1 >= keys.Length) return Verdict.Incomplete;
        if (IsVisual && Visual(keys, at, count, register) is { } visual) return visual;
        if (!IsVisual && OperatorAt(keys, at) is { } name) return Operator(name, keys, at + name.Length, count, register);
        if (!IsVisual && Simple(keys, at, count, register) is { } simple) return simple;
        if (Shared(keys, at, count) is { } shared) return shared;

        int caret = IsVisual ? _cursor : _editor.CaretOffset;
        Verdict verdict = ReadMotion(keys, at, caret, count, null, out Motion motion);
        if (verdict != Verdict.Done) return verdict;
        // A movement that stays where it is failed, which is what ends a macro that goes down line by line.
        if (motion.Target == caret && keys[at] is 'h' or 'l' or 'j' or 'k' or 'w' or 'W' or 'b' or 'B' or 'e' or 'E' or '+' or '-' or '\r' or Left or Right or Up or Down) _failed = true;
        if (IsJump(keys, at)) _jump = MarkAt(caret);
        if (IsVisual)
        {
            _cursor = motion.Target;
            if (_mode == Mode.VisualBlock) KeepBlockColumn(keys, at);
            ShowVisual();
        }
        else _owner.SetCaret(motion.Target);
        return Verdict.Done;
    }

    private static int Number(string keys, ref int at)
    {
        int number = 0;
        while (at < keys.Length && (keys[at] is >= '1' and <= '9' || keys[at] == '0' && number > 0))
            number = Math.Min(MaximumCount, number * 10 + (keys[at++] - '0'));
        return number;
    }

    private static string? OperatorAt(string keys, int at) => keys[at] switch
    {
        'd' or 'c' or 'y' or '>' or '<' => keys[at].ToString(),
        'g' when keys[at + 1] is 'c' or '~' or 'u' or 'U' => keys.Substring(at, 2),
        _ => null,
    };

    private Verdict Operator(string name, string keys, int at, int count, char register)
    {
        int more = Number(keys, ref at);
        if (at >= keys.Length) return Verdict.Incomplete;
        if (more > 0) count = Math.Min(MaximumCount, Math.Max(1, count) * more);
        string text = Text;
        int caret = _editor.CaretOffset;
        if (keys[at] == name[^1])
        {
            int last = caret;
            for (int line = 1; line < count && VimText.NextLine(text, last) < text.Length; line++) last = VimText.NextLine(text, last);
            return Operate(name, VimText.LineStart(text, caret), VimText.NextLine(text, last), true, register, 1);
        }
        if (keys[at] is 'i' or 'a')
        {
            if (at + 1 >= keys.Length) return Verdict.Incomplete;
            if (VimText.Object(text, caret, keys[at + 1], keys[at] == 'a') is not { } target) return Verdict.Invalid;
            return Operate(name, target.Start, target.End, target.Linewise, register, 1);
        }
        Verdict verdict = ReadMotion(keys, at, caret, count, name, out Motion motion);
        if (verdict != Verdict.Done) return verdict;
        int start = Math.Min(caret, motion.Target);
        int end = Math.Max(caret, motion.Target);
        if (motion.Linewise) return Operate(name, VimText.LineStart(text, start), VimText.NextLine(text, end), true, register, 1);
        if (motion.Inclusive) return Operate(name, start, Math.Min(text.Length, end + 1), false, register, 1);
        if (keys[at] is 'w' or 'W')
        {
            // The last word of a line ends there, not at the first word of the next one.
            int word = end;
            while (word > start && char.IsWhiteSpace(text[word - 1])) word--;
            if (text.AsSpan(word, end - word).Contains('\n')) end = word > start ? VimText.LineEnd(text, word) : VimText.LineEnd(text, start);
        }
        else if (end > start && end == VimText.LineStart(text, end) && VimText.LineStart(text, start) != end)
        {
            // A movement that stops at the start of a line leaves that line alone, and takes whole lines when it began at one.
            if (start <= VimText.FirstNonBlank(text, start)) return Operate(name, VimText.LineStart(text, start), end, true, register, 1);
            end = VimText.LineEnd(text, end - 1);
        }
        return end > start || name == "c" ? Operate(name, start, end, false, register, 1) : Verdict.Done;
    }

    // Commands that are no movement and take no operator, in normal mode; null when the keys are none.
    private Verdict? Simple(string keys, int at, int count, char register)
    {
        string text = Text;
        int caret = _editor.CaretOffset;
        int times = Math.Max(1, count);
        int lineStart = VimText.LineStart(text, caret);
        int lineEnd = VimText.LineEnd(text, caret);
        switch (keys[at])
        {
            case 'i': return Insert(caret, times);
            case 'I': return Insert(VimText.FirstNonBlank(text, caret), times);
            case 'a': return Insert(Math.Min(lineEnd, caret + 1), times);
            case 'A': return Insert(lineEnd, times);
            case 'o' or 'O':
                if (!CanEdit()) return Verdict.Done;
                _owner.Edit((before, _) => LineEditing.InsertLine(before, [new TextSelection(caret, caret)], keys[at] == 'O', _editor.TextArea.IndentationStrategy is not null));
                return Insert(_editor.CaretOffset, 1);
            case 'R':
                Insert(caret, 1);
                if (_mode == Mode.Insert) _editor.TextArea.OverstrikeMode = true;
                return Verdict.Done;
            case 'x': return lineEnd > caret ? Operate("d", caret, Math.Min(lineEnd, caret + times), false, register, 1) : Verdict.Invalid;
            case 'X': return caret > lineStart ? Operate("d", Math.Max(lineStart, caret - times), caret, false, register, 1) : Verdict.Invalid;
            case 's': return Operate("c", caret, Math.Min(lineEnd, caret + times), false, register, 1);
            case 'S': return Execute((register == '\0' ? string.Empty : "\"" + register) + times + "cc");
            case 'D' or 'C' or 'Y': return Execute((register == '\0' ? string.Empty : "\"" + register) + times + char.ToLowerInvariant(keys[at]) + "$");
            case 'p' or 'P': return Paste(keys[at] == 'p', times, register);
            case 'u': Travel(times, false); return Verdict.Done;
            case Redo: Travel(times, true); return Verdict.Done;
            case '.': Repeat(count); return Verdict.Done;
            case 'J':
                if (!CanEdit()) return Verdict.Done;
                Grouped(() =>
                {
                    for (int join = 1; join < Math.Max(2, times) && _owner.Edit((before, _) => LineEditing.JoinLines(before, [new TextSelection(_editor.CaretOffset, _editor.CaretOffset)])); join++)
                    {
                    }
                });
                return Changed();
            case '~':
                if (lineEnd == caret) return Verdict.Invalid;
                if (!CanEdit()) return Verdict.Done;
                int swapped = Math.Min(lineEnd, caret + times);
                _owner.Edit((before, _) => LineEditing.ChangeCase(before, [new TextSelection(caret, swapped)], CaseChange.Swap));
                _owner.SetCaret(swapped);
                return Changed();
            case 'r':
                if (at + 1 >= keys.Length) return Verdict.Incomplete;
                if (keys[at + 1] >= Left || caret + times > lineEnd) return Verdict.Invalid;
                if (!CanEdit()) return Verdict.Done;
                bool split = keys[at + 1] == '\r';
                _editor.Document.Replace(caret, times, split ? NewLine(text) : new string(keys[at + 1], times));
                _owner.SetCaret(split ? caret + NewLine(text).Length : caret + times - 1);
                return Changed();
            case 'v' or 'V' or BlockKey:
                _anchor = _cursor = caret;
                StartVisual(keys[at]);
                ShowVisual();
                return Verdict.Done;
            case 'Z':
                if (keys[at + 1] is not ('Z' or 'Q')) return Verdict.Invalid;
                _owner.RequestClose(keys[at + 1] == 'Z');
                return Verdict.Done;
            default: return null;
        }
    }

    // Commands of visual mode; null when the keys are a movement or a command every mode has.
    private Verdict? Visual(string keys, int at, int count, char register)
    {
        string text = Text;
        int times = Math.Max(1, count);
        switch (keys[at])
        {
            case 'v' or 'V' or BlockKey:
                if (_mode == ModeOf(keys[at]))
                {
                    Escape();
                    return Verdict.Done;
                }
                StartVisual(keys[at]);
                ShowVisual();
                return Verdict.Done;
            case 'O' when _mode == Mode.VisualBlock:
                SwapBlockSides();
                ShowVisual();
                return Verdict.Done;
            case 'o' or 'O':
                (_anchor, _cursor) = (_cursor, _anchor);
                ShowVisual();
                return Verdict.Done;
            case 'i' or 'a':
                if (at + 1 >= keys.Length) return Verdict.Incomplete;
                if (VimText.Object(text, _cursor, keys[at + 1], keys[at] == 'a') is not { } target) return Verdict.Invalid;
                _anchor = target.Start;
                _cursor = Math.Max(target.Start, target.End - 1);
                if (target.Linewise) SetMode(Mode.VisualLine);
                ShowVisual();
                return Verdict.Done;
            case 'r' when at + 1 >= keys.Length: return Verdict.Incomplete;
        }
        if (_mode == Mode.VisualBlock && BlockCommand(keys, at, times, register) is { } block) return block;

        (string? name, bool lines) = keys[at] switch
        {
            'd' or 'x' => ("d", false),
            'D' or 'X' => ("d", true),
            'c' or 's' => ("c", false),
            'C' or 'S' or 'R' => ("c", true),
            'y' => ("y", false),
            'Y' => ("y", true),
            '>' or '<' => (keys[at].ToString(), true),
            '~' => ("g~", false),
            'u' => ("gu", false),
            'U' => ("gU", false),
            'J' or 'p' or 'P' or 'r' => (keys[at].ToString(), false),
            _ => (OperatorAt(keys, at), false),
        };
        if (name is null) return null;
        (int start, int end) = VisualRange();
        bool linewise = lines || _mode is Mode.VisualLine or Mode.VisualBlock;
        if (linewise) (start, end) = (VimText.LineStart(text, start), VimText.NextLine(text, Math.Max(start, end - 1)));
        _span = new Span(linewise, text.AsSpan(start, Math.Max(0, end - 1 - start)).Count('\n'), end - start);
        SetMode(Mode.Normal);
        _owner.Carets.Clear();
        _owner.SetCaret(start);
        switch (name)
        {
            case "J":
                if (!CanEdit()) return Verdict.Done;
                _owner.Edit((before, _) => LineEditing.JoinLines(before, [new TextSelection(start, end)]));
                _owner.SetCaret(start);
                return Changed();
            case "r":
                if (keys[at + 1] >= ' ' && keys[at + 1] < Left && CanEdit())
                {
                    _editor.Document.Replace(start, end - start, string.Concat(text.Substring(start, end - start).Select(c => c is '\r' or '\n' ? c : keys[at + 1])));
                    _owner.SetCaret(start);
                    return Changed();
                }
                return Verdict.Done;
            case "p" or "P": return PasteOver(start, end, linewise, times, register, name == "p");
            default: return Operate(name, start, end, linewise, register, times);
        }
    }

    // Commands normal and visual mode both have; null when the keys are none.
    private Verdict? Shared(string keys, int at, int count)
    {
        switch (keys[at])
        {
            case 'q' or '@': return Macro(keys, at, count);
            case 'm':
                if (at + 1 >= keys.Length) return Verdict.Incomplete;
                return SetMark(keys[at + 1], IsVisual ? _cursor : _editor.CaretOffset);
            case ':' or '/' or '?':
                _promptFrom = _mode;
                // A command of visual mode is about its lines.
                _prompt = keys[at] == ':' && IsVisual ? ":'<,'>" : keys[at].ToString();
                // The keys typed so far are the prompt now.
                _pending = string.Empty;
                SetMode(Mode.Prompt);
                return Verdict.Done;
            case 'K': _owner.RunCommand(EditorCommand.ShowHover); return Verdict.Done;
            case ScrollDown or ScrollUp:
                _editor.ScrollToVerticalOffset(_editor.VerticalOffset + (keys[at] == ScrollDown ? 1 : -1) * _editor.TextArea.TextView.DefaultLineHeight);
                _keepScroll = true;
                return Verdict.Done;
            case 'g':
                if (keys[at + 1] == 'v') return VisualAgain();
                if (keys[at + 1] is 'd' or 'D')
                {
                    _jump = MarkAt(_editor.CaretOffset);
                    _owner.RunCommand(EditorCommand.GoToDefinition);
                    // A definition in this script is selected to show it; Vim only goes there.
                    if (_shown is { } shown) _owner.SetCaret(shown.Start);
                    _shown = null;
                    return Verdict.Done;
                }
                if (keys[at + 1] != 'r') return null;
                if (at + 2 >= keys.Length) return Verdict.Incomplete;
                if (keys[at + 2] != 'r') return Verdict.Invalid;
                _owner.RunCommand(EditorCommand.ShowUsages);
                return Verdict.Done;
            case 'z':
                switch (keys[at + 1])
                {
                    case 'c': _owner.RunCommand(EditorCommand.Fold); break;
                    case 'o': _owner.RunCommand(EditorCommand.Unfold); break;
                    case 'a': if (!_owner.Folding.UnfoldAt(_editor.CaretOffset)) _owner.Folding.FoldAt(_editor.CaretOffset); break;
                    case 'M': _owner.RunCommand(EditorCommand.FoldAll); break;
                    case 'R': _owner.RunCommand(EditorCommand.UnfoldAll); break;
                    case 'z' or 't' or 'b' or '.' or '-' or '\r': ScrollCaretTo(keys[at + 1]); break;
                    default: return Verdict.Invalid;
                }
                return Verdict.Done;
            default: return null;
        }
    }

    // ---- movements ---------------------------------------------------------------------------------------------------------

    private Verdict ReadMotion(string keys, int at, int caret, int count, string? operation, out Motion motion)
    {
        string text = Text;
        int times = Math.Max(1, count);
        int lineStart = VimText.LineStart(text, caret);
        int lineEnd = VimText.LineEnd(text, caret);
        motion = default;
        switch (keys[at])
        {
            case 'h' or Left: motion = new Motion(Math.Max(lineStart, caret - times)); return Verdict.Done;
            case 'l' or ' ' or Right: motion = new Motion(Math.Min(operation is null && !IsVisual ? Math.Max(lineStart, lineEnd - 1) : lineEnd, caret + times)); return Verdict.Done;
            case 'j' or Down: return Vertical(text, caret, times, operation, out motion);
            case 'k' or Up: return Vertical(text, caret, -times, operation, out motion);
            case '+' or '\r' or '-':
                Verdict moved = Vertical(text, caret, keys[at] == '-' ? -times : times, operation, out motion);
                motion = motion with { Target = VimText.FirstNonBlank(text, motion.Target) };
                _keepColumn = false;
                return moved;
            case '_':
                motion = new Motion(VimText.FirstNonBlank(text, LineAfter(text, caret, times - 1)), Linewise: true);
                return Verdict.Done;
            case '0' or Home: motion = new Motion(lineStart); return Verdict.Done;
            case '^': motion = new Motion(VimText.FirstNonBlank(text, caret)); return Verdict.Done;
            case '$' or End:
                int last = LineAfter(text, caret, times - 1);
                int end = VimText.LineEnd(text, last);
                _column = int.MaxValue;
                _keepColumn = operation is null;
                // An empty line has no last character to take.
                motion = end > VimText.LineStart(text, last) ? new Motion(end - 1, Inclusive: true) : new Motion(end);
                return Verdict.Done;
            case 'w' or 'W' or 'b' or 'B' or 'e' or 'E':
                bool big = char.IsUpper(keys[at]);
                int word = caret;
                char kind = char.ToLowerInvariant(keys[at]);
                bool change = operation == "c" && kind == 'w' && caret < text.Length && !char.IsWhiteSpace(text[caret]);
                // cw changes to the end of the word and leaves the blanks after it.
                if (change) (kind, word) = ('e', caret - 1);
                for (int step = 0; step < times; step++) word = kind == 'w' ? VimText.NextWord(text, word, big) : kind == 'b' ? VimText.PreviousWord(text, word, big) : VimText.WordEnd(text, word, big);
                motion = new Motion(word, Inclusive: kind == 'e' && word < text.Length);
                return Verdict.Done;
            case 'G': motion = new Motion(FirstOfLine(text, count > 0 ? count : int.MaxValue), Linewise: true); return Verdict.Done;
            case '{' or '}':
                int paragraph = caret;
                for (int step = 0; step < times; step++) paragraph = VimText.Paragraph(text, paragraph, keys[at] == '}');
                motion = new Motion(paragraph);
                return Verdict.Done;
            case '\'' or '`':
                if (at + 1 >= keys.Length) return Verdict.Incomplete;
                if (MarkOffset(keys[at + 1]) is not { } mark)
                {
                    _owner.ShowMessage("There is no mark " + keys[at + 1] + ".");
                    return Verdict.Invalid;
                }
                motion = keys[at] == '`' ? new Motion(mark) : new Motion(VimText.FirstNonBlank(text, mark), Linewise: true);
                return Verdict.Done;
            case '%':
                // From the caret, or the first bracket after it in the line.
                int bracket = caret;
                while (bracket < lineEnd && text[bracket] is not ('(' or ')' or '[' or ']' or '{' or '}')) bracket++;
                if (bracket >= lineEnd || CodePairs.Partner(text, bracket) is not { } partner) return Verdict.Invalid;
                motion = new Motion(partner, Inclusive: true);
                return Verdict.Done;
            case 'f' or 'F' or 't' or 'T':
                if (at + 1 >= keys.Length) return Verdict.Incomplete;
                _lineFind = (keys[at], keys[at + 1]);
                return FindInLine(text, caret, keys[at], keys[at + 1], times, false, out motion);
            case ';' or ',':
                if (_lineFind is not { } find) return Verdict.Invalid;
                char direction = keys[at] == ';' ? find.Key : char.IsUpper(find.Key) ? char.ToLowerInvariant(find.Key) : char.ToUpperInvariant(find.Key);
                return FindInLine(text, caret, direction, find.Wanted, times, true, out motion);
            case 'n' or 'N':
                if (s_search is not { } search) return Verdict.Invalid;
                return SearchFrom(text, caret, search, keys[at] == 'n' ? search.Backwards : !search.Backwards, times, out motion);
            case '*' or '#':
                if (LineEditing.WordAt(text, caret) is not { } name) return Verdict.Invalid;
                SearchFor(new Search(text.Substring(name.Start, name.Length), true, keys[at] == '#'));
                return SearchFrom(text, name.Start, s_search!, keys[at] == '#', times, out motion);
            case HalfDown or HalfUp or PageDown or PageUp:
                int page = Math.Max(1, (int)(_editor.TextArea.TextView.Bounds.Height / _editor.TextArea.TextView.DefaultLineHeight));
                int lines = keys[at] is HalfDown or HalfUp ? Math.Max(1, page / 2) : Math.Max(1, page - 2) * times;
                Vertical(text, caret, keys[at] is HalfDown or PageDown ? lines : -lines, operation, out motion);
                if (operation is null) _editor.ScrollToVerticalOffset(_editor.VerticalOffset + (keys[at] is HalfDown or PageDown ? lines : -lines) * _editor.TextArea.TextView.DefaultLineHeight);
                return Verdict.Done;
            case 'H' or 'M' or 'L':
                motion = new Motion(FirstOfLine(text, ShownLine(keys[at], times)), Linewise: true);
                return Verdict.Done;
            case 'g':
                if (at + 1 >= keys.Length) return Verdict.Incomplete;
                switch (keys[at + 1])
                {
                    case 'g': motion = new Motion(FirstOfLine(text, times), Linewise: true); return Verdict.Done;
                    case '_': motion = new Motion(Math.Max(lineStart, lineStart + text[lineStart..lineEnd].TrimEnd().Length - 1), Inclusive: lineEnd > lineStart); return Verdict.Done;
                    case 'j' or 'k': return Vertical(text, caret, keys[at + 1] == 'j' ? times : -times, operation, out motion);
                    case 'e' or 'E':
                        int back = caret;
                        for (int step = 0; step < times; step++) back = VimText.PreviousWordEnd(text, back, keys[at + 1] == 'E');
                        motion = new Motion(back, Inclusive: true);
                        return Verdict.Done;
                    default: return Verdict.Invalid;
                }
            default: return Verdict.Invalid;
        }
    }

    // Lines up or down at the column the caret came from; a folded block is one line.
    private Verdict Vertical(string text, int caret, int lines, string? operation, out Motion motion)
    {
        TextDocument document = _editor.Document;
        DocumentLine from = document.GetLineByOffset(caret);
        if (caret != _columnAt) _column = ColumnOf(text, caret);
        _keepColumn = operation is null;
        int number = from.LineNumber;
        int direction = Math.Sign(lines);
        for (int step = 0; step < Math.Abs(lines); step++)
        {
            int next = operation is null ? _owner.Folding.ShownLine(number + direction, direction) : number + direction;
            if (next < 1 || next > document.LineCount) break;
            number = next;
        }
        DocumentLine line = document.GetLineByNumber(number);
        motion = new Motion(AtColumn(text, line, _column), Linewise: true);
        // An operator needs a line to go to; dj on the last line does nothing.
        return number == from.LineNumber && operation is not null ? Verdict.Invalid : Verdict.Done;
    }

    private static int LineAfter(string text, int offset, int lines)
    {
        for (; lines > 0 && VimText.NextLine(text, offset) < text.Length; lines--) offset = VimText.NextLine(text, offset);
        return offset;
    }

    private int FirstOfLine(string text, int number) => VimText.FirstNonBlank(text, _editor.Document.GetLineByNumber(Math.Clamp(number, 1, _editor.Document.LineCount)).Offset);

    private int ShownLine(char key, int times)
    {
        var view = _editor.TextArea.TextView;
        int first = view.GetDocumentLineByVisualTop(view.ScrollOffset.Y).LineNumber;
        int last = view.GetDocumentLineByVisualTop(view.ScrollOffset.Y + Math.Max(0, view.Bounds.Height - view.DefaultLineHeight)).LineNumber;
        return key switch
        {
            'H' => Math.Min(last, first + times - 1),
            'L' => Math.Max(first, last - times + 1),
            _ => (first + last) / 2,
        };
    }

    private static Verdict FindInLine(string text, int caret, char key, char wanted, int times, bool again, out Motion motion)
    {
        bool forward = key is 'f' or 't';
        bool till = key is 't' or 'T';
        int? found = VimText.FindInLine(text, caret, wanted, forward, till, times);
        // Again from beside the character it stopped at: to the one after that.
        if (again && till && found == caret) found = VimText.FindInLine(text, caret, wanted, forward, till, times + 1);
        motion = new Motion(found ?? caret, Inclusive: forward);
        return found is null ? Verdict.Invalid : Verdict.Done;
    }

    private Verdict SearchFrom(string text, int caret, Search search, bool backwards, int times, out Motion motion)
    {
        // As with "smartcase": capitals only count when the search has one.
        var options = new FindOptions { WholeWord = search.Whole, CaseSensitive = search.Whole || search.Query.Any(char.IsUpper) };
        int at = caret;
        for (int step = 0; step < times; step++)
        {
            TextRange? found = backwards ? TextSearch.FindPrevious(text, search.Query, Math.Min(text.Length, at + search.Query.Length - 1), options) : TextSearch.FindNext(text, search.Query, Math.Min(text.Length, at + 1), options);
            if (found is not { } match)
            {
                _owner.ShowMessage("Pattern not found: " + search.Query);
                motion = new Motion(caret);
                return Verdict.Invalid;
            }
            at = match.Start;
        }
        _owner.ShowMessage(string.Empty);
        motion = new Motion(at);
        return Verdict.Done;
    }

    private void ScrollCaretTo(char where)
    {
        var view = _editor.TextArea.TextView;
        double top = view.GetVisualTopByDocumentLine(_editor.TextArea.Caret.Line);
        double room = view.Bounds.Height - view.DefaultLineHeight;
        _editor.ScrollToVerticalOffset(Math.Max(0, where switch { 't' or '\r' => top, 'b' or '-' => top - room, _ => top - room / 2 }));
        _keepScroll = true;
    }

    // ---- changes -----------------------------------------------------------------------------------------------------------

    private bool CanEdit()
    {
        if (!_owner.IsReadOnly) return true;
        _failed = true;
        _owner.ShowMessage("The text cannot be changed.");
        return false;
    }

    private Verdict Changed()
    {
        _changed = true;
        return Verdict.Done;
    }

    private void Grouped(Action change)
    {
        UndoStack undo = _editor.Document.UndoStack;
        undo.StartUndoGroup();
        try
        {
            change();
        }
        finally
        {
            undo.EndUndoGroup();
        }
    }

    private Verdict Operate(string name, int start, int end, bool linewise, char register, int times)
    {
        string text = Text;
        TextDocument document = _editor.Document;
        if (name == "y")
        {
            Store(register, text[start..end], linewise, true);
            int caret = _editor.CaretOffset;
            // Whole lines keep the column; the caret only goes up to the first of them.
            if (!linewise) _owner.SetCaret(start);
            else if (caret < start || caret >= VimText.NextLine(text, start)) _owner.SetCaret(Math.Min(start + caret - VimText.LineStart(text, caret), VimText.LineEnd(text, start)));
            return Verdict.Done;
        }
        if (!CanEdit()) return Verdict.Done;
        // Whole lines as a selection that stops before the line end of the last one.
        TextSelection[] lines = [new TextSelection(start, Math.Max(start, linewise && end > start && text[end - 1] == '\n' ? end - 1 : end))];
        switch (name)
        {
            case "d":
                Store(register, text[start..end], linewise, false);
                if (linewise && end == text.Length && start > 0 && (end == start || text[end - 1] != '\n'))
                {
                    // The last line has no line end of its own: the one before it goes.
                    start = VimText.LineEnd(text, start - 1);
                }
                document.Remove(start, end - start);
                _owner.SetCaret(linewise ? VimText.FirstNonBlank(document.Text, start) : start);
                break;
            case "c":
                Store(register, text[start..end], linewise, false);
                if (linewise)
                {
                    end = VimText.LineEnd(text, Math.Max(start, end > start && text[end - 1] == '\n' ? end - 1 : end));
                    start = Math.Min(end, _editor.TextArea.IndentationStrategy is null ? start : VimText.FirstNonBlank(text, start));
                }
                if (end > start) document.Remove(start, end - start);
                return Insert(start, 1);
            case ">" or "<":
                Grouped(() =>
                {
                    for (int step = 0; step < times; step++)
                        _owner.Edit((before, _) => name == ">" ? LineEditing.Indent(before, lines = Whole(before), _owner.IndentUnit) : LineEditing.Outdent(before, lines = Whole(before), _editor.Options.IndentationSize));
                });
                _owner.SetCaret(VimText.FirstNonBlank(document.Text, start));
                break;
            case "gc":
                _owner.Edit((before, _) => LineEditing.CommentLines(before, lines, _owner.Mode == ScriptEditorMode.Configuration ? "#" : "//", CommentChange.Toggle));
                _owner.SetCaret(VimText.FirstNonBlank(document.Text, VimText.LineStart(document.Text, start)));
                break;
            default:
                _owner.Edit((before, _) => LineEditing.ChangeCase(before, [new TextSelection(start, end)], name == "gu" ? CaseChange.Lower : name == "gU" ? CaseChange.Upper : CaseChange.Swap));
                _owner.SetCaret(linewise ? VimText.FirstNonBlank(document.Text, start) : start);
                break;
        }
        return Changed();

        // The same lines after a step changed their length.
        TextSelection[] Whole(string before)
        {
            int count = text.AsSpan(start, lines[0].End - lines[0].Start).Count('\n');
            return [new TextSelection(start, VimText.LineEnd(before, LineAfter(before, start, count)))];
        }
    }

    private Verdict Insert(int offset, int times)
    {
        if (!CanEdit()) return Verdict.Done;
        _owner.SetCaret(offset);
        _insertStart = _editor.Document.CreateAnchor(_editor.CaretOffset);
        _insertStart.MovementType = AnchorMovementType.BeforeInsertion;
        _insertStart.SurviveDeletion = true;
        _insertCount = times;
        _insertReturn = null;
        _insertRecorded = _recording?.Count ?? 0;
        _insertCompleted = false;
        _insertLength = _editor.Document.TextLength;
        _pending = string.Empty;
        SetMode(Mode.Insert);
        return Changed();
    }

    private void LeaveInsert()
    {
        TextDocument document = _editor.Document;
        int caret = _editor.CaretOffset;
        int start = _insertStart?.Offset ?? caret;
        int carets = _owner.Carets.Count + 1;
        // Only what was typed in one go is known: when the caret was moved elsewhere there is nothing to repeat.
        string inserted = caret > start && (long)(caret - start) * carets == document.TextLength - _insertLength ? document.GetText(start, caret - start) : string.Empty;
        if (_insertCount > 1 && carets == 1 && inserted.Length > 0 && !_owner.IsReadOnly)
        {
            string more = string.Concat(Enumerable.Repeat(inserted, Math.Min(_insertCount - 1, Math.Max(1, 1_000_000 / inserted.Length))));
            document.Insert(caret, more);
            caret += more.Length;
        }
        if (!_repeating && _last is not null) _last = _last with { Inserted = inserted };
        RecordInserted(inserted);
        Print after = Print.Of(document.Text);
        if (after != _before)
        {
            _sessions.Add((_before, after));
            if (_sessions.Count > MaximumSessions) _sessions.RemoveAt(0);
        }
        _insertStart = null;
        _owner.Carets.Clear();
        _editor.TextArea.ClearSelection();
        // After typing beside a block the caret is where the block began.
        _editor.CaretOffset = _insertReturn is { } back ? Math.Min(back, document.TextLength) : caret > document.GetLineByOffset(caret).Offset ? caret - 1 : caret;
        SetMode(Mode.Normal);
    }

    private void DeleteWordBefore()
    {
        if (!CanEdit()) return;
        string text = Text;
        using (_editor.Document.RunUpdate())
        {
            // From the last caret to the first, so that the offsets before it stay right; the carets move with the text.
            foreach (int caret in _owner.Carets.All().Select(selection => selection.Caret).Distinct().OrderDescending())
            {
                int start = caret == VimText.LineStart(text, caret) ? Math.Max(0, caret == 0 ? 0 : VimText.LineEnd(text, caret - 1)) : Math.Max(VimText.LineStart(text, caret), VimText.PreviousWord(text, caret, false));
                if (caret > start) _editor.Document.Remove(start, caret - start);
            }
        }
    }

    // Writes at every caret, as typing does, but without what typing sets off (a list of suggestions, a closing bracket).
    private void Write(string text)
    {
        if (!_owner.Carets.Replace(text, 0)) _editor.Document.Insert(_editor.CaretOffset, text);
    }

    private void Repeat(int count)
    {
        if (_last is not { } last || !CanEdit()) return;
        string keys = last.Keys;
        if (count > 0)
        {
            int at = 0;
            Number(keys, ref at);
            keys = count + keys[at..];
        }
        _repeating = true;
        try
        {
            Grouped(() =>
            {
                if (last.Span is { } span)
                {
                    string text = Text;
                    _anchor = _editor.CaretOffset;
                    if (span.Block > 0) RepeatBlock(text, span);
                    else _cursor = span.Linewise ? LineAfter(text, _anchor, span.Lines) : Math.Min(text.Length, _anchor + Math.Max(0, span.Length - 1));
                    _mode = span.Block > 0 ? Mode.VisualBlock : span.Linewise ? Mode.VisualLine : Mode.Visual;
                }
                Execute(keys);
                if (_mode != Mode.Insert) return;
                if (last.Inserted.Length > 0) Write(last.Inserted);
                LeaveInsert();
            });
        }
        finally
        {
            _repeating = false;
            _changed = false;
        }
    }

    // Undoes or redoes; what was typed in one stay in insert mode goes in one step, although the editor keeps every character.
    private void Travel(int times, bool forward)
    {
        if (!CanEdit()) return;
        UndoStack undo = _editor.Document.UndoStack;
        bool Can() => forward ? undo.CanRedo : undo.CanUndo;
        void Step(bool ahead)
        {
            if (ahead) _editor.Redo();
            else _editor.Undo();
        }
        for (int time = 0; time < times && Can(); time++)
        {
            Print now = Print.Of(Text);
            int session = _sessions.FindLastIndex(item => (forward ? item.Before : item.After) == now);
            Step(forward);
            if (session < 0) continue;
            Print goal = forward ? _sessions[session].After : _sessions[session].Before;
            int steps = 1;
            while (Print.Of(Text) != goal && Can())
            {
                Step(forward);
                steps++;
            }
            if (Print.Of(Text) == goal) continue;
            // The other end is not in the history (it was undone in insert mode and typed anew): only one step then.
            for (; steps > 1; steps--) Step(!forward);
        }
        _editor.TextArea.ClearSelection();
    }

    // ---- registers ---------------------------------------------------------------------------------------------------------

    private void Store(char register, string text, bool linewise, bool yank)
    {
        if (linewise && !text.EndsWith('\n')) text += NewLine(Text);
        Store(register, new Register(text, linewise), yank);
    }

    private void Store(char register, Register stored, bool yank)
    {
        if (register == '_') return;
        s_registers['"'] = stored;
        if (register is '+' or '*') UiSafe.Fire(() => ClipboardHelper.SetTextAsync(_owner, stored.Text), "vim clipboard");
        else if (register is not ('\0' or '"')) s_registers[char.ToLowerInvariant(register)] = stored;
        else if (yank) s_registers['0'] = stored;
    }

    // Gives a register to an action: at once, or for the clipboard when it was read, if the text is still the same then.
    private Verdict WithRegister(char register, Action<Register> use)
    {
        if (!CanEdit()) return Verdict.Done;
        if (register is '+' or '*')
        {
            ITextSourceVersion version = _editor.Document.Version;
            UiSafe.Fire(async () =>
            {
                string? text = await ClipboardHelper.GetTextAsync(_owner).ConfigureAwait(true);
                if (string.IsNullOrEmpty(text) || _owner.IsReadOnly || _mode != Mode.Normal || !ReferenceEquals(version, _editor.Document.Version)) return;
                use(new Register(text, text.EndsWith('\n')));
                Clamp();
                _editor.TextArea.Caret.BringCaretToView();
            }, "vim paste");
            return Changed();
        }
        if (!s_registers.TryGetValue(register == '\0' ? '"' : char.ToLowerInvariant(register), out Register? stored)) return Verdict.Invalid;
        use(stored);
        return Changed();
    }

    private Verdict Paste(bool after, int times, char register) => WithRegister(register, stored =>
    {
        if (stored.Rows is not null)
        {
            PutBlock(stored, _editor.CaretOffset, after, times);
            return;
        }
        string text = Text;
        int caret = _editor.CaretOffset;
        string pasted = string.Concat(Enumerable.Repeat(stored.Text, Math.Min(times, Math.Max(1, 10_000_000 / Math.Max(1, stored.Text.Length)))));
        if (!stored.Linewise)
        {
            int at = after ? Math.Min(VimText.LineEnd(text, caret), caret + 1) : caret;
            _editor.Document.Insert(at, pasted);
            _owner.SetCaret(pasted.Contains('\n') ? at : at + pasted.Length - 1);
            return;
        }
        int line = after ? VimText.NextLine(text, caret) : VimText.LineStart(text, caret);
        if (after && line == text.Length && (text.Length == 0 || text[^1] != '\n' || caret == text.Length))
        {
            // After a last line without a line end, which gets one instead of the pasted lines.
            string newLine = NewLine(text);
            _editor.Document.Insert(line, newLine + pasted.TrimEnd('\n').TrimEnd('\r'));
            line += newLine.Length;
        }
        else _editor.Document.Insert(line, pasted);
        _owner.SetCaret(VimText.FirstNonBlank(Text, line));
    });

    private Verdict PasteOver(int start, int end, bool linewise, int times, char register, bool keep) => WithRegister(register, stored =>
    {
        string text = Text;
        string newLine = NewLine(text);
        if (stored.Rows is not null && !linewise)
        {
            if (keep) Store('\0', text[start..end], false, false);
            _editor.Document.Remove(start, end - start);
            PutBlock(stored, start, false, times);
            return;
        }
        string pasted = string.Concat(Enumerable.Repeat(stored.Text, Math.Min(times, 1000)));
        if (linewise && !stored.Linewise) pasted += newLine;
        if (!linewise && stored.Linewise) pasted = newLine + pasted;
        // The last line of the text had no line end and gets none.
        if (linewise && end == text.Length && (end == start || text[end - 1] != '\n')) pasted = pasted.TrimEnd('\n').TrimEnd('\r');
        if (keep) Store('\0', text[start..end], linewise, false);
        _editor.Document.Replace(start, end - start, pasted);
        _owner.SetCaret(linewise || stored.Linewise || pasted.Contains('\n') ? start : Math.Max(start, start + pasted.Length - 1));
    });

    private static string NewLine(string text) => text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

    private readonly record struct Motion(int Target, bool Linewise = false, bool Inclusive = false);

    // Rows are those of a block, which is this many columns wide.
    private sealed record Register(string Text, bool Linewise, string[]? Rows = null, int Width = 0);

    private sealed record Search(string Query, bool Whole, bool Backwards);

    // What visual mode covered, to do the same again from another place; a block has its number of columns.
    private readonly record struct Span(bool Linewise, int Lines, int Length, int Block = 0);

    private sealed record Change(string Keys, Span? Span, string Inserted);

    // Tells texts apart without keeping them.
    private readonly record struct Print(int Length, int Hash)
    {
        public static Print Of(string text) => new(text.Length, string.GetHashCode(text, StringComparison.Ordinal));
    }
}
