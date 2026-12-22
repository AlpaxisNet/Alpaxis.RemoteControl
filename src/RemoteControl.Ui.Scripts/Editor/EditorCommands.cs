namespace RemoteControl.Ui.Scripts;

/// <summary>A command as the profile window lists it.</summary>
/// <param name="Command">The command.</param>
/// <param name="Group">The heading it is under.</param>
/// <param name="Title">What it does, in the user's words.</param>
internal sealed record EditorCommandInfo(EditorCommand Command, string Group, string Title);

/// <summary>The commands of the script editor in the order the profile window lists them.</summary>
internal static class EditorCommands
{
    /// <summary>Every command, those of a group together.</summary>
    public static IReadOnlyList<EditorCommandInfo> All { get; } =
    [
        new(EditorCommand.MoveLinesUp, "Lines", "Move lines up"),
        new(EditorCommand.MoveLinesDown, "Lines", "Move lines down"),
        new(EditorCommand.CopyLinesUp, "Lines", "Copy lines up"),
        new(EditorCommand.CopyLinesDown, "Lines", "Copy lines down"),
        new(EditorCommand.Duplicate, "Lines", "Duplicate the selection or the line"),
        new(EditorCommand.DeleteLines, "Lines", "Delete lines"),
        new(EditorCommand.InsertLineBelow, "Lines", "New line below"),
        new(EditorCommand.InsertLineAbove, "Lines", "New line above"),
        new(EditorCommand.JoinLines, "Lines", "Join lines"),
        new(EditorCommand.IndentLines, "Lines", "Indent lines"),
        new(EditorCommand.OutdentLines, "Lines", "Outdent lines"),
        new(EditorCommand.DeleteToLineEnd, "Lines", "Delete to the end of the line"),
        new(EditorCommand.DeleteToLineStart, "Lines", "Delete to the start of the line"),
        new(EditorCommand.ToggleLineComment, "Comments and case", "Line comment on or off"),
        new(EditorCommand.AddLineComment, "Comments and case", "Add line comment"),
        new(EditorCommand.RemoveLineComment, "Comments and case", "Remove line comment"),
        new(EditorCommand.ToggleBlockComment, "Comments and case", "Block comment on or off"),
        new(EditorCommand.UpperCase, "Comments and case", "Upper case"),
        new(EditorCommand.LowerCase, "Comments and case", "Lower case"),
        new(EditorCommand.ToggleCase, "Comments and case", "Switch between upper and lower case"),
        new(EditorCommand.SelectLines, "Selection and carets", "Select lines"),
        new(EditorCommand.SelectNextOccurrence, "Selection and carets", "Select the next occurrence"),
        new(EditorCommand.DropLastOccurrence, "Selection and carets", "Let go of the last occurrence"),
        new(EditorCommand.SelectAllOccurrences, "Selection and carets", "Select every occurrence"),
        new(EditorCommand.AddCaretAbove, "Selection and carets", "Add a caret above"),
        new(EditorCommand.AddCaretBelow, "Selection and carets", "Add a caret below"),
        new(EditorCommand.SplitIntoLines, "Selection and carets", "Split the selection into lines"),
        new(EditorCommand.CaretsAtLineEnds, "Selection and carets", "A caret at the end of every selected line"),
        new(EditorCommand.ExpandSelection, "Selection and carets", "Grow the selection"),
        new(EditorCommand.ShrinkSelection, "Selection and carets", "Shrink the selection"),
        new(EditorCommand.Find, "Find and go to", "Find"),
        new(EditorCommand.Replace, "Find and go to", "Replace"),
        new(EditorCommand.FindNext, "Find and go to", "Find next"),
        new(EditorCommand.FindPrevious, "Find and go to", "Find previous"),
        new(EditorCommand.GoToLine, "Find and go to", "Go to line"),
        new(EditorCommand.GoToBracket, "Find and go to", "Go to the matching bracket"),
        new(EditorCommand.PreviousFunction, "Find and go to", "Previous function"),
        new(EditorCommand.NextFunction, "Find and go to", "Next function"),
        new(EditorCommand.GoToDefinition, "Find and go to", "Go to the definition"),
        new(EditorCommand.ShowUsages, "Find and go to", "Show where it is used"),
        new(EditorCommand.Fold, "Folding", "Fold the block"),
        new(EditorCommand.Unfold, "Folding", "Unfold the block"),
        new(EditorCommand.FoldAll, "Folding", "Fold everything"),
        new(EditorCommand.UnfoldAll, "Folding", "Unfold everything"),
        new(EditorCommand.Undo, "Script", "Undo"),
        new(EditorCommand.Redo, "Script", "Redo"),
        new(EditorCommand.ShowCompletion, "Script", "Show the completion list"),
        new(EditorCommand.ShowHover, "Script", "Show the documentation of the name"),
        new(EditorCommand.Format, "Script", "Format the script"),
        new(EditorCommand.Save, "Script", "Save (send to the server)"),
        new(EditorCommand.Close, "Script", "Close the window"),
    ];

    private static readonly Dictionary<string, EditorCommand> s_byName = All.ToDictionary(info => info.Command.ToString(), info => info.Command, StringComparer.Ordinal);
    private static readonly Dictionary<EditorCommand, string> s_titles = All.ToDictionary(info => info.Command, info => info.Title);

    /// <summary>The command with a name, as profiles hold it.</summary>
    /// <param name="name">The name of the <see cref="EditorCommand"/>.</param>
    /// <returns>The command, or null.</returns>
    public static EditorCommand? Find(string name) => s_byName.TryGetValue(name, out EditorCommand command) ? command : null;

    /// <summary>What a command does.</summary>
    /// <param name="command">The command.</param>
    /// <returns>The title.</returns>
    public static string Title(EditorCommand command) => s_titles[command];
}
