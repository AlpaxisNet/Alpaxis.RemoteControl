using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using RemoteControl.Scripting;
using RemoteControl.Scripting.Intelligence;
using RemoteControl.Ui.Common;
using RemoteControl.Ui.Scripts.Intelligence;

namespace RemoteControl.Ui.Scripts;

// Ctrl held over a name that go to definition can resolve: the name is underlined in the link colour of the theme and the pointer
// becomes a hand, as a link that Ctrl+click follows. Only the model of the background analysis is read (none is built here), so a
// pointer that moves over text whose model is not known yet shows nothing. The underline goes when Ctrl is released, the pointer
// leaves, the window loses the focus, the text changes or scrolls. Nothing here throws: a failure only leaves the text plain.
public sealed partial class ScriptEditorControl
{
    private readonly LinkUnderline _linkUnderline = new();
    private Point? _linkPointer;
    private (int Start, int Length, long Version, long ModelVersion)? _linkChecked;
    private bool _linkResolves;
    private bool _linkCursorShown;
    private WindowBase? _linkWindow;

    /// <summary>The range underlined as a link (Ctrl held over a name that can be followed), or null (tests).</summary>
    internal (int Start, int Length)? LinkRange => _linkUnderline.Range;

    /// <summary>Whether the pointer shows the hand of a link (tests).</summary>
    internal bool IsLinkCursorShown => _linkCursorShown;

