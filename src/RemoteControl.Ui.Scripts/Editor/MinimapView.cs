using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Rendering;
using RemoteControl.Scripting;
using RemoteControl.Ui.Common;

namespace RemoteControl.Ui.Scripts;

/// <summary>
/// The minimap beside the editor (C++ <c>GtkSourceMap</c>, 120 pixels wide): each line is a thin bar as long as its text, drawn in the
/// colours of the syntax highlighting, the part of the script in view is marked by a box that covers exactly the lines in view, and
/// clicking or dragging scrolls there. At the right edge a 12 pixel strip shows the errors and warnings of the whole script (a mark
/// where a click goes to the line), and a line with an error or a warning has a tick at the left of its bar and a faint tint across it. Only the lines
/// that fit are drawn, so a very long script costs no more than a short one.
/// </summary>
/// <remarks>
/// The bars, the ticks and the box share one scale: a line is 2 pixels, the map shows the script from <c>mapTop</c>, and the box is
/// where the lines in view are. The colours come from a highlighter of the minimap's own (read on the UI thread only, in the render, and
/// disposed when the minimap leaves the window); a highlighter that fails once draws grey bars until the text or the theme changes.
/// </remarks>
internal sealed class MinimapView : Control
{
    internal const double LineHeight = 2;
    internal const double StripWidth = 12;
    internal const double TickWidth = 5;
    internal const double MinimumBoxHeight = 8;
    private const double CharacterWidth = 1;
    private const double BarOpacity = 0.75;
    private const int MaximumColumns = 400;
    private const double HitTolerance = 3;
    private const double TintOpacity = 0.18;
    private const double InfoMarkWidth = 4;
    private readonly Dictionary<int, Run[]> _runs = [];
    private readonly Dictionary<Color, IBrush> _brushes = [];
    private TextEditor? _editor;
    private bool _dragging;
    private DocumentHighlighter? _highlighter;
    private IHighlightingDefinition? _highlighterDefinition;
    private bool _highlightFailed;
    private bool _failureLogged;
    private Func<HighlightingColor?, Color>? _syntaxColors;
    private IReadOnlyList<Diagnostic> _diagnostics = Array.Empty<Diagnostic>();
    private IReadOnlyList<MinimapMark> _marks = [];
    private Dictionary<int, DiagnosticSeverity> _lineSeverity = [];
    private IReadOnlyList<Diagnostic>? _builtFor;
    private int _builtLines = -1;
    private double _builtHeight = -1;
    private int _tipLine = -1;
    private ScrollViewer? _scroller;
    private int _drawCount;
    private bool _hooked;
    private bool _marksDirty = true;

