using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using RemoteControl.Scripting;
using RemoteControl.Scripting.Intelligence;
using LogicalDirection = AvaloniaEdit.Document.LogicalDirection;

namespace RemoteControl.Ui.Scripts;

/// <summary>
/// Draws the inline parameter names (<see cref="ParameterHints"/>) in a dimmed colour before the arguments of calls. A hint is an
/// element of no document length: the document is never changed, the caret steps over a hint as over nothing, and a selection
/// holds only the text of the document. Hints that no longer fit the text (an offset past its end, on a space, several at one
/// offset) are left out, so hints computed for an older text are harmless until new ones come. Used on the UI thread only.
/// </summary>
internal sealed class ParameterHintGenerator : VisualLineElementGenerator
{
    private static readonly IBrush DefaultForeground = new SolidColorBrush(Color.FromArgb(150, 128, 128, 128));

    private IReadOnlyList<ParameterHint> _hints = [];

    /// <summary>
    /// The hints shown, in any order (they are sorted here); null is none. Set a new list on the UI thread and then redraw the text
    /// view (<c>TextView.Redraw()</c>); a list given here must not change afterwards.
    /// </summary>
    public IReadOnlyList<ParameterHint> Hints
    {
        get => _hints;
        set => _hints = Sorted(value);
    }

    /// <summary>The colour the hints are drawn in, whatever the syntax colours of the text around them are.</summary>
    public IBrush Foreground { get; set; } = DefaultForeground;

    /// <summary>Takes the colour of the line numbers of a syntax theme, or its text colour at half strength when it has none.</summary>
    /// <param name="theme">The syntax theme of the editor.</param>
    public void ApplyTheme(SyntaxTheme theme)
    {
        if (theme is null) return;
        Foreground = theme.LineNumbersForeground is { } numbers
            ? new SolidColorBrush(EditorTheme.ToColor(numbers))
            : new SolidColorBrush(Color.FromArgb(128, theme.Foreground.R, theme.Foreground.G, theme.Foreground.B));
    }

    /// <inheritdoc />
    public override int GetFirstInterestedOffset(int startOffset)
    {
        try
        {
            return Next(startOffset) is { } hint ? hint.Offset : -1;
        }
        catch (Exception exception)
        {
            Ui.Common.UiSafe.Log.Warn("Parameter hints: " + exception.Message);
            return -1;
        }
    }

    /// <inheritdoc />
    public override VisualLineElement? ConstructElement(int offset)
    {
        try
        {
            if (Next(offset) is not { } hint || hint.Offset != offset || CurrentContext is not { VisualLine: { } line, Document: { } document }) return null;
            return new ParameterHintElement(hint.Text, Foreground, line, document);
        }
        catch (Exception exception)
        {
            Ui.Common.UiSafe.Log.Warn("Parameter hints: " + exception.Message);
            return null;
        }
    }

    // The first hint at or after an offset that can be drawn in the visual line being built: inside its lines and the document,
    // at a character that is not a space. Null when there is none.
    private ParameterHint? Next(int startOffset)
    {
        IReadOnlyList<ParameterHint> hints = _hints;
        if (hints.Count == 0 || CurrentContext is not { VisualLine: { } line, Document: { } document }) return null;
        int start = Math.Max(startOffset, line.FirstDocumentLine.Offset);
        int end = Math.Min(line.LastDocumentLine.EndOffset, document.TextLength);
        for (int index = FirstAtOrAfter(hints, start); index < hints.Count; index++)
        {
            ParameterHint hint = hints[index];
            if (hint.Offset >= end) return null;
            if (!char.IsWhiteSpace(document.GetCharAt(hint.Offset)) && !string.IsNullOrEmpty(hint.Text)) return hint;
        }
        return null;
    }

    // The index of the first hint whose offset is at least a value (the hints are sorted).
    private static int FirstAtOrAfter(IReadOnlyList<ParameterHint> hints, int offset)
    {
        int low = 0;
        int high = hints.Count;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (hints[middle].Offset < offset) low = middle + 1;
            else high = middle;
        }
        return low;
    }

    private static ParameterHint[] Sorted(IReadOnlyList<ParameterHint>? hints)
    {
        if (hints is null || hints.Count == 0) return [];
        ParameterHint[] copy = hints.Where(hint => hint is not null && hint.Offset >= 0).ToArray();
        Array.Sort(copy, (left, right) => left.Offset.CompareTo(right.Offset));
        return copy;
    }
}

/// <summary>
/// One parameter name drawn before an argument: no document length, its own colour (the syntax colours of the argument are not
/// applied to it), and no caret stop of its own: the caret at the argument's offset moves to the next or previous position of the
/// document in one step, whichever side of the hint it is drawn on.
/// </summary>
internal sealed class ParameterHintElement : FormattedTextElement
{
    private readonly string _text;
    private readonly IBrush _foreground;
    private readonly VisualLine _line;
    private readonly TextDocument _document;

    /// <summary>Makes the element.</summary>
    /// <param name="text">What is drawn (<c>name:</c>).</param>
    /// <param name="foreground">Its colour.</param>
    /// <param name="line">The visual line it is in.</param>
    /// <param name="document">The document of the line.</param>
    public ParameterHintElement(string text, IBrush foreground, VisualLine line, TextDocument document) : base(text + " ", 0)
    {
        _text = text + " ";
        _foreground = foreground;
        _line = line;
        _document = document;
    }

    /// <inheritdoc />
    public override TextRun CreateTextRun(int startVisualColumn, ITextRunConstructionContext context)
    {
        TextRunProperties.SetForegroundBrush(_foreground);
        TextRunProperties.SetBackgroundBrush(null);

        // The text of the argument may be underlined (the link under Ctrl, a syntax theme), and the hint before it with it. The
        // editor's properties can only add decorations (SetTextDecorations(null) throws when there is one), so the hint is drawn
        // with properties of its own that have none.
        var properties = new GenericTextRunProperties(
            TextRunProperties.Typeface,
            fontRenderingEmSize: TextRunProperties.FontRenderingEmSize,
            foregroundBrush: _foreground,
            baselineAlignment: TextRunProperties.BaselineAlignment,
            cultureInfo: TextRunProperties.CultureInfo);
        return new FormattedTextRun(new FormattedTextElement(PrepareText(TextFormatter.Current, _text, properties), 0), properties);
    }

    /// <inheritdoc />
    public override int GetNextCaretPosition(int visualColumn, LogicalDirection direction, CaretPositioningMode mode)
    {
        try
        {
            int lineStart = _line.FirstDocumentLine.Offset;
            int lineEnd = Math.Min(_line.LastDocumentLine.EndOffset, _document.TextLength);
            int offset = _line.StartOffset + RelativeTextOffset;
            if (offset < lineStart || offset > lineEnd) return -1;
            if (direction == LogicalDirection.Forward)
            {
                // Only from the place right before the hint; after it the text that follows answers.
                if (visualColumn > VisualColumn) return -1;
                int next = TextUtilities.GetNextCaretPosition(_document, offset, LogicalDirection.Forward, mode);
                if (next < 0) return -1;
                return _line.GetVisualColumn(Math.Min(next, lineEnd) - _line.StartOffset);
            }

            // Backward from the place right after the hint (the text before it answers for the place before it).
            if (visualColumn <= VisualColumn) return -1;
            int previous = TextUtilities.GetNextCaretPosition(_document, offset, LogicalDirection.Backward, mode);
            if (previous < lineStart) return -1;
            return _line.GetVisualColumn(previous - _line.StartOffset);
        }
        catch (Exception)
        {
            return -1;
        }
    }
}
