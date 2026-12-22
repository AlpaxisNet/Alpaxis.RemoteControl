using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Folding;
using AvaloniaEdit.Rendering;
using RemoteControl.Scripting;
using RemoteControl.Ui.Common;

namespace RemoteControl.Ui.Scripts;

/// <summary>
/// The code folding of a script editor: it reads the blocks of the script (<see cref="Gs2Folding"/>), gives them to AvaloniaEdit's
/// <see cref="FoldingManager"/> and colours its margin with the syntax theme. A folded block keeps its first and last character
/// (<c>{...}</c>, <c>/*...*/</c>), and what it hides is hidden by the text view, never removed from the text. Used on the UI thread.
/// </summary>
internal sealed class FoldingController
{
    /// <summary>What a folded block shows between its first and last character.</summary>
    internal const string Placeholder = "...";

    private TextEditor? _editor;
    private FoldingManager? _manager;
    private FoldingCaretGuide? _guide;
    private SyntaxTheme? _theme;
    private bool _enabled;

    /// <summary>Whether folding is on: the manager and the margin exist only then.</summary>
    internal bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value) return;
            _enabled = value;
            if (value) Install();
            else Uninstall();
        }
    }

    /// <summary>The margin that draws the boxes and lines, or null while folding is off.</summary>
    internal FoldingMargin? Margin => _editor?.TextArea.LeftMargins.OfType<FoldingMargin>().FirstOrDefault();

    /// <summary>The overlay that brightens the block with the caret, or null while folding is off.</summary>
    internal FoldingCaretGuide? Guide => _guide;

    /// <summary>The folds, in text order (none while folding is off).</summary>
    internal IReadOnlyList<FoldingSection> Sections => _manager is null ? Array.Empty<FoldingSection>() : _manager.AllFoldings.ToArray();

    /// <summary>How many folds there are.</summary>
    internal int Count => _manager is null ? 0 : _manager.AllFoldings.Count();

    /// <summary>How many folds are folded now.</summary>
    internal int FoldedCount => _manager is null ? 0 : _manager.AllFoldings.Count(section => section.IsFolded);

    /// <summary>Connects the controller to an editor; nothing is installed until <see cref="Enabled"/> is set.</summary>
    /// <param name="editor">The editor.</param>
    internal void Attach(TextEditor editor)
    {
        if (ReferenceEquals(_editor, editor)) return;
        Detach();
        _editor = editor;
        if (_enabled) Install();
    }

    /// <summary>Removes the folding from the editor and lets go of it.</summary>
    internal void Detach()
    {
        Uninstall();
        _editor = null;
    }

    /// <summary>Reads the blocks of a text again and updates the folds; a fold whose start is still where it was keeps its folded state.</summary>
    /// <param name="text">The text of the editor's document now.</param>
    internal void Update(string text)
    {
        if (_manager is null || _editor is null) return;
        TextDocument document = _editor.Document;
        // A text that is not the document's (an edit came in after it was taken) would put folds in the wrong places.
        if (document is null || text.Length != document.TextLength)
        {
            _manager.Clear();
            return;
        }
        try
        {
            var folds = new List<NewFolding>();
            foreach (FoldRegion region in Gs2Folding.Regions(text))
            {
                // The first and last character stay visible: "{" and "}" (or "/*" and "*/") are not part of what is hidden.
                int edge = text[region.Start] == '{' ? 1 : 2;
                if (region.End - region.Start <= 2 * edge) continue;
                folds.Add(new NewFolding(region.Start + edge, region.End - edge) { Name = Placeholder });
            }
            _manager.UpdateFoldings(folds, -1);
            // A block that now ends further down (a closing brace was deleted) can cover the caret: it opens, so typing is seen.
            Reveal(_editor.CaretOffset);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            UiSafe.Log.Warn("The code folds could not be updated.", exception);
            _manager.Clear();
        }
    }

    /// <summary>Folds every block.</summary>
    internal void FoldAll()
    {
        if (_manager is null) return;
        foreach (FoldingSection section in _manager.AllFoldings) section.IsFolded = true;
        KeepCaretVisible();
    }

    /// <summary>Opens every block.</summary>
    internal void UnfoldAll()
    {
        if (_manager is null) return;
        foreach (FoldingSection section in _manager.AllFoldings) section.IsFolded = false;
    }

    /// <summary>Folds the innermost open block that contains an offset (the caret moves out of it).</summary>
    /// <param name="offset">The offset.</param>
    /// <returns>Whether a block was folded.</returns>
    internal bool FoldAt(int offset)
    {
        if (_manager is null) return false;
        // A caret on a line that starts a block (before or after its "{") folds that block; else the innermost block around the caret.
        FoldingSection? target = StartingOnLineOf(offset, folded: false);
        if (target is null)
        {
            foreach (FoldingSection section in _manager.GetFoldingsContaining(offset))
            {
                if (section.IsFolded || offset < section.StartOffset || offset > section.EndOffset) continue;
                if (target is null || section.Length < target.Length) target = section;
            }
        }
        if (target is null) return false;
        target.IsFolded = true;
        KeepCaretVisible();
        return true;
    }

    /// <summary>Opens the blocks that hide an offset, or else the folded block that starts on the line of the offset.</summary>
    /// <param name="offset">The offset.</param>
    /// <returns>Whether a block was opened.</returns>
    internal bool UnfoldAt(int offset)
    {
        if (_manager is null) return false;
        if (Reveal(offset)) return true;
        FoldingSection? target = StartingOnLineOf(offset, folded: true);
        if (target is null) return false;
        target.IsFolded = false;
        return true;
    }

    /// <summary>Opens every folded block that hides an offset, and only those.</summary>
    /// <param name="offset">The offset.</param>
    /// <returns>Whether a block was opened.</returns>
    internal bool Reveal(int offset)
    {
        if (_manager is null) return false;
        bool opened = false;
        foreach (FoldingSection section in _manager.GetFoldingsContaining(offset))
        {
            // The offsets at the two ends of a fold are still shown (before the hidden text and after it).
            if (!section.IsFolded || offset <= section.StartOffset || offset >= section.EndOffset) continue;
            section.IsFolded = false;
            opened = true;
        }
        return opened;
    }

    /// <summary>Opens every folded block that hides a whole line (a line after the first line of a block, up to the line of its end).</summary>
    /// <param name="lineNumber">The 1-based line.</param>
    /// <returns>Whether a block was opened.</returns>
    internal bool RevealLine(int lineNumber)
    {
        if (_manager is null || _editor is null) return false;
        TextDocument document = _editor.Document;
        if (lineNumber < 1 || lineNumber > document.LineCount) return false;
        bool opened = false;
        // Folds are in order of start; those that start on or after the line cannot hide it.
        foreach (FoldingSection section in _manager.AllFoldings.ToArray())
        {
            if (!section.IsFolded) continue;
            int first = document.GetLineByOffset(section.StartOffset).LineNumber;
            if (first >= lineNumber) break;
            if (lineNumber > document.GetLineByOffset(section.EndOffset).LineNumber) continue;
            section.IsFolded = false;
            opened = true;
        }
        return opened;
    }

    /// <summary>The line to go to when moving over folded blocks: a line one of them hides gives the next line that is shown.</summary>
    /// <param name="lineNumber">The 1-based line wanted.</param>
    /// <param name="direction">1 when moving down, -1 when moving up.</param>
    /// <returns>The line; one past the last line when nothing is shown below.</returns>
    internal int ShownLine(int lineNumber, int direction)
    {
        if (_manager is null || _editor is null) return lineNumber;
        TextDocument document = _editor.Document;
        bool moved = true;
        while (moved && lineNumber >= 1 && lineNumber <= document.LineCount)
        {
            moved = false;
            foreach (FoldingSection section in _manager.AllFoldings)
            {
                if (!section.IsFolded) continue;
                int first = document.GetLineByOffset(section.StartOffset).LineNumber;
                int last = document.GetLineByOffset(section.EndOffset).LineNumber;
                if (lineNumber <= first || lineNumber > last) continue;
                lineNumber = direction > 0 ? last + 1 : first;
                moved = true;
                break;
            }
        }
        return lineNumber;
    }

    /// <summary>Colours the margin and the placeholder of a folded block with a syntax theme.</summary>
    /// <param name="theme">The theme.</param>
    internal void ApplyTheme(SyntaxTheme theme)
    {
        _theme = theme;
        if (_editor is null || _manager is null) return;
        FoldingMargin? margin = Margin;
        if (margin is not null)
        {
            Color foreground = EditorTheme.ToColor(theme.Foreground);
            margin.FoldingMarkerBrush = new SolidColorBrush(foreground, 0.45);
            margin.SelectedFoldingMarkerBrush = new SolidColorBrush(foreground, 0.9);
            Color background = EditorTheme.ToColor(theme.Background);
            margin.FoldingMarkerBackgroundBrush = new SolidColorBrush(background);
            margin.SelectedFoldingMarkerBackgroundBrush = new SolidColorBrush(background);
            if (_guide is not null) _guide.Brush = margin.SelectedFoldingMarkerBrush;
        }
        // AvaloniaEdit keeps this brush for all editors at once; every editor of the program uses the same syntax theme.
        FoldingElementGenerator.TextBrush = theme.Colors.TryGetValue("Comment", out SyntaxStyle? style)
            ? new SolidColorBrush(EditorTheme.ToColor(style.Foreground))
            : new SolidColorBrush(EditorTheme.ToColor(theme.Foreground), 0.6);
        _editor.TextArea.TextView.Redraw();
        margin?.InvalidateVisual();
    }

    private void Install()
    {
        if (_editor is null || _manager is not null) return;
        _manager = FoldingManager.Install(_editor.TextArea);
        if (Margin is { } margin)
        {
            _guide = new FoldingCaretGuide(_editor.TextArea, _manager, margin);
            int index = _editor.TextArea.LeftMargins.IndexOf(margin);
            _editor.TextArea.LeftMargins.Insert(index + 1, _guide);
        }
        if (_theme is not null) ApplyTheme(_theme);
    }

    private void Uninstall()
    {
        if (_manager is null) return;
        FoldingManager manager = _manager;
        _manager = null;
        if (_guide is not null)
        {
            _guide.Release();
            _editor?.TextArea.LeftMargins.Remove(_guide);
            _guide = null;
        }
        UnfoldBeforeRemoval(manager);
        FoldingManager.Uninstall(manager);
    }

    private static void UnfoldBeforeRemoval(FoldingManager manager)
    {
        foreach (FoldingSection section in manager.AllFoldings.ToArray()) section.IsFolded = false;
    }

    // The first fold in the given state that starts on the line of an offset.
    private FoldingSection? StartingOnLineOf(int offset, bool folded)
    {
        if (_manager is null || _editor is null) return null;
        TextDocument document = _editor.Document;
        if (offset < 0 || offset > document.TextLength) return null;
        DocumentLine line = document.GetLineByOffset(offset);
        // The last that starts at or before the offset (the innermost opened before it), else the first after it.
        FoldingSection? first = null;
        FoldingSection? before = null;
        foreach (FoldingSection section in _manager.AllFoldings)
        {
            if (section.StartOffset < line.Offset) continue;
            if (section.StartOffset > line.EndOffset) break;
            if (section.IsFolded != folded) continue;
            first ??= section;
            if (section.StartOffset <= offset) before = section;
        }
        return before ?? first;
    }

    // A caret inside the text a fold now hides goes to the end of the visible text before it.
    private void KeepCaretVisible()
    {
        if (_manager is null || _editor is null) return;
        int caret = _editor.CaretOffset;
        int visible = caret;
        foreach (FoldingSection section in _manager.GetFoldingsContaining(caret))
        {
            if (section.IsFolded && caret > section.StartOffset && caret < section.EndOffset) visible = Math.Min(visible, section.StartOffset);
        }
        if (visible != caret)
        {
            _editor.TextArea.ClearSelection();
            _editor.CaretOffset = visible;
        }
    }
}
