using Avalonia.Input;
using RemoteControl.Core;

namespace RemoteControl.Ui.Scripts;

/// <summary>What a key of a <see cref="Keymap"/> does in the script editor. The profiles of the user hold these names: a name stays as it is.</summary>
internal enum EditorCommand
{
    MoveLinesUp,
    MoveLinesDown,
    CopyLinesUp,
    CopyLinesDown,
    Duplicate,
    DeleteLines,
    InsertLineBelow,
    InsertLineAbove,
    JoinLines,
    IndentLines,
    OutdentLines,
    ToggleLineComment,
    AddLineComment,
    RemoveLineComment,
    ToggleBlockComment,
    UpperCase,
    LowerCase,
    ToggleCase,
    DeleteToLineEnd,
    DeleteToLineStart,
    Redo,
    Format,
    SelectLines,
    SelectNextOccurrence,
    DropLastOccurrence,
    SelectAllOccurrences,
    AddCaretAbove,
    AddCaretBelow,
    SplitIntoLines,
    CaretsAtLineEnds,
    ExpandSelection,
    ShrinkSelection,
    GoToBracket,
    PreviousFunction,
    NextFunction,
    GoToLine,
    GoToDefinition,
    ShowUsages,
    ShowHover,
    Find,
    Replace,
    FindNext,
    FindPrevious,
    Fold,
    Unfold,
    FoldAll,
    UnfoldAll,
    Undo,
    ShowCompletion,
    Save,
    Close,
}

/// <summary>One press of a key with its modifiers.</summary>
/// <param name="Modifiers">Ctrl, Shift and Alt.</param>
/// <param name="Name">The key: a letter or digit, one of <c>/ [ ] \ + -</c>, or the name of a key such as <c>Up</c>.</param>
internal readonly record struct KeyStroke(KeyModifiers Modifiers, string Name)
{
    /// <summary>Reads a stroke written as <c>Ctrl+Shift+K</c>.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The stroke.</returns>
    public static KeyStroke Parse(string text)
    {
        KeyModifiers modifiers = KeyModifiers.None;
        while (true)
        {
            if (Take("Ctrl+")) modifiers |= KeyModifiers.Control;
            else if (Take("Shift+")) modifiers |= KeyModifiers.Shift;
            else if (Take("Alt+")) modifiers |= KeyModifiers.Alt;
            else return new KeyStroke(modifiers, text);
        }

        bool Take(string prefix)
        {
            if (!text.StartsWith(prefix, StringComparison.Ordinal)) return false;
            text = text[prefix.Length..];
            return true;
        }
    }

    /// <summary>The stroke of a key event, or null for a modifier alone.</summary>
    /// <param name="e">The event.</param>
    /// <returns>The stroke.</returns>
    public static KeyStroke? From(KeyEventArgs e)
    {
        if (e.Key is Key.None or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.CapsLock or Key.NumLock) return null;
        return new KeyStroke(e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Alt), NameOf(e.Key, e.KeySymbol));
    }

    /// <summary>
    /// Whether the stroke can be given to a command: with Ctrl or Alt, a function key, or Shift with a key that types nothing of its own.
    /// Any other key writes, moves the caret or belongs to the lists and bars of the editor.
    /// </summary>
    public bool CanBind => (Modifiers & (KeyModifiers.Control | KeyModifiers.Alt)) != 0
        ? this != new KeyStroke(KeyModifiers.Alt, "F4")
        : Name.Length is 2 or 3 && Name[0] == 'F' && Name.AsSpan(1).IndexOfAnyExceptInRange('0', '9') < 0 || Modifiers == KeyModifiers.Shift && Name is "Enter" or "Delete" or "Insert" or "Backspace";

    /// <inheritdoc />
    public override string ToString() => (Modifiers.HasFlag(KeyModifiers.Control) ? "Ctrl+" : string.Empty) + (Modifiers.HasFlag(KeyModifiers.Shift) ? "Shift+" : string.Empty)
        + (Modifiers.HasFlag(KeyModifiers.Alt) ? "Alt+" : string.Empty) + Name;

    // The punctuation keys sit elsewhere on every keyboard layout, so what the key types counts when the system tells it. The slash
    // of the Brazilian layout is a key of its own (AbntC1), and the key that is the slash of the US layout counts as one too, as in
    // VS Code.
    private static string NameOf(Key key, string? symbol) => symbol switch
    {
        "/" or "?" => "/",
        "[" or "{" => "[",
        "]" or "}" => "]",
        "\\" or "|" => "\\",
        _ => key switch
        {
            Key.OemQuestion or Key.AbntC1 or Key.Divide => "/",
            Key.OemOpenBrackets => "[",
            Key.OemCloseBrackets => "]",
            Key.OemPipe or Key.OemBackslash => "\\",
            Key.OemPlus or Key.Add => "+",
            Key.OemMinus or Key.Subtract => "-",
            >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
            >= Key.NumPad0 and <= Key.NumPad9 => ((char)('0' + (key - Key.NumPad0))).ToString(),
            Key.Enter => "Enter",
            Key.Back => "Backspace",
            Key.PageUp => "PageUp",
            Key.PageDown => "PageDown",
            Key.OemComma => ",",
            Key.OemPeriod => ".",
            Key.OemSemicolon => ";",
            Key.OemQuotes => "'",
            Key.OemTilde => "`",
            _ => key.ToString(),
        },
    };
}

