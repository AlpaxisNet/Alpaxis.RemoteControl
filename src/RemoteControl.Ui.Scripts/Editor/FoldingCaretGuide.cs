using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Folding;
using RemoteControl.Ui.Common;

namespace RemoteControl.Ui.Scripts;

/// <summary>
/// Draws the block that holds the caret brighter in the folding margin, as Notepad++ does: its box outline, the line down to where it closes and
/// the cap on the closing line, over what AvaloniaEdit's <see cref="FoldingMargin"/> drew. The margin itself only brightens the block
/// under the mouse. It sits right after that margin, takes no room and no mouse input, and finds its place from the margin's bounds
/// and font size (the box is sized as AvaloniaEdit sizes it, so that the two boxes are one at every font size).
/// </summary>
internal sealed class FoldingCaretGuide : Control
{
    // AvaloniaEdit's: the margin is SizeFactor times the font size wide and its box MarkerFactor of that, each cut down to an odd number
    // of pixels so that the minus sign has a middle pixel (a test compares the two boxes at several font sizes).
    private const double SizeFactor = 1.333;
    private const double MarkerFactor = 0.7;

    private readonly TextArea _area;
    private readonly FoldingManager _manager;
    private readonly FoldingMargin _margin;
    private Pen? _pen;

    internal FoldingCaretGuide(TextArea area, FoldingManager manager, FoldingMargin margin)
    {
        _area = area;
        _manager = manager;
        _margin = margin;
        IsHitTestVisible = false;
        Width = 0;
        _area.Caret.PositionChanged += OnChanged;
        _area.TextView.VisualLinesChanged += OnChanged;
        _area.TextView.ScrollOffsetChanged += OnChanged;
    }

    /// <summary>The colour of the block with the caret.</summary>
    internal IBrush? Brush
    {
        set
        {
            _pen = value is null ? null : new Pen(value, 1);
            InvalidateVisual();
        }
    }

    /// <summary>Stops listening to the editor.</summary>
    internal void Release()
    {
        _area.Caret.PositionChanged -= OnChanged;
        _area.TextView.VisualLinesChanged -= OnChanged;
        _area.TextView.ScrollOffsetChanged -= OnChanged;
    }

    /// <summary>The block that holds the caret line: the open one that starts last among those whose lines include it.</summary>
    /// <returns>The block, or null.</returns>
    internal FoldingSection? CaretBlock()
    {
        TextDocument document = _area.Document;
        if (document is null) return null;
        int caret = Math.Clamp(_area.Caret.Offset, 0, document.TextLength);
        DocumentLine line = document.GetLineByOffset(caret);
        FoldingSection? best = null;

        void Consider(FoldingSection section)
        {
            if (section.IsFolded || section.StartOffset > line.EndOffset || section.EndOffset < line.Offset) return;
            if (best is not null && section.StartOffset <= best.StartOffset) return;
            if (document.GetLineByOffset(section.StartOffset).LineNumber == document.GetLineByOffset(section.EndOffset).LineNumber) return;
            best = section;
        }

        // The blocks around the start of the line, and those that start on it: found through the manager's interval tree, not by
        // walking every fold.
        foreach (FoldingSection section in _manager.GetFoldingsContaining(line.Offset)) Consider(section);
        for (FoldingSection? section = _manager.GetNextFolding(line.Offset); section is not null && section.StartOffset <= line.EndOffset; section = _manager.GetNextFolding(section.StartOffset + 1))
            Consider(section);
        return best;
    }

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        try
        {
            Draw(context);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // A render that fails draws nothing.
            UiSafe.Log.Warn("The folding guide could not be drawn.", exception);
        }
    }

    private void OnChanged(object? sender, EventArgs e) => InvalidateVisual();

    private void Draw(DrawingContext context)
    {
        var view = _area.TextView;
        if (_pen is null || !view.VisualLinesValid || _margin.Bounds.Width <= 4) return;
        FoldingSection? block = CaretBlock();
        if (block is null) return;
        TextDocument document = _area.Document;
        int firstLine = document.GetLineByOffset(block.StartOffset).LineNumber;
        int lastLine = document.GetLineByOffset(block.EndOffset).LineNumber;

        double marginLeft = _margin.Bounds.X - Bounds.X;
        double marginWidth = _margin.Bounds.Width;
        double height = _margin.Bounds.Height;
        double box = OddBelow(MarkerFactor * SizeFactor * Avalonia.Controls.Documents.TextElement.GetFontSize(_margin));
        double lineHeight = view.DefaultLineHeight;
        double centerX = Math.Floor(marginLeft + marginWidth / 2) + 0.5;
        double startY = view.GetVisualTopByDocumentLine(firstLine) - view.ScrollOffset.Y + lineHeight / 2;
        double endY = Math.Floor(view.GetVisualTopByDocumentLine(lastLine) - view.ScrollOffset.Y + lineHeight / 2) + 0.5;
        double left = Math.Floor(marginLeft + (marginWidth - box) / 2);
        double top = Math.Round(startY - box / 2);

        double lineStart = top + box;
        if (top + box >= 0 && top <= height)
        {
            // The outline of the box, on the pixels of the margin's own. Its minus sign is left to the margin: how long AvaloniaEdit draws it
            // is not a simple function of the box, and a guess shows as a second sign.
            context.DrawRectangle(null, _pen, new Rect(left + 0.5, top + 0.5, box - 1, box - 1));
        }
        else
        {
            lineStart = 0;
        }
        double lineEnd = Math.Min(endY, height);
        if (lineEnd > lineStart) context.DrawLine(_pen, new Point(centerX, Math.Max(0, lineStart)), new Point(centerX, lineEnd));
        if (endY >= 0 && endY <= height) context.DrawLine(_pen, new Point(centerX, endY), new Point(marginLeft + marginWidth, endY));
    }

    // The largest odd whole number not above the value (AvaloniaEdit's rounding of its sizes).
    private static double OddBelow(double value) => 2 * Math.Floor(value / 2) + 1;
}