    public MinimapView()
    {
        Width = 120;
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Hand);
    }

    /// <summary>The colour of the bars when the script is not coloured.</summary>
    public IBrush LineBrush { get; set; } = new SolidColorBrush(Color.FromArgb(110, 200, 200, 200));

    /// <summary>The colour of the view box.</summary>
    public IBrush ViewportBrush { get; set; } = new SolidColorBrush(Color.FromArgb(50, 128, 160, 255));

    /// <summary>The background.</summary>
    public IBrush? Background { get; set; }

    /// <summary>The background of the overview strip at the right edge (shown when there are marks).</summary>
    public IBrush? StripBrush { get; set; } = new SolidColorBrush(Color.FromArgb(38, 128, 128, 128));

    /// <summary>Whether the view box is shown (the script does not fit the editor).</summary>
    public bool MarkerVisible { get; private set; }

    /// <summary>The view box's height in the last drawing.</summary>
    public double MarkerHeight { get; private set; }

    /// <summary>The view box's top on the map in the last drawing.</summary>
    public double MarkerTop { get; private set; }

    /// <summary>
    /// How to colour a run of the highlighting (the colour of the text it is for), or <c>null</c> for grey bars. The editor sets it from the
    /// syntax theme; it is a function so that the minimap needs no theme of its own.
    /// </summary>
    public Func<HighlightingColor?, Color>? SyntaxColors
    {
        get => _syntaxColors;
        set
        {
            _syntaxColors = value;
            ResetHighlighting();
            InvalidateVisual();
        }
    }

    /// <summary>The diagnostics shown in the overview strip and as ticks; the editor sets it whenever its diagnostics change.</summary>
    public IReadOnlyList<Diagnostic> Diagnostics
    {
        get => _diagnostics;
        set
        {
            _diagnostics = value ?? Array.Empty<Diagnostic>();
            // The tool tip shown is for a mark of the old diagnostics.
            _tipLine = -1;
            ToolTip.SetTip(this, null);
            InvalidateVisual();
        }
    }

    /// <summary>The marks of the overview strip for the current diagnostics, document and height.</summary>
    internal IReadOnlyList<MinimapMark> Marks
    {
        get
        {
            EnsureMarks();
            return _marks;
        }
    }

    /// <summary>How many times the minimap has been drawn (tests: a fold toggle must redraw it).</summary>
    internal int DrawCount => _drawCount;

    /// <summary>How many lines have their coloured runs kept (the lines of the last drawing at most).</summary>
    internal int CachedLines => _runs.Count;

    /// <summary>Raised when a mark of the strip is pressed, with the first line of its diagnostics (1-based).</summary>
    public event EventHandler<int>? LineRequested;

    /// <summary>The editor shown.</summary>
    public TextEditor? Editor
    {
        get => _editor;
        set
        {
            Unhook();
            _editor = value;
            _scroller = null;
            if (this.IsAttachedToVisualTree()) Hook();
            ResetHighlighting();
            _marksDirty = true;
            InvalidateVisual();
        }
    }

    /// <summary>Redraws after an option or theme change: every line is coloured again.</summary>
    public void Refresh()
    {
        _runs.Clear();
        _highlightFailed = false;
        _marksDirty = true;
        InvalidateVisual();
    }

    /// <summary>Redraws after a text change: only the lines from the changed one on are coloured again (an earlier line cannot change).</summary>
    /// <param name="line">The first changed line (1-based).</param>
    public void Refresh(int line)
    {
        foreach (int number in _runs.Keys.Where(number => number >= line).ToArray()) _runs.Remove(number);
        _highlightFailed = false;
        _marksDirty = true;
        InvalidateVisual();
    }

    // A fold toggled, a resize or a scroll changes what is in view: the box is drawn again.
    private void Hook()
    {
        if (_hooked || _editor is null) return;
        _hooked = true;
        _editor.TextArea.TextView.ScrollOffsetChanged += OnChanged;
        _editor.TextArea.TextView.VisualLinesChanged += OnChanged;
    }

    private void Unhook()
    {
        if (!_hooked || _editor is null) return;
        _hooked = false;
        _editor.TextArea.TextView.ScrollOffsetChanged -= OnChanged;
        _editor.TextArea.TextView.VisualLinesChanged -= OnChanged;
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Hook();
    }


    /// <summary>
    /// Where the view box is, from the lines in view (so that folded lines do not skew it): on the same scale as the bars, level with the bar
    /// of the first line in view and as tall as the lines in view.
    /// </summary>
    /// <param name="mapHeight">The map's height.</param>
    /// <param name="total">The height of all the bars (2 pixels a line).</param>
    /// <param name="progress">How far the editor is scrolled, 0 to 1 (the map shows the script from <c>progress * (total - mapHeight)</c>).</param>
    /// <param name="firstLine">The position of the top of the view in lines from the start of the script (0 is the top of line 1).</param>
    /// <param name="lastLine">The position of the bottom of the view in lines.</param>
    /// <returns>The box's top and height on the map.</returns>
    internal static (double Top, double Height) BoxForLines(double mapHeight, double total, double progress, double firstLine, double lastLine)
    {
        if (mapHeight <= 0 || total <= 0) return (0, 0);
        double shown = Math.Min(mapHeight, total);
        double height = Math.Min(shown, Math.Max(MinimumBoxHeight, (lastLine - firstLine) * LineHeight));
        double mapTop = total > mapHeight ? Math.Clamp(progress, 0, 1) * (total - mapHeight) : 0;
        return (Math.Clamp(firstLine * LineHeight - mapTop, 0, Math.Max(0, shown - height)), height);
    }

    private static double MapTopFor(double mapHeight, double total, double progress) =>
        total > mapHeight ? Math.Clamp(progress, 0, 1) * (total - mapHeight) : 0;

    // How far the editor is scrolled, 0 (top) to 1 (end).
    private static double ProgressOf(TextEditor editor)
    {
        double range = editor.ExtentHeight - editor.ViewportHeight;
        return range > 0 ? Math.Clamp(editor.VerticalOffset / range, 0, 1) : 0;
    }

    // A position of the text view as lines from the top of the script (line 1 starts at 0): the line at a visual top plus how far into it.
    // The height tree skips the lines a fold hides, so a folded script is read in its document lines and not in pixels.
    private static double LinePosition(TextView view, double visualTop)
    {
        DocumentLine line = view.GetDocumentLineByVisualTop(Math.Max(0, visualTop));
        double into = (visualTop - view.GetVisualTopByDocumentLine(line.LineNumber)) / Math.Max(1, view.DefaultLineHeight);
        return line.LineNumber - 1 + Math.Clamp(into, 0, 1);
    }

    // The view box for a scroll position (0 to 1) of the editor.
    private (double Top, double Height) BoxAt(TextEditor editor, double progress, double mapHeight)
    {
        double page = editor.ViewportHeight;
        double offset = progress * Math.Max(0, editor.ExtentHeight - page);
        TextView view = editor.TextArea.TextView;
        return BoxForLines(mapHeight, editor.Document.LineCount * LineHeight, progress, LinePosition(view, offset), LinePosition(view, offset + page));
    }

    // The scroll position (0 to 1) that puts the centre of the view box at a map position: the box's centre only ever moves down as the
    // editor scrolls down, so a short bisection finds it also when folds hide lines (a pixel offset and a line are not proportional then).
    private double ProgressFor(TextEditor editor, double y, double mapHeight)
    {
        double Centre(double progress)
        {
            (double top, double height) = BoxAt(editor, progress, mapHeight);
            return top + height / 2;
        }
        if (Centre(0) >= y) return 0;
        if (Centre(1) <= y) return 1;
        double low = 0;
        double high = 1;
        for (int step = 0; step < 24; step++)
        {
            double middle = (low + high) / 2;
            if (Centre(middle) < y) low = middle;
            else high = middle;
        }
        return high;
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
            // A render that fails draws nothing; the picture is tried again at the next change.
            UiSafe.Log.Warn("The minimap could not be drawn.", exception);
        }
    }

    private void Draw(DrawingContext context)
    {
        _drawCount++;
        Rect bounds = new(Bounds.Size);
        if (Background is not null) context.FillRectangle(Background, bounds);
        TextEditor? editor = _editor;
        TextDocument? document = editor?.Document;
        MarkerVisible = false;
        if (editor is null || document is null || bounds.Height <= 0) return;
        double extent = editor.ExtentHeight;
        double page = editor.ViewportHeight;
        int lineCount = document.LineCount;
        double total = lineCount * LineHeight;
        double progress = ProgressOf(editor);
        double mapTop = MapTopFor(bounds.Height, total, progress);
        int firstLine = Math.Max(1, (int)(mapTop / LineHeight) + 1);
        int visible = (int)(bounds.Height / LineHeight) + 2;
        EnsureMarks();
        double barsRight = bounds.Width - 2 - StripWidth;
        PruneRuns(firstLine, visible);
        DocumentHighlighter? highlighter = Highlighter();
        bool began = false;
        try
        {
            if (highlighter is not null)
            {
                highlighter.BeginHighlighting();
                began = true;
            }
            for (int number = firstLine; number <= lineCount && number < firstLine + visible; number++)
            {
                double y = (number - 1) * LineHeight - mapTop;
                bool marked = _lineSeverity.TryGetValue(number, out DiagnosticSeverity severity);
                // A line with an error or a warning has a faint tint of its colour across its row, under the bar, and a tick over it.
                if (marked) context.FillRectangle(BrushOf(ColorOf(severity), TintOpacity), new Rect(0, y, bounds.Width - StripWidth, LineHeight));
                DrawBars(context, document, highlighter, number, y, barsRight);
                if (marked) context.FillRectangle(BrushOf(ColorOf(severity), 1), new Rect(0, y, TickWidth, LineHeight));
            }
        }
        finally
        {
            // A failure disposes the highlighter in the middle of a pass: there is nothing to end then.
            if (began && ReferenceEquals(_highlighter, highlighter)) EndHighlighting(highlighter!);
        }
        DrawStrip(context, bounds);
        MarkerVisible = extent > page + 0.5;
        if (!MarkerVisible) return;
        (MarkerTop, MarkerHeight) = BoxAt(editor, progress, bounds.Height);
        context.FillRectangle(ViewportBrush, new Rect(0, MarkerTop, bounds.Width, MarkerHeight));
    }

    private void DrawBars(DrawingContext context, TextDocument document, DocumentHighlighter? highlighter, int number, double y, double right)
    {
        Run[]? runs = null;
        if (highlighter is not null && !_highlightFailed) runs = RunsOf(document, highlighter, number);
        if (runs is null)
        {
            // Grey bars: from the first character that is not white space to the end of the line (at most 400 characters).
            DocumentLine line = document.GetLineByNumber(number);
            int indent = 0;
            int length = Math.Min(line.Length, MaximumColumns);
            while (indent < length && char.IsWhiteSpace(document.GetCharAt(line.Offset + indent))) indent++;
            double width = Math.Min(right - 2, (length - indent) * CharacterWidth);
            if (width <= 0) return;
            context.FillRectangle(LineBrush, new Rect(2 + Math.Min(indent * CharacterWidth, 60), y, width, LineHeight - 0.5));
            return;
        }
        foreach (Run run in runs)
        {
            double x = 2 + run.Start * CharacterWidth;
            if (x >= right) break;
            double width = Math.Min(run.Length * CharacterWidth, right - x);
            context.FillRectangle(BrushOf(run.Color, BarOpacity), new Rect(x, y, width, LineHeight - 0.5));
        }
    }

    private void DrawStrip(DrawingContext context, Rect bounds)
    {
        if (_marks.Count == 0) return;
        double left = bounds.Width - StripWidth;
        if (StripBrush is not null) context.FillRectangle(StripBrush, new Rect(left, 0, StripWidth, bounds.Height));
        // The worst marks are drawn last, so that an error is never covered by a warning beside it; a mark has an outline in the editor's
        // background colour that sets it off from the track and from its neighbours.
        foreach (DiagnosticSeverity severity in new[] { DiagnosticSeverity.Info, DiagnosticSeverity.Warning, DiagnosticSeverity.Error })
        {
            IBrush brush = BrushOf(ColorOf(severity), severity == DiagnosticSeverity.Info ? 0.8 : 1);
            double width = severity == DiagnosticSeverity.Info ? InfoMarkWidth : StripWidth - 2;
            foreach (MinimapMark mark in _marks)
            {
                if (mark.Severity != severity) continue;
                var rect = new Rect(left + (StripWidth - width) / 2, mark.Top, width, mark.Height);
                if (Background is not null) context.FillRectangle(Background, rect.Inflate(1));
                context.FillRectangle(brush, rect);
            }
        }
    }

    private static Color ColorOf(DiagnosticSeverity severity) => severity switch
    {
        DiagnosticSeverity.Error => DiagnosticsRenderer.ErrorColor,
        DiagnosticSeverity.Warning => DiagnosticsRenderer.WarningColor,
        _ => DiagnosticsRenderer.InfoColor,
    };

    private IBrush BrushOf(Color color, double opacity)
    {
        Color key = Color.FromArgb((byte)Math.Round(color.A * opacity), color.R, color.G, color.B);
        if (!_brushes.TryGetValue(key, out IBrush? brush))
        {
            if (_brushes.Count > 256) _brushes.Clear();
            brush = new SolidColorBrush(key);
            _brushes[key] = brush;
        }
        return brush;
    }

    // ---- colours --------------------------------------------------------------------------------------------------------------

    private readonly record struct Run(int Start, int Length, Color Color);

    private DocumentHighlighter? Highlighter()
    {
        IHighlightingDefinition? definition = _editor?.SyntaxHighlighting;
        TextDocument? document = _editor?.Document;
        if (_syntaxColors is null || definition is null || document is null || _highlightFailed)
        {
            DisposeHighlighter();
            return null;
        }
        if (_highlighter is not null && ReferenceEquals(definition, _highlighterDefinition)) return _highlighter;
        DisposeHighlighter();
        try
        {
            _highlighter = new DocumentHighlighter(document, definition);
            _highlighterDefinition = definition;
            _runs.Clear();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Fail(exception);
        }
        return _highlighter;
    }

    // The coloured runs of a line: one per stretch of text of one colour, white space not drawn; null when the line cannot be coloured.
    private Run[]? RunsOf(TextDocument document, DocumentHighlighter highlighter, int number)
    {
        if (_runs.TryGetValue(number, out Run[]? cached)) return cached;
        try
        {
            DocumentLine line = document.GetLineByNumber(number);
            int length = Math.Min(line.Length, MaximumColumns);
            Func<HighlightingColor?, Color> colors = _syntaxColors!;
            var runs = new List<Run>();
            if (length > 0)
            {
                var paint = new Color?[length];
                Color plain = colors(null);
                Array.Fill(paint, plain);
                HighlightedLine highlighted = highlighter.HighlightLine(number);
                foreach (HighlightedSection section in highlighted.Sections)
                {
                    if (section.Offset - line.Offset >= length) continue;
                    int from = Math.Clamp(section.Offset - line.Offset, 0, length);
                    int to = Math.Clamp(section.Offset - line.Offset + section.Length, 0, length);
                    if (to <= from) continue;
                    Color color = colors(section.Color);
                    for (int index = from; index < to; index++) paint[index] = color;
                }
                int start = -1;
                Color current = default;
                for (int index = 0; index <= length; index++)
                {
                    Color? color = index < length && !char.IsWhiteSpace(document.GetCharAt(line.Offset + index)) ? paint[index] : null;
                    if (start >= 0 && (color is null || color.Value != current))
                    {
                        runs.Add(new Run(start, index - start, current));
                        start = -1;
                    }
                    if (color is { } value && start < 0)
                    {
                        start = index;
                        current = value;
                    }
                }
            }
            Run[] result = runs.ToArray();
            _runs[number] = result;
            return result;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Fail(exception);
            return null;
        }
    }

    private void Fail(Exception exception)
    {
        _highlightFailed = true;
        DisposeHighlighter();
        _runs.Clear();
        if (_failureLogged) return;
        _failureLogged = true;
        UiSafe.Log.Warn("The minimap could not read the syntax colours; it draws grey bars.", exception);
    }

    // The cache keeps the lines of the slice that is drawn and no others.
    private void PruneRuns(int firstLine, int visible)
    {
        foreach (int number in _runs.Keys.Where(number => number < firstLine || number >= firstLine + visible).ToArray()) _runs.Remove(number);
    }

    private void ResetHighlighting()
    {
        DisposeHighlighter();
        _runs.Clear();
        _highlightFailed = false;
        _failureLogged = false;
    }

    private void DisposeHighlighter()
    {
        DocumentHighlighter? highlighter = _highlighter;
        _highlighter = null;
        _highlighterDefinition = null;
        if (highlighter is null) return;
        try
        {
            highlighter.Dispose();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            UiSafe.Log.Warn("The minimap's highlighter could not be released.", exception);
        }
    }

    private static void EndHighlighting(DocumentHighlighter highlighter)
    {
        try
        {
            highlighter.EndHighlighting();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            UiSafe.Log.Warn("The minimap's highlighter could not end a pass.", exception);
        }
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Unhook();
        // A highlighter listens to its document: it goes when the minimap leaves the window and is made again when it is drawn.
        DisposeHighlighter();
        _runs.Clear();
        base.OnDetachedFromVisualTree(e);
    }

    // ---- marks ----------------------------------------------------------------------------------------------------------------

    private void EnsureMarks()
    {
        TextDocument? document = _editor?.Document;
        int lineCount = document?.LineCount ?? 0;
        // The strip maps the whole script onto the map; a script shorter than the map is on it at the scale of its bars (2 pixels a line).
        double height = Math.Min(Bounds.Height, lineCount * LineHeight);
        if (!_marksDirty && ReferenceEquals(_builtFor, _diagnostics) && _builtLines == lineCount && _builtHeight == height) return;
        _marksDirty = false;
        _builtFor = _diagnostics;
        _builtLines = lineCount;
        _builtHeight = height;
        if (document is null || _diagnostics.Count == 0)
        {
            _marks = [];
            _lineSeverity = [];
            return;
        }
        try
        {
            Func<int, int> lineOf = offset => document.GetLineByOffset(Math.Clamp(offset, 0, document.TextLength)).LineNumber;
            _marks = MinimapMarks.Build(_diagnostics, lineOf, lineCount, height);
            var severities = new Dictionary<int, DiagnosticSeverity>();
            foreach (Diagnostic diagnostic in _diagnostics)
            {
                if (diagnostic.Severity < DiagnosticSeverity.Warning) continue;
                int line = lineOf(Math.Max(0, diagnostic.Start));
                if (!severities.TryGetValue(line, out DiagnosticSeverity known) || diagnostic.Severity > known) severities[line] = diagnostic.Severity;
            }
            _lineSeverity = severities;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            UiSafe.Log.Warn("The minimap could not place the diagnostics.", exception);
            _marks = [];
            _lineSeverity = [];
        }
    }

    // The mark under a point of the strip (a little tolerance, as a mark is only a few pixels high); the worst one when two are near.
    internal MinimapMark? MarkAt(Point point)
    {
        if (point.X < Bounds.Width - StripWidth) return null;
        MinimapMark? best = null;
        double bestDistance = double.MaxValue;
        foreach (MinimapMark mark in Marks)
        {
            double distance = point.Y < mark.Top ? mark.Top - point.Y : point.Y > mark.Top + mark.Height ? point.Y - mark.Top - mark.Height : 0;
            if (distance > HitTolerance) continue;
            if (best is null || distance < bestDistance || (distance == bestDistance && mark.Severity > best.Value.Severity))
            {
                best = mark;
                bestDistance = distance;
            }
        }
        return best;
    }

    /// <summary>The tool tip text of a mark: its severity and the message of its first diagnostic, and how many more there are.</summary>
    /// <param name="mark">The mark.</param>
    /// <returns>The text.</returns>
    internal string TipOf(MinimapMark mark)
    {
        TextDocument? document = _editor?.Document;
        string label = mark.Severity switch { DiagnosticSeverity.Error => "Error", DiagnosticSeverity.Warning => "Warning", _ => "Info" };
        string message = string.Empty;
        if (document is not null)
        {
            foreach (Diagnostic diagnostic in _diagnostics)
            {
                if (diagnostic.Severity != mark.Severity) continue;
                int line = document.GetLineByOffset(Math.Clamp(diagnostic.Start, 0, document.TextLength)).LineNumber;
                if (line != mark.FirstLine) continue;
                message = diagnostic.Message;
                break;
            }
        }
        string text = label + ": " + message;
        if (mark.Count > 1) text += "\n(" + (mark.Count - 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + " more)";
        return text;
    }

    // ---- pointer --------------------------------------------------------------------------------------------------------------

    // Every handler ends in a catch (AGENTS rule 4): a failing tool tip or scroll is logged and shown, never thrown into the dispatcher.

    /// <inheritdoc />
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        UiSafe.Run(() =>
        {
            Point point = e.GetPosition(this);
            if (MarkAt(point) is { } mark)
            {
                e.Handled = true;
                LineRequested?.Invoke(this, mark.FirstLine);
                return;
            }
            _dragging = true;
            e.Pointer.Capture(this);
            ScrollTo(point.Y);
            e.Handled = true;
        }, "minimap press");
    }

    /// <inheritdoc />
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        UiSafe.Run(() =>
        {
            if (_dragging) ScrollTo(e.GetPosition(this).Y);
            else UpdateTip(e.GetPosition(this));
        }, "minimap move");
    }

    /// <inheritdoc />
    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        UiSafe.Run(() => UpdateTip(new Point(-1, -1)), "minimap leave");
    }

    /// <inheritdoc />
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _dragging = false;
        UiSafe.Run(() => e.Pointer.Capture(null), "minimap release");
    }

    /// <inheritdoc />
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _dragging = false;
    }

    private void UpdateTip(Point point)
    {
        MinimapMark? mark = MarkAt(point);
        int line = mark?.FirstLine ?? -1;
        if (line == _tipLine) return;
        _tipLine = line;
        ToolTip.SetTip(this, mark is { } found ? TipOf(found) : null);
    }

    /// <summary>The tool tip of the point (tests).</summary>
    /// <param name="point">The point on the map.</param>
    /// <returns>The text, or null when there is no mark there.</returns>
    internal string? TipAt(Point point) => MarkAt(point) is { } mark ? TipOf(mark) : null;

    // The scroll viewer of the editor's template; looked up again when the one held has left the window (a template applied again).
    private ScrollViewer? Scroller
    {
        get
        {
            if (_scroller is not null && _scroller.IsAttachedToVisualTree()) return _scroller;
            _scroller = _editor?.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
            return _scroller;
        }
    }

    /// <summary>Scrolls the editor to a vertical offset (through the scroll viewer of its template: the editor's own method does nothing there).</summary>
    /// <param name="offset">The offset in pixels.</param>
    internal void ScrollEditorTo(double offset)
    {
        TextEditor? editor = _editor;
        if (editor is null) return;
        if (Scroller is { } scroller) scroller.Offset = new Vector(scroller.Offset.X, Math.Max(0, offset));
        else editor.ScrollToVerticalOffset(offset);
    }

    /// <summary>Scrolls the editor so that the view box is centred on a map position.</summary>
    /// <param name="y">The position on the map.</param>
    internal void ScrollTo(double y)
    {
        TextEditor? editor = _editor;
        if (editor is null || Bounds.Height <= 0) return;
        double range = editor.ExtentHeight - editor.ViewportHeight;
        if (range <= 0) return;
        ScrollEditorTo(ProgressFor(editor, y, Bounds.Height) * range);
    }

    private void OnChanged(object? sender, EventArgs e) => InvalidateVisual();
}