/// <summary>
/// The keys of another code editor for the script editor (option <c>scriptkeymap</c>, used while <c>scriptkeybinds</c> is on). A keymap
/// only adds to the keys the editor always has, and wins over them where both use the same key. A binding is one stroke, or two pressed
/// one after the other (<c>Ctrl+K Ctrl+C</c>).
/// </summary>
internal sealed class Keymap
{
    /// <summary>The id of the Neovim keymap, which has modes instead of bindings (<see cref="VimMode"/>).</summary>
    internal const string Neovim = "nvim";

    private static (string Value, string Name, Keymap? Map) s_profile = (string.Empty, string.Empty, null);

    private readonly Dictionary<KeyStroke, EditorCommand> _single = [];
    private readonly Dictionary<KeyStroke, Dictionary<KeyStroke, EditorCommand>> _chords = [];

    private Keymap(string id, params (string Keys, EditorCommand Command)[] bindings) : this(id, id == Neovim, bindings)
    {
    }

    private Keymap(string id, bool hasModes, IReadOnlyCollection<(string Keys, EditorCommand Command)> bindings)
    {
        Id = id;
        HasModes = hasModes;
        foreach ((string keys, EditorCommand command) in bindings)
        {
            string[] strokes = keys.Split(' ');
            KeyStroke first = KeyStroke.Parse(strokes[0]);
            if (strokes.Length == 1)
            {
                _single.Add(first, command);
                continue;
            }
            if (!_chords.TryGetValue(first, out Dictionary<KeyStroke, EditorCommand>? seconds)) _chords.Add(first, seconds = []);
            seconds.Add(KeyStroke.Parse(strokes[1]), command);
        }
        if (_chords.Keys.FirstOrDefault(_single.ContainsKey) is { Name: not null } both) throw new InvalidOperationException(both + " is a binding and the start of others.");
    }

    /// <summary>The keymaps by their id.</summary>
    public static IReadOnlyDictionary<string, Keymap> All { get; } = new[] { VsCode(), JetBrains(), Sublime(), new Keymap(Neovim) }.ToDictionary(map => map.Id, StringComparer.Ordinal);

    /// <summary>The id, as the option <c>scriptkeymap</c> holds it.</summary>
    public string Id { get; }

    /// <summary>Whether keys that no binding uses go to the modes of Neovim (<see cref="VimMode"/>).</summary>
    public bool HasModes { get; }

    /// <summary>The keymap the options choose: a built-in one or a profile of the user; null when they are off or choose one that is not there.</summary>
    /// <param name="options">The options.</param>
    /// <returns>The keymap; the same object as long as the options that make it are the same.</returns>
    public static Keymap? For(RcOptions options)
    {
        if (!options.ScriptKeybinds) return null;
        if (All.TryGetValue(options.ScriptKeymap, out Keymap? map)) return map;
        if (s_profile.Value == options.ScriptKeyProfiles && s_profile.Name == options.ScriptKeymap) return s_profile.Map;
        Keymap? made = KeybindProfiles.Chosen(options) is { } profile ? FromProfile(profile) : null;
        s_profile = (options.ScriptKeyProfiles, options.ScriptKeymap, made);
        return made;
    }

    /// <summary>The keys of a profile: those it inherits with what the user changed.</summary>
    /// <param name="profile">The profile.</param>
    /// <returns>The keymap.</returns>
    public static Keymap FromProfile(KeybindProfile profile)
    {
        Keymap? inherited = All.GetValueOrDefault(profile.Base);
        List<(string Keys, EditorCommand Command)> bindings = inherited?.Bindings.ToList() ?? [];
        foreach ((string written, string name) in profile.Keys)
        {
            // A profile may come from a later version, or be edited by hand: what is not known changes nothing.
            if (ProfileEditing.Normalize(written) is not { } keys) continue;
            if (name.Length == 0) bindings.RemoveAll(binding => binding.Keys == keys);
            else if (EditorCommands.Find(name) is { } command)
            {
                bindings.RemoveAll(binding => ProfileEditing.Collide(binding.Keys, keys));
                bindings.Add((keys, command));
            }
        }
        return new Keymap(profile.OptionValue, inherited?.HasModes ?? false, bindings);
    }