    private void InitLink()
    {
        TextView view = _editor.TextArea.TextView;
        view.LineTransformers.Add(_linkUnderline);
        view.PointerMoved += UiSafe.Handler<PointerEventArgs>((_, e) => OnLinkPointerMoved(e), "editor link move");
        view.PointerExited += UiSafe.Handler<PointerEventArgs>((_, _) => LeaveLink(), "editor link leave");
        view.ScrollOffsetChanged += UiSafe.Handler((_, _) => HideLink(), "editor link scroll");
        AddHandler(KeyDownEvent, UiSafe.Handler<KeyEventArgs>((_, e) => OnLinkKey(e, down: true), "editor link key"), Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, UiSafe.Handler<KeyEventArgs>((_, e) => OnLinkKey(e, down: false), "editor link key up"), Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private void WatchLinkWindow()
    {
        UnwatchLinkWindow();
        if (TopLevel.GetTopLevel(this) is not WindowBase window) return;
        window.Deactivated += OnLinkWindowDeactivated;
        _linkWindow = window;
    }

    private void UnwatchLinkWindow()
    {
        if (_linkWindow is null) return;
        _linkWindow.Deactivated -= OnLinkWindowDeactivated;
        _linkWindow = null;
        HideLink();
    }

    private void OnLinkWindowDeactivated(object? sender, EventArgs e) => UiSafe.Run(() => { HideLink(); HidePopups(); }, "editor link deactivated");

    private void OnLinkPointerMoved(PointerEventArgs e)
    {
        Point point = e.GetPosition(_editor.TextArea.TextView);
        _linkPointer = point;
        if (IsLinkGesture(e.KeyModifiers)) ShowLinkAt(point);
        else HideLink();
    }

    private void OnLinkKey(KeyEventArgs e, bool down)
    {
        if (e.Key is not (Key.LeftCtrl or Key.RightCtrl)) return;
        if (down && _linkPointer is { } point) ShowLinkAt(point);
        else if (!down) HideLink();
    }

    private void LeaveLink()
    {
        _linkPointer = null;
        HideLink();
    }

    // Ctrl without Alt, as Ctrl+click takes it.
    private static bool IsLinkGesture(KeyModifiers modifiers) => (modifiers & (KeyModifiers.Control | KeyModifiers.Alt)) == KeyModifiers.Control;

    private void ShowLinkAt(Point point)
    {
        if (_shutDown || _mode != ScriptEditorMode.Script || _largeContent || !UseDefinition || CurrentModel is null
            || WordUnder(point) is not { } word)
        {
            HideLink();
            return;
        }

        // The same word of the same text and model was already asked: its answer stands.
        var key = (word.Start, word.Length, _version, _modelVersion);
        if (_linkChecked != key)
        {
            _linkChecked = key;
            _linkResolves = Resolves(word.Start);
        }

        if (_linkResolves) SetLink(word);
        else HideLink();
    }

    // The name (letters, digits, underscores) whose character is under the point; null between names and past the end of a line.
    private (int Start, int Length)? WordUnder(Point point)
    {
        TextView view = _editor.TextArea.TextView;
        if (view.GetPositionFloor(point + view.ScrollOffset) is not { } position) return null;
        TextDocument document = _editor.Document;
        int offset = document.GetOffset(position.Location);
        if (offset < 0 || offset >= document.TextLength || !Gs2Tokenizer.IsIdentifierPart(document.GetCharAt(offset))) return null;
        int start = offset;
        int end = offset + 1;
        while (start > 0 && offset - start < 256 && Gs2Tokenizer.IsIdentifierPart(document.GetCharAt(start - 1))) start--;
        while (end < document.TextLength && end - offset < 256 && Gs2Tokenizer.IsIdentifierPart(document.GetCharAt(end))) end++;
        return (start, end - start);
    }

    // Whether F12 at an offset would find a definition, with the model the analysis built for this version of the text.
    private bool Resolves(int offset)
    {
        if (CurrentModel is not { } model) return false;
        try
        {
            var context = new IntelligenceContext(model, ApiDefinitionCatalog.Current, ClassesNow(), NamesNow());
            return Navigation.Definition(context, offset) is not null;
        }
        catch (Exception exception)
        {
            UiSafe.Log.Warn("Whether a name can be followed could not be told.", exception);
            return false;
        }
    }

    private void SetLink((int Start, int Length) word)
    {
        if (_linkUnderline.Range == word && _linkCursorShown) return;
        RedrawLink();
        _linkUnderline.Range = word;
        _linkUnderline.Brush = LinkBrush();
        RedrawLink();
        SetLinkCursor(true);
    }

    private void HideLink()
    {
        if (_linkUnderline.Range is not null)
        {
            RedrawLink();
            _linkUnderline.Range = null;
        }

        SetLinkCursor(false);
    }

    private void RedrawLink()
    {
        if (_linkUnderline.Range is not { } range) return;
        int length = _editor.Document.TextLength;
        int start = Math.Clamp(range.Start, 0, length);
        _editor.TextArea.TextView.Redraw(start, Math.Clamp(range.Length, 0, length - start));
    }

    private void SetLinkCursor(bool shown)
    {
        if (_linkCursorShown == shown) return;
        _linkCursorShown = shown;
        try
        {
            // The hand is a local value over the text view's own I-beam; clearing it (not setting null, which would stay as the
            // default arrow) gives the I-beam back.
            TextView view = _editor.TextArea.TextView;
            if (shown) view.Cursor = new Cursor(StandardCursorType.Hand);
            else view.ClearValue(InputElement.CursorProperty);
        }
        catch (Exception exception)
        {
            UiSafe.Log.Warn("The link cursor could not be set.", exception);
        }
    }

    private IBrush LinkBrush() =>
        this.TryFindResource(ThemeKeys.LinkBrush, ActualThemeVariant, out object? found) && found is IBrush brush
            ? brush
            : new SolidColorBrush(Color.FromRgb(0x4e, 0xc9, 0xb0));

    /// <summary>Underlines one range of the text in a colour (the link under Ctrl).</summary>
    private sealed class LinkUnderline : DocumentColorizingTransformer
    {
        public (int Start, int Length)? Range { get; set; }

        public IBrush? Brush { get; set; }

        protected override void ColorizeLine(DocumentLine line)
        {
            if (Range is not { } range) return;
            int start = Math.Max(line.Offset, range.Start);
            int end = Math.Min(line.EndOffset, range.Start + range.Length);
            if (start >= end) return;
            IBrush? brush = Brush;
            ChangeLinePart(start, end, element =>
            {
                element.TextRunProperties.SetTextDecorations(TextDecorations.Underline);
                if (brush is not null) element.TextRunProperties.SetForegroundBrush(brush);
            });
        }
    }
}