    /// <summary>The bindings, as the profile window shows them.</summary>
    internal IEnumerable<(string Keys, EditorCommand Command)> Bindings =>
        _single.Select(item => (item.Key.ToString(), item.Value)).Concat(_chords.SelectMany(first => first.Value.Select(second => (first.Key + " " + second.Key, second.Value))));

    /// <summary>The command of one stroke.</summary>
    /// <param name="stroke">The stroke.</param>
    /// <returns>The command, or null.</returns>
    public EditorCommand? Find(KeyStroke stroke) => _single.TryGetValue(stroke, out EditorCommand command) ? command : null;

    /// <summary>The command of two strokes.</summary>
    /// <param name="first">The first.</param>
    /// <param name="second">The second.</param>
    /// <returns>The command, or null.</returns>
    public EditorCommand? Find(KeyStroke first, KeyStroke second) => _chords.TryGetValue(first, out Dictionary<KeyStroke, EditorCommand>? seconds) && seconds.TryGetValue(second, out EditorCommand command) ? command : null;

    /// <summary>Whether a stroke is the first of two.</summary>
    /// <param name="stroke">The stroke.</param>
    /// <returns>Whether another has to follow.</returns>
    public bool StartsChord(KeyStroke stroke) => _chords.ContainsKey(stroke);

    private static Keymap VsCode() => new("vscode",
        ("Alt+Up", EditorCommand.MoveLinesUp),
        ("Alt+Down", EditorCommand.MoveLinesDown),
        ("Shift+Alt+Up", EditorCommand.CopyLinesUp),
        ("Shift+Alt+Down", EditorCommand.CopyLinesDown),
        ("Ctrl+Shift+K", EditorCommand.DeleteLines),
        ("Ctrl+Enter", EditorCommand.InsertLineBelow),
        ("Ctrl+Shift+Enter", EditorCommand.InsertLineAbove),
        ("Ctrl+]", EditorCommand.IndentLines),
        ("Ctrl+[", EditorCommand.OutdentLines),
        ("Ctrl+/", EditorCommand.ToggleLineComment),
        ("Ctrl+K Ctrl+C", EditorCommand.AddLineComment),
        ("Ctrl+K Ctrl+U", EditorCommand.RemoveLineComment),
        ("Shift+Alt+A", EditorCommand.ToggleBlockComment),
        ("Ctrl+Shift+Z", EditorCommand.Redo),
        ("Shift+Alt+F", EditorCommand.Format),
        ("Ctrl+L", EditorCommand.SelectLines),
        ("Ctrl+D", EditorCommand.SelectNextOccurrence),
        ("Ctrl+Shift+L", EditorCommand.SelectAllOccurrences),
        ("Ctrl+F2", EditorCommand.SelectAllOccurrences),
        ("Ctrl+Alt+Up", EditorCommand.AddCaretAbove),
        ("Ctrl+Alt+Down", EditorCommand.AddCaretBelow),
        ("Shift+Alt+I", EditorCommand.CaretsAtLineEnds),
        ("Shift+Alt+Right", EditorCommand.ExpandSelection),
        ("Shift+Alt+Left", EditorCommand.ShrinkSelection),
        ("Ctrl+Shift+\\", EditorCommand.GoToBracket),
        ("Ctrl+G", EditorCommand.GoToLine),
        ("F12", EditorCommand.GoToDefinition),
        ("Shift+F12", EditorCommand.ShowUsages),
        ("Ctrl+K Ctrl+I", EditorCommand.ShowHover),
        ("Ctrl+F", EditorCommand.Find),
        ("Ctrl+H", EditorCommand.Replace),
        ("F3", EditorCommand.FindNext),
        ("Shift+F3", EditorCommand.FindPrevious),
        ("Ctrl+Shift+[", EditorCommand.Fold),
        ("Ctrl+Shift+]", EditorCommand.Unfold),
        ("Ctrl+K Ctrl+0", EditorCommand.FoldAll),
        ("Ctrl+K Ctrl+J", EditorCommand.UnfoldAll));

    private static Keymap JetBrains() => new("jetbrains",
        ("Shift+Alt+Up", EditorCommand.MoveLinesUp),
        ("Shift+Alt+Down", EditorCommand.MoveLinesDown),
        ("Ctrl+Shift+Up", EditorCommand.MoveLinesUp),
        ("Ctrl+Shift+Down", EditorCommand.MoveLinesDown),
        ("Ctrl+D", EditorCommand.Duplicate),
        ("Ctrl+Y", EditorCommand.DeleteLines),
        ("Shift+Enter", EditorCommand.InsertLineBelow),
        ("Ctrl+Alt+Enter", EditorCommand.InsertLineAbove),
        ("Ctrl+Shift+J", EditorCommand.JoinLines),
        ("Ctrl+/", EditorCommand.ToggleLineComment),
        ("Ctrl+Shift+/", EditorCommand.ToggleBlockComment),
        ("Ctrl+Shift+U", EditorCommand.ToggleCase),
        ("Ctrl+Shift+Z", EditorCommand.Redo),
        ("Ctrl+Alt+L", EditorCommand.Format),
        ("Ctrl+W", EditorCommand.ExpandSelection),
        ("Ctrl+Shift+W", EditorCommand.ShrinkSelection),
        ("Alt+J", EditorCommand.SelectNextOccurrence),
        ("Shift+Alt+J", EditorCommand.DropLastOccurrence),
        ("Ctrl+Shift+Alt+J", EditorCommand.SelectAllOccurrences),
        ("Shift+Alt+G", EditorCommand.CaretsAtLineEnds),
        ("Ctrl+Shift+M", EditorCommand.GoToBracket),
        ("Alt+Up", EditorCommand.PreviousFunction),
        ("Alt+Down", EditorCommand.NextFunction),
        ("Ctrl+G", EditorCommand.GoToLine),
        ("Ctrl+B", EditorCommand.GoToDefinition),
        ("Alt+F7", EditorCommand.ShowUsages),
        ("Ctrl+Alt+F7", EditorCommand.ShowUsages),
        ("Ctrl+Q", EditorCommand.ShowHover),
        ("Ctrl+F", EditorCommand.Find),
        ("Ctrl+R", EditorCommand.Replace),
        ("F3", EditorCommand.FindNext),
        ("Ctrl+L", EditorCommand.FindNext),
        ("Shift+F3", EditorCommand.FindPrevious),
        ("Ctrl+Shift+L", EditorCommand.FindPrevious),
        ("Ctrl+-", EditorCommand.Fold),
        ("Ctrl++", EditorCommand.Unfold),
        ("Ctrl+Shift+-", EditorCommand.FoldAll),
        ("Ctrl+Shift++", EditorCommand.UnfoldAll));

    private static Keymap Sublime() => new("sublime",
        ("Ctrl+Shift+Up", EditorCommand.MoveLinesUp),
        ("Ctrl+Shift+Down", EditorCommand.MoveLinesDown),
        ("Ctrl+Shift+D", EditorCommand.Duplicate),
        ("Ctrl+Shift+K", EditorCommand.DeleteLines),
        ("Ctrl+Enter", EditorCommand.InsertLineBelow),
        ("Ctrl+Shift+Enter", EditorCommand.InsertLineAbove),
        ("Ctrl+J", EditorCommand.JoinLines),
        ("Ctrl+]", EditorCommand.IndentLines),
        ("Ctrl+[", EditorCommand.OutdentLines),
        ("Ctrl+/", EditorCommand.ToggleLineComment),
        ("Ctrl+Shift+/", EditorCommand.ToggleBlockComment),
        ("Ctrl+K Ctrl+U", EditorCommand.UpperCase),
        ("Ctrl+K Ctrl+L", EditorCommand.LowerCase),
        ("Ctrl+K Ctrl+K", EditorCommand.DeleteToLineEnd),
        ("Ctrl+K Ctrl+Backspace", EditorCommand.DeleteToLineStart),
        ("Ctrl+Shift+Z", EditorCommand.Redo),
        ("Ctrl+L", EditorCommand.SelectLines),
        ("Ctrl+D", EditorCommand.SelectNextOccurrence),
        ("Alt+F3", EditorCommand.SelectAllOccurrences),
        ("Ctrl+Alt+Up", EditorCommand.AddCaretAbove),
        ("Ctrl+Alt+Down", EditorCommand.AddCaretBelow),
        ("Ctrl+Shift+L", EditorCommand.SplitIntoLines),
        ("Ctrl+Shift+A", EditorCommand.ExpandSelection),
        ("Ctrl+Shift+Space", EditorCommand.ExpandSelection),
        ("Ctrl+M", EditorCommand.GoToBracket),
        ("Ctrl+G", EditorCommand.GoToLine),
        ("F12", EditorCommand.GoToDefinition),
        ("Shift+F12", EditorCommand.ShowUsages),
        ("Ctrl+F", EditorCommand.Find),
        ("Ctrl+H", EditorCommand.Replace),
        ("F3", EditorCommand.FindNext),
        ("Shift+F3", EditorCommand.FindPrevious),
        ("Ctrl+Shift+[", EditorCommand.Fold),
        ("Ctrl+Shift+]", EditorCommand.Unfold),
        ("Ctrl+K Ctrl+1", EditorCommand.FoldAll),
        ("Ctrl+K Ctrl+J", EditorCommand.UnfoldAll));
}
