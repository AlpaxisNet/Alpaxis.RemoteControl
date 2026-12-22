using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Indentation;
using RemoteControl.Core;
using RemoteControl.Scripting;
using RemoteControl.Scripting.Intelligence;
using RemoteControl.Ui.Common;
using TextSearch = RemoteControl.Scripting.TextSearch;

namespace RemoteControl.Ui.Scripts;

/// <summary>What a <see cref="ScriptEditorControl"/> edits.</summary>
public enum ScriptEditorMode
{
    /// <summary>A GS2 script: \u0047raal highlighting, analysis, autocomplete, hover and signature help.</summary>
    Script,

    /// <summary>Configuration text (NPC flags, server options, <c>.ini</c> files): ini highlighting only.</summary>
    Configuration,

    /// <summary>Plain text without highlighting.</summary>
    Plain,
}

/// <summary>
/// The script editor (C++ <c>TGScriptEditor</c>): an AvaloniaEdit editor with the options of the RC (tab width, font, line numbers,
/// highlighting with the chosen syntax theme, bracket matching, current line, auto-indent, minimap, code folding), the live script analysis
/// underlines, autocomplete, the hover and signature popovers, multi-caret editing, the formatter, a find and replace bar, go to line,
/// and the keyboard shortcuts of the C++ (Ctrl+S, Ctrl+F, Ctrl+H, Ctrl+G, Ctrl+L, Ctrl+D, Ctrl+Alt+Up/Down, Alt+click, Escape,
/// Ctrl+Space, Ctrl+mouse wheel, and Alt+0, Alt+Shift+0, Ctrl+Shift+[ and Ctrl+Shift+] for folding), with the keys of another editor on top when the option scriptkeybinds is on. Texts of 1 MiB or more are shown without highlighting (so the minimap is not coloured), bracket matching, completion, analysis (so the minimap has no error and warning marks) and code folding.
/// Used on the UI thread; the analysis runs in the background on a copy of the text.
/// </summary>
public sealed partial class ScriptEditorControl : UserControl
{
    private static string s_lastFind = string.Empty;

    private readonly TextEditor _editor;
    private readonly MinimapView _minimap;
    private readonly DiagnosticsRenderer _diagnosticsRenderer = new();
    private readonly ChangedLinesRenderer _changedRenderer = new();
    private readonly BracketRenderer _bracketRenderer = new();
    private readonly FoldingController _folding = new();
    private readonly MultiCaret _carets;
    private readonly MultiCaretRenderer _caretRenderer;
    private readonly MultiSelectionRenderer _selectionRenderer;
    private readonly DispatcherTimer _analysisTimer;
    private readonly DispatcherTimer _completionTimer;
    private readonly DispatcherTimer _hoverTimer;
    private readonly DispatcherTimer _foldTimer;
    private readonly DispatcherTimer _signatureTimer;
    private readonly Popup _completionPopup;
    private readonly CompletionPopupView _completionView;
    private readonly ListBox _completionList;
    private CompletionStyle? _completionStyle;
    private readonly Popup _hoverPopup;
    private readonly HoverRenderer _hover = new();
    private readonly Popup _signaturePopup;
    private readonly TextBlock _signatureText;
    private readonly Border _signatureBack;
    private readonly Border _findBar;
    private readonly TextBox _findBox;
    private readonly TextBox _replaceBox;
    private readonly TextBlock _replaceLabel;
    private readonly CheckBox _wholeWord;
    private readonly CheckBox _caseSensitive;
    private readonly Button _replaceButton;
    private readonly Button _replaceAllButton;
    private readonly TextBlock _findStatus;
    private readonly Border _goToBar;
    private readonly TextBox _lineBox;
    private ScriptEditorMode _mode;
    private AppServices? _services;
    private bool _attached;
    private bool _largeContent;
    private bool _settingContent;
    private bool _completionArmed;
    private bool _ctrlSDown;
    private long _version;
    private int _pendingBulkBytes;
    private int _pendingBulkLines;
    private int? _zoomPoints;
    private int _lastLine = 1;
    private Point _hoverPoint;
    private CompletionResult? _completion;
    private long _completionVersion;
    private LocalSymbols _symbols = LocalSymbols.Empty;
    private IReadOnlyList<Diagnostic> _diagnostics = Array.Empty<Diagnostic>();
    private SyntaxTheme? _theme;

    /// <summary>Creates an editor for the XAML loader; set <see cref="Services"/> before it is shown.</summary>
    public ScriptEditorControl() : this(null, ScriptEditorMode.Script)
    {
    }

    /// <summary>Creates an editor.</summary>
    /// <param name="services">The program's services (options, theme, paths).</param>
    /// <param name="mode">What it edits.</param>
    public ScriptEditorControl(AppServices? services, ScriptEditorMode mode)
    {
        _services = services;
        _mode = mode;
        _editor = new TextEditor
        {
            Name = "Editor",
            ShowLineNumbers = true,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Document = new TextDocument(),
        };
        _editor.Options.HighlightCurrentLine = true;
        _editor.Options.EnableHyperlinks = false;
        _editor.Options.EnableEmailHyperlinks = false;
        _editor.Options.EnableRectangularSelection = true;
        _editor.Options.AllowScrollBelowDocument = false;
        _editor.Padding = new Thickness(6, 2, 0, 6);
        var textView = _editor.TextArea.TextView;
        textView.BackgroundRenderers.Add(_changedRenderer);
        textView.BackgroundRenderers.Add(_bracketRenderer);
        textView.BackgroundRenderers.Add(_diagnosticsRenderer);
        _folding.Attach(_editor);
        _carets = new MultiCaret(_editor.TextArea) { Reveal = offset => _folding.Reveal(offset) };
        _caretRenderer = new MultiCaretRenderer(_carets);
        _selectionRenderer = new MultiSelectionRenderer(_carets);
        textView.BackgroundRenderers.Add(_selectionRenderer);
        textView.BackgroundRenderers.Add(_caretRenderer);
        _carets.Changed += (_, _) =>
        {
            textView.InvalidateLayer(AvaloniaEdit.Rendering.KnownLayer.Selection);
            textView.InvalidateLayer(AvaloniaEdit.Rendering.KnownLayer.Caret);
        };

        _minimap = new MinimapView { Name = "Minimap", Editor = _editor, IsVisible = false };
        _minimap.LineRequested += (_, line) => UiSafe.Run(() => GoToLine(line), "minimap mark");

        _analysisTimer = Timer(EditorLimits.AnalysisDelayMilliseconds, RunAnalysis, "script analysis");
        _classesTimer = Timer(ClassesSettleMilliseconds, OnClassesSettled, "classes changed");
        _completionTimer = Timer(EditorLimits.CompletionDelayMilliseconds, () => OpenCompletion(CompletionTrigger.Interactive), "autocomplete");
        _hoverTimer = Timer(EditorLimits.HoverDelayMilliseconds, ShowHoverAtPointer, "hover");
        _signatureTimer = Timer(60, UpdateSignature, "signature help");
        _foldTimer = Timer(FoldDelayMilliseconds, UpdateFolds, "code folding");

        _completionView = new CompletionPopupView(CompletionRows);
        _completionList = _completionView.List;
        _completionList.AddHandler(PointerReleasedEvent, UiSafe.Handler<PointerReleasedEventArgs>((_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Left) AcceptCompletion();
        }, "completion click"), RoutingStrategies.Tunnel | RoutingStrategies.Bubble, true);
        _completionView.Apply(CompletionStyleNow());
        _completionPopup = new Popup { Name = "CompletionPopup", IsLightDismissEnabled = false, Focusable = false, Child = _completionView };

        _hoverPopup = MakePopup("HoverPopup", _hover.Root);
        _signatureText = new TextBlock { Name = "SignatureText", TextWrapping = TextWrapping.Wrap, MaxWidth = 460, Margin = new Thickness(8, 6) };
        _signatureBack = new Border { Child = _signatureText, CornerRadius = new CornerRadius(3) };
        _signaturePopup = MakePopup("SignaturePopup", _signatureBack);

        (_findBar, _findBox, _replaceBox, _replaceLabel, _wholeWord, _caseSensitive, _replaceButton, _replaceAllButton, _findStatus) = BuildFindBar();
        (_goToBar, _lineBox) = BuildGoToBar();

        var body = new DockPanel();
        DockPanel.SetDock(_minimap, Dock.Right);
        body.Children.Add(_minimap);
        body.Children.Add(_editor);
        var root = new DockPanel();
        DockPanel.SetDock(_findBar, Dock.Top);
        DockPanel.SetDock(_goToBar, Dock.Top);
        root.Children.Add(_findBar);
        root.Children.Add(_goToBar);
        root.Children.Add(_completionPopup);
        root.Children.Add(_hoverPopup);
        root.Children.Add(_signaturePopup);
        _usages = new UsagesPopup(MakePopup, OpenUsage);
        root.Children.Add(_usages.Popup);
        root.Children.Add(body);
        Content = root;

        _editor.Document.Changed += UiSafe.Handler<DocumentChangeEventArgs>((_, e) => OnDocumentChanged(e), "editor change");
        _editor.TextArea.Caret.PositionChanged += UiSafe.Handler((_, _) => OnCaretMoved(), "editor caret");
        _editor.TextArea.SelectionChanged += UiSafe.Handler((_, _) => SelectionChanged?.Invoke(this, EventArgs.Empty), "editor selection");
        _editor.TextArea.TextView.ScrollOffsetChanged += UiSafe.Handler((_, _) => HideHover(), "editor scroll");
        AddHandler(KeyDownEvent, UiSafe.Handler<KeyEventArgs>((_, e) => OnPreviewKeyDown(e), "editor key"), RoutingStrategies.Tunnel);
        AddHandler(LostFocusEvent, UiSafe.Handler<RoutedEventArgs>((_, _) => _heldKey = null, "editor focus"), RoutingStrategies.Bubble, true);
        AddHandler(KeyUpEvent, UiSafe.Handler<KeyEventArgs>((_, e) => { if (e.Key == Key.S) _ctrlSDown = false; if (e.Key == _heldKey) _heldKey = null; }, "editor key up"), RoutingStrategies.Tunnel);
        _editor.TextArea.AddHandler(TextInputEvent, UiSafe.Handler<TextInputEventArgs>((_, e) => OnPreviewTextInput(e), "editor text input"), RoutingStrategies.Tunnel);
        _editor.TextArea.TextEntered += UiSafe.Handler<TextInputEventArgs>((_, e) => OnTextEntered(e), "editor text entered");
        _editor.TextArea.AddHandler(PointerPressedEvent, UiSafe.Handler<PointerPressedEventArgs>((_, e) => OnPreviewPointerPressed(e), "editor click"), RoutingStrategies.Tunnel);
        _editor.AddHandler(PointerWheelChangedEvent, UiSafe.Handler<PointerWheelEventArgs>((_, e) => OnPreviewWheel(e), "editor wheel"), RoutingStrategies.Tunnel);
        _editor.TextArea.TextView.PointerMoved += UiSafe.Handler<PointerEventArgs>((_, e) => OnHoverMoved(e), "editor hover");
        _editor.TextArea.TextView.PointerExited += UiSafe.Handler<PointerEventArgs>((_, _) => HideHover(), "editor hover leave");
        InitLink();
    }

    /// <summary>The program's services; changing them applies their options.</summary>
    public AppServices? Services
    {
        get => _services;
        set
        {
            if (ReferenceEquals(_services, value)) return;
            Detach();
            _services = value;
            if (VisualRoot is not null) Attach();
        }
    }

    /// <summary>What the editor edits.</summary>
    public ScriptEditorMode Mode
    {
        get => _mode;
        set
        {
            if (_mode == value) return;
            _mode = value;
            ApplyOptions();
        }
    }

    /// <summary>The AvaloniaEdit editor inside.</summary>
    public TextEditor Editor => _editor;

    /// <summary>The text.</summary>
    public string Text
    {
        get => _editor.Document.Text;
        set => SetContent(value);
    }

    /// <summary>The selected text, or empty.</summary>
    public string SelectedText => _editor.TextArea.Selection.IsEmpty ? string.Empty : _editor.SelectedText;

    /// <summary>Whether the text cannot be changed.</summary>
    public bool IsReadOnly
    {
        get => _editor.IsReadOnly;
        set => _editor.IsReadOnly = value;
    }

    /// <summary>Whether the text is 1 MiB or more: no highlighting, bracket matching, completion or analysis.</summary>
    public bool IsLargeContent => _largeContent;

    /// <summary>The 1-based line of the caret.</summary>
    public int CaretLine => _editor.TextArea.Caret.Line;

    /// <summary>The diagnostics shown.</summary>
    public IReadOnlyList<Diagnostic> Diagnostics => _diagnostics;

    /// <summary>The online players offered inside string literals (the session's player list), or null.</summary>
    public Func<IReadOnlyList<OnlinePlayer>>? PlayerSource { get; set; }

    /// <summary>The lines tinted as changed against the server's text, or null.</summary>
    public ChangedLines? ChangedLines
    {
        get => _changedRenderer.Lines;
        set
        {
            if (_changedRenderer.Lines == value) return;
            _changedRenderer.Lines = value;
            _editor.TextArea.TextView.InvalidateLayer(AvaloniaEdit.Rendering.KnownLayer.Background);
        }
    }

    /// <summary>Raised after every change of the text (typing, <see cref="SetContent"/>, <see cref="ReplaceText"/>).</summary>
    public event EventHandler? TextChanged;

    /// <summary>Raised when the user asks to save (Ctrl+S, once per key press).</summary>
    public event EventHandler? SaveRequested;

    /// <summary>Raised when the caret moved to another line (the "Line: N" label).</summary>
    public event EventHandler? CaretLineChanged;

    /// <summary>Raised when the selection changed.</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>Raised when new diagnostics are shown.</summary>
    public event EventHandler? DiagnosticsChanged;

    internal ObservableCollection<CompletionRow> CompletionRows { get; } = [];

    internal bool IsCompletionOpen => _completionPopup.IsOpen;

    internal CompletionResult? Completion => _completion;

    internal ListBox CompletionList => _completionList;

    internal string CompletionPreviewText => _completionView.PreviewText;

    internal bool IsHoverOpen => _hoverPopup.IsOpen;

    internal string HoverText => _hover.PlainText;

    internal HoverRenderer Hover => _hover;

    internal bool IsSignatureOpen => _signaturePopup.IsOpen;

    internal string SignatureText => HoverRenderer.TextOf(_signatureText);

    internal IHighlightingDefinition? HighlightingDefinition => _editor.SyntaxHighlighting;

    internal SyntaxTheme? SyntaxThemeInUse => _theme;

    internal MinimapView Minimap => _minimap;

    internal FoldingController Folding => _folding;

    internal MultiCaret Carets => _carets;

    internal bool IsFindOpen => _findBar.IsVisible;

    internal bool IsReplaceOpen => _findBar.IsVisible && _replaceBox.IsVisible;

    internal bool IsGoToLineOpen => _goToBar.IsVisible;

    internal TextBox FindBox => _findBox;

    internal TextBox ReplaceBox => _replaceBox;

    internal TextBox LineBox => _lineBox;

    internal string FindStatus => _findStatus.Text ?? string.Empty;

    internal int FontPoints => _zoomPoints ?? _services?.Options.Current.ScriptFontSize ?? 10;

    internal bool BracketsEnabled { get; private set; }

    internal (int Open, int Close)? BracketPair => _bracketRenderer.Pair;

    /// <summary>
    /// Shows a text as opened: not undoable, the undo history is cleared, the caret goes to the start. A text of 1 MiB or more switches
    /// to the large-text mode.
    /// </summary>
    /// <param name="text">The text.</param>
    public void SetContent(string? text)
    {
        string value = text ?? string.Empty;
        _settingContent = true;
        try
        {
            _carets.Clear();
            _vim?.Reset();
            HidePopups();
            _largeContent = EditorLimits.IsLargeContent(value);
            _diagnostics = Array.Empty<Diagnostic>();
            _diagnosticsRenderer.Diagnostics = _diagnostics;
            _minimap.Diagnostics = _diagnostics;
            _symbols = LocalSymbols.Empty;
            ForgetAnalysis();
            _editor.Document.Text = value;
            _editor.Document.UndoStack.ClearAll();
            _editor.TextArea.ClearSelection();
            _editor.CaretOffset = 0;
            _editor.ScrollToHome();
        }
        finally
        {
            _settingContent = false;
        }
        ApplyOptions();
        TextChanged?.Invoke(this, EventArgs.Empty);
        DiagnosticsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Replaces the whole text as one undo step; the caret stays at the same offset (clamped).</summary>
    /// <param name="text">The new text.</param>
    /// <returns>Whether the text changed.</returns>
    public bool ReplaceText(string? text)
    {
        string value = text ?? string.Empty;
        TextDocument document = _editor.Document;
        if (string.Equals(document.Text, value, StringComparison.Ordinal)) return false;
        int caret = _editor.CaretOffset;
        _carets.Clear();
        document.Replace(0, document.TextLength, value);
        _editor.CaretOffset = Math.Clamp(caret, 0, document.TextLength);
        if (!_largeContent && EditorLimits.IsLargeContent(value))
        {
            _largeContent = true;
            ApplyOptions();
        }
        return true;
    }

    /// <summary>Formats the text (the Format button): comments removed and re-indented as the options say, as one undo step.</summary>
    public void Format()
    {
        if (IsReadOnly) return;
        RcOptions options = _services?.Options.Current ?? RcOptions.Defaults;
        var formatter = new FormatterOptions
        {
            IndentWidth = options.FormatIndentWidth,
            UseTabs = options.FormatUseTabs,
            TrimTrailingWhitespace = options.FormatTrimTrailing,
            RemoveLineComments = options.RemoveLineComments,
            RemoveBlockComments = options.RemoveBlockComments,
            PreserveClientside = options.PreserveClientside,
        };
        ReplaceText(Gs2Formatter.Format(Text, formatter));
    }

    /// <summary>Selects a range and scrolls to it.</summary>
    /// <param name="start">The start offset.</param>
    /// <param name="length">The length.</param>
    public void Select(int start, int length)
    {
        int textLength = _editor.Document.TextLength;
        start = Math.Clamp(start, 0, textLength);
        length = Math.Clamp(length, 0, textLength - start);
        _folding.Reveal(start);
        _folding.Reveal(start + length);
        _editor.Select(start, length);
        _editor.CaretOffset = start + length;
        _vim?.OnShown();
        TextLocation location = _editor.Document.GetLocation(start);
        _editor.ScrollTo(location.Line, location.Column);
    }

    /// <summary>Shows the find bar (Ctrl+F) or the find and replace bar (Ctrl+H).</summary>
    /// <param name="replace">Whether replacing is shown.</param>
    public void ShowFind(bool replace)
    {
        _goToBar.IsVisible = false;
        _findBar.IsVisible = true;
        _replaceLabel.IsVisible = replace;
        _replaceBox.IsVisible = replace;
        _replaceButton.IsVisible = replace;
        _replaceAllButton.IsVisible = replace;
        _findStatus.Text = string.Empty;
        string selected = SelectedText;
        if (selected.Length > 0 && !selected.Contains('\n')) _findBox.Text = selected;
        else if (string.IsNullOrEmpty(_findBox.Text) && s_lastFind.Length > 0) _findBox.Text = s_lastFind;
        _findBox.Focus();
        _findBox.SelectAll();
    }

    /// <summary>Hides the find bar.</summary>
    public void HideFind()
    {
        _findBar.IsVisible = false;
        _editor.TextArea.Focus();
    }

    /// <summary>Finds the next (or previous) match of the find bar's text, selects it and scrolls to it.</summary>
    /// <param name="backwards">Search backwards.</param>
    /// <returns>Whether a match was found.</returns>
    public bool FindNext(bool backwards = false)
    {
        string query = _findBox.Text ?? string.Empty;
        if (query.Length == 0) return false;
        s_lastFind = query;
        string text = Text;
        int start = _editor.SelectionStart;
        int end = start + _editor.SelectionLength;
        TextRange? found = backwards ? TextSearch.FindPrevious(text, query, start, FindOptions()) : TextSearch.FindNext(text, query, end, FindOptions());
        if (found is not { } range)
        {
            _findStatus.Text = "Not found";
            return false;
        }
        _findStatus.Text = string.Empty;
        Select(range.Start, range.Length);
        return true;
    }

    /// <summary>The Replace button: replaces the selected match (or finds one first), then finds the next.</summary>
    /// <returns>Whether something was replaced.</returns>
    public bool ReplaceNext()
    {
        if (IsReadOnly) return false;
        string query = _findBox.Text ?? string.Empty;
        if (query.Length == 0) return false;
        s_lastFind = query;
        string text = Text;
        ReplaceResult result = TextSearch.Replace(text, query, _replaceBox.Text, new TextRange(_editor.SelectionStart, _editor.SelectionLength), FindOptions());
        if (result.Replaced is not { } replaced)
        {
            if (result.NextMatch is { } next) Select(next.Start, next.Length);
            else _findStatus.Text = "Not found";
            return false;
        }
        int removed = replaced.Length - (result.Text.Length - text.Length);
        _editor.Document.Replace(replaced.Start, removed, result.Text.Substring(replaced.Start, replaced.Length));
        if (result.NextMatch is { } match) Select(match.Start, match.Length);
        else _editor.CaretOffset = replaced.End;
        _findStatus.Text = string.Empty;
        return true;
    }

    /// <summary>The All button: replaces every match as one undo step.</summary>
    /// <returns>How many were replaced.</returns>
    public int ReplaceAll()
    {
        if (IsReadOnly) return 0;
        string query = _findBox.Text ?? string.Empty;
        if (query.Length == 0) return 0;
        s_lastFind = query;
        ReplaceAllResult result = TextSearch.ReplaceAll(Text, query, _replaceBox.Text, _editor.CaretOffset, FindOptions());
        if (result.Count > 0)
        {
            ReplaceText(result.Text);
            _editor.CaretOffset = Math.Clamp(result.Caret, 0, _editor.Document.TextLength);
        }
        _findStatus.Text = result.Count == 1 ? "1 replacement" : result.Count + " replacements";
        return result.Count;
    }

    /// <summary>Shows the go to line bar (Ctrl+G) with the current line.</summary>
    public void ShowGoToLine()
    {
        _findBar.IsVisible = false;
        _goToBar.IsVisible = true;
        _lineBox.Text = CaretLine.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _lineBox.Focus();
        _lineBox.SelectAll();
    }

    /// <summary>Puts the caret at the start of a line (clamped to the text) and scrolls there.</summary>
    /// <param name="line">The 1-based line.</param>
    public void GoToLine(int line)
    {
        TextDocument document = _editor.Document;
        int number = Math.Clamp(line, 1, Math.Max(1, document.LineCount));
        _editor.TextArea.ClearSelection();
        _folding.RevealLine(number);
        _editor.CaretOffset = document.GetLineByNumber(number).Offset;
        _editor.ScrollToLine(number);
        _editor.TextArea.Focus();
    }

    /// <summary>Opens the autocomplete list as Ctrl+Space does.</summary>
    public void RequestCompletion() => OpenCompletion(CompletionTrigger.UserRequested);

    /// <summary>Moves the caret.</summary>
    /// <param name="offset">The offset.</param>
    public void SetCaret(int offset)
    {
        int target = Math.Clamp(offset, 0, _editor.Document.TextLength);
        _folding.Reveal(target);
        _editor.TextArea.ClearSelection();
        _editor.CaretOffset = target;
    }

    /// <summary>Gives the keyboard focus to the text.</summary>
    public void FocusText() => _editor.TextArea.Focus();

    /// <summary>Accepts the selected autocomplete item.</summary>
    /// <returns>Whether one was inserted.</returns>
    internal bool AcceptCompletion()
    {
        if (!_completionPopup.IsOpen || _completion is null || _completionList.SelectedItem is not CompletionRow row) return false;
        if (_completionVersion != _version)
        {
            Propose(CompletionTrigger.UserRequested);
            if (_completion is null || _completionList.SelectedItem is not CompletionRow current) return false;
            row = current;
        }
        CompletionResult result = _completion!;
        HideCompletion();
        RecordUse(row.Item);
        _editor.Document.Replace(result.ReplaceStart, result.ReplaceLength, row.Item.InsertText);
        _editor.CaretOffset = Math.Clamp(result.ReplaceStart + row.Item.InsertText.Length, 0, _editor.Document.TextLength);
        _editor.TextArea.Focus();
        _vim?.OnCompleted();
        return true;
    }

    /// <summary>Shows the hover popover for an offset (what resting the pointer there shows).</summary>
    /// <param name="offset">The offset.</param>
    /// <returns>Whether something was shown.</returns>
    internal bool ShowHover(int offset)
    {
        if (_mode != ScriptEditorMode.Script || _largeContent) return false;
        bool lsp = _services?.Options.Current.Lsp ?? true;
        IntelligenceContext? context = UseHover ? ContextNow() : null;
        HoverContent? content = HoverInfo.At(Text, offset, _diagnostics, lsp ? ApiDefinitionCatalog.Current : null, lsp ? _symbols.Functions : null, context);
        if (content is null || content.Blocks.Count == 0)
        {
            HideHover();
            return false;
        }
        _hover.Render(content, HoverStyleNow());
        Place(_hoverPopup, content.WordStart, above: true);
        _hoverPopup.IsOpen = true;
        return true;
    }

    /// <summary>Recomputes the signature hint at the caret now.</summary>
    internal void UpdateSignature()
    {
        _signatureTimer.Stop();
        if (!CompletionEnabled || !_completionArmed)
        {
            _signaturePopup.IsOpen = false;
            return;
        }
        IntelligenceContext? context = UseSignature ? ContextNow() : null;
        SignatureHelpResult? help = SignatureHelp.At(Text, _editor.CaretOffset, ApiDefinitionCatalog.Current, _symbols.Functions, context);
        if (help is null || help.Parts.Count == 0)
        {
            _signaturePopup.IsOpen = false;
            return;
        }
        HoverStyle style = HoverStyleNow();
        _signatureText.Inlines = HoverRenderer.SignatureInlines(help.Parts, style);
        _signatureText.Foreground = style.Foreground;
        _signatureBack.Background = style.Background;
        Place(_signaturePopup, _editor.CaretOffset, above: true);
        _signaturePopup.IsOpen = true;
    }

    /// <summary>What the analysis runs, on a background task (tests hold it back to replace the text while it runs).</summary>
    internal Func<string, DiagnosticsOptions, IReadOnlyList<Diagnostic>> Analyzer { get; set; } = Gs2Diagnostics.Analyze;

    /// <summary>Runs the analysis now (tests and option changes); the result arrives on the UI thread.</summary>
    /// <returns>Completes when the result was applied or dropped.</returns>
    internal Task AnalyzeNowAsync()
    {
        _analysisTimer.Stop();
        return RunAnalysisAsync();
    }

    /// <summary>Extracts the local functions and identifiers now (with the rest of the analysis, which also does it).</summary>
    /// <returns>Completes when done.</returns>
    internal Task UpdateSymbolsNowAsync() => AnalyzeNowAsync();

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Attach();
        WatchLinkWindow();
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Detach();
        UnwatchLinkWindow();
        HidePopups();
        _analysisTimer.Stop();
        _classesTimer.Stop();
        CancelAnalysis();
        _completionTimer.Stop();
        _hoverTimer.Stop();
        _signatureTimer.Stop();
        _foldTimer.Stop();
    }

    // ---- options and theme -------------------------------------------------------------------------------------------------

    private bool CompletionEnabled => _mode == ScriptEditorMode.Script && !_largeContent && (_services?.Options.Current.Lsp ?? false);

    private bool FoldingEnabled => _mode == ScriptEditorMode.Script && !_largeContent && !_shutDown && (_services?.Options.Current.ScriptFolding ?? false);

    private bool DiagnosticsEnabled => _mode == ScriptEditorMode.Script && !_largeContent && (_services?.Options.Current.ScriptDiagnostics ?? false);

    private void Attach()
    {
        if (_attached || _services is null || _shutDown) return;
        _attached = true;
        SubscribeClasses();
        _services.Options.Changed += OnOptionsChanged;
        _services.Theme.Changed += OnThemeChanged;
        ApiDefinitionCatalog.Loaded += OnApiLoaded;
        ApiDefinitionCatalog.Ensure(_services);
        ApplyOptions();
    }

    private void Detach()
    {
        UnsubscribeClasses();
        if (!_attached || _services is null) return;
        _attached = false;
        _services.Options.Changed -= OnOptionsChanged;
        _services.Theme.Changed -= OnThemeChanged;
        ApiDefinitionCatalog.Loaded -= OnApiLoaded;
    }

    private void OnOptionsChanged(object? sender, OptionsChangedEventArgs e) => UiSafe.Run(() =>
    {
        if (_services is not null) ApiDefinitionCatalog.Ensure(_services);
        ApplyOptions();
    }, "editor options");

    private void OnThemeChanged(object? sender, EventArgs e) => UiSafe.Run(ApplyOptions, "editor theme");

    private void OnApiLoaded(object? sender, EventArgs e) => UiSafe.Run(() =>
    {
        if (DiagnosticsEnabled) ScheduleAnalysis(EditorLimits.AnalysisDelayMilliseconds);
    }, "script API loaded");

    /// <summary>Applies the options and the syntax theme to the editor (C++ <c>applyEditorOptions</c>).</summary>
    internal void ApplyOptions()
    {
        HideLink();
        RcOptions options = _services?.Options.Current ?? RcOptions.Defaults;
        string specs = _services?.Paths.AssetDirectory("language-specs", SyntaxThemeLoader.SchemeFileName(SyntaxThemeLoader.SchemeIdForTheme(EditorTheme.ThemeNameFor(options)))) ?? string.Empty;
        SyntaxTheme theme = _services is null ? SyntaxThemeLoader.Classic : EditorTheme.For(options, specs);
        _theme = theme;
        HighlightingLanguage language = _mode switch { ScriptEditorMode.Script => HighlightingLanguage.\u0047raal, ScriptEditorMode.Configuration => HighlightingLanguage.Ini, _ => HighlightingLanguage.None };
        _editor.SyntaxHighlighting = options.SyntaxHighlighting && !_largeContent ? EditorTheme.Definition(language, theme) : null;
        _editor.Background = EditorTheme.Brush(theme.Background, Colors.White);
        _editor.Foreground = EditorTheme.Brush(theme.Foreground, Colors.Black);
        _editor.LineNumbersForeground = EditorTheme.Brush(theme.LineNumbersForeground, Color.FromArgb(150, 128, 128, 128));
        _editor.TextArea.SelectionBrush = EditorTheme.Brush(theme.SelectionBackground, Color.FromArgb(110, 80, 130, 220));
        if (theme.SelectionForeground is { } selectionForeground) _editor.TextArea.SelectionForeground = EditorTheme.Brush(selectionForeground, Colors.White);
        _editor.TextArea.CaretBrush = EditorTheme.Brush(theme.Caret ?? theme.Foreground, Colors.Black);
        _editor.TextArea.TextView.CurrentLineBackground = EditorTheme.Brush(theme.CurrentLineBackground, Color.FromArgb(24, 128, 128, 128));
        _editor.TextArea.TextView.CurrentLineBorder = null;
        _hintGenerator.ApplyTheme(theme);
        _bracketRenderer.Brush = EditorTheme.Brush(theme.BracketMatchBackground, Color.FromArgb(80, 128, 160, 255));
        _caretRenderer.CaretPen = new Pen(_editor.TextArea.CaretBrush, 1.5);
        _selectionRenderer.SelectionBrush = _editor.TextArea.SelectionBrush;
        _minimap.Background = _editor.Background;
        _minimap.LineBrush = new SolidColorBrush(EditorTheme.ToColor(theme.Foreground), 0.45);
        _minimap.StripBrush = new SolidColorBrush(EditorTheme.ToColor(theme.Foreground), 0.15);
        ApplyMinimapColors(theme);
        _editor.ShowLineNumbers = options.ShowLineNumbers;
        _changedRenderer.Enabled = options.HighlightChanges;
        _editor.TextArea.TextView.InvalidateLayer(AvaloniaEdit.Rendering.KnownLayer.Background);
        _editor.Options.IndentationSize = Math.Max(1, options.ScriptTabWidth);
        _editor.Options.ConvertTabsToSpaces = !options.ScriptUseTabs;
        _editor.TextArea.IndentationStrategy = options.AutoIndenting ? new DefaultIndentationStrategy() : null;
        _editor.FontFamily = ThemeFonts.FromOption(options.ScriptFontFamily);
        _editor.FontSize = ThemeFonts.PointsToPixels(_zoomPoints ?? Math.Max(6, options.ScriptFontSize));
        _minimap.IsVisible = options.Minimap;
        ApplyFolding(theme);
        ApplyKeymap(options);
        BracketsEnabled = options.ShowBrackets && !_largeContent;
        if (!BracketsEnabled && _bracketRenderer.Clear()) _editor.TextArea.TextView.InvalidateLayer(AvaloniaEdit.Rendering.KnownLayer.Selection);
        if (!CompletionEnabled) HidePopups();
        if (!UseUsages) _usages.Hide();
        ApplyParameterHintsOption();
        if (UseClasses) SubscribeClasses();
        else UnsubscribeClasses();
        if (!DiagnosticsEnabled) ClearDiagnostics();
        if (DiagnosticsEnabled || CompletionEnabled) ScheduleAnalysis(EditorLimits.AnalysisDelayMilliseconds);
        _minimap.Refresh();
        if (_hoverPopup.IsOpen) _hover.Restyle(HoverStyleNow());
        RestyleCompletion();
        if (_signaturePopup.IsOpen) UpdateSignature();
    }

    // ---- changes ---------------------------------------------------------------------------------------------------------

    private void OnDocumentChanged(DocumentChangeEventArgs e)
    {
        _version++;
        _minimap.Refresh(_editor.Document.GetLineByOffset(Math.Clamp(e.Offset, 0, _editor.Document.TextLength)).LineNumber);
        HideLink();
        if (_settingContent) return;
        if (_folding.Enabled) RestartFolds();
        if (!_largeContent && e.InsertionLength >= EditorLimits.LargeContentBytes / 2 && EditorLimits.IsLargeContent(_editor.Document.Text))
        {
            _largeContent = true;
            ApplyOptions();
        }
        _pendingBulkBytes += e.InsertionLength;
        if (e.InsertionLength > 0) _pendingBulkLines += CountLines(e.InsertedText.Text);
        bool bulk = _pendingBulkBytes >= EditorLimits.BulkInsertBytes || _pendingBulkLines >= EditorLimits.BulkInsertLines;
        // An analysis still running is for an older text: it is told to stop (its result would be dropped anyway).
        CancelAnalysis();
        if (_usages.IsOpen) _usages.Hide();
        if (DiagnosticsEnabled || CompletionEnabled) ScheduleAnalysis(bulk ? EditorLimits.BulkInsertResumeMilliseconds : EditorLimits.AnalysisDelayMilliseconds);
        if (CompletionEnabled && _completionArmed) RestartSignature();
        if (_carets.Count > 0) _editor.TextArea.TextView.InvalidateLayer(AvaloniaEdit.Rendering.KnownLayer.Caret);
        TextChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnCaretMoved()
    {
        int line = CaretLine;
        if (line != _lastLine)
        {
            _lastLine = line;
            CaretLineChanged?.Invoke(this, EventArgs.Empty);
        }
        if (BracketsEnabled && _bracketRenderer.Update(_editor.Document, _editor.CaretOffset))
            _editor.TextArea.TextView.InvalidateLayer(AvaloniaEdit.Rendering.KnownLayer.Selection);
        if (_completionArmed && CompletionEnabled) RestartSignature();
        if (_completionPopup.IsOpen && _completion is { } result)
        {
            int caret = _editor.CaretOffset;
            if (caret < result.ReplaceStart || caret > result.ReplaceStart + result.ReplaceLength + 1) HideCompletion();
        }
    }

    // The minimap is drawn in the colours of the highlighting when a script is highlighted; otherwise (highlighting off, a large text, a
    // configuration text) its bars are grey.
    private void ApplyMinimapColors(SyntaxTheme theme)
    {
        if (_mode != ScriptEditorMode.Script || _editor.SyntaxHighlighting is null)
        {
            _minimap.SyntaxColors = null;
            return;
        }
        Color plain = EditorTheme.ToColor(theme.Foreground);
        _minimap.SyntaxColors = color => color?.Foreground?.GetColor(null) ?? plain;
    }

    // ---- code folding -----------------------------------------------------------------------------------------------------

    /// <summary>How long after the last change the blocks of the script are read again.</summary>
    internal const int FoldDelayMilliseconds = 250;

    // Folding is on for a script of normal size when the option is on; otherwise the manager and the margin are gone.
    private void ApplyFolding(SyntaxTheme theme)
    {
        bool enabled = FoldingEnabled;
        _folding.Enabled = enabled;
        if (!enabled)
        {
            _foldTimer.Stop();
            return;
        }
        _folding.ApplyTheme(theme);
        _folding.Update(_editor.Document.Text);
    }

    private void RestartFolds()
    {
        _foldTimer.Stop();
        _foldTimer.Start();
    }

    private void UpdateFolds()
    {
        if (_shutDown || !FoldingEnabled) return;
        _folding.Update(_editor.Document.Text);
    }

    /// <summary>Reads the blocks of the script again now (tests; typing waits for <see cref="FoldDelayMilliseconds"/>).</summary>
    internal void UpdateFoldsNow()
    {
        _foldTimer.Stop();
        UpdateFolds();
    }

    private void RestartSignature()
    {
        _signatureTimer.Stop();
        _signatureTimer.Start();
    }

    private static int CountLines(string text)
    {
        int count = 0;
        foreach (char c in text) if (c == '\n') count++;
        return count;
    }

    // ---- analysis --------------------------------------------------------------------------------------------------------

    private void ScheduleAnalysis(int milliseconds)
    {
        _analysisTimer.Stop();
        _analysisTimer.Interval = TimeSpan.FromMilliseconds(milliseconds);
        _analysisTimer.Start();
    }

    private void RunAnalysis() => UiSafe.Fire(RunAnalysisAsync, "script analysis");

    private void ClearDiagnostics()
    {
        _analysisTimer.Stop();
        if (_diagnostics.Count == 0) return;
        _version++;
        _diagnostics = Array.Empty<Diagnostic>();
        _diagnosticsRenderer.Diagnostics = _diagnostics;
        _minimap.Diagnostics = _diagnostics;
        _editor.TextArea.TextView.InvalidateLayer(AvaloniaEdit.Rendering.KnownLayer.Selection);
        DiagnosticsChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---- completion ------------------------------------------------------------------------------------------------------

    private void OpenCompletion(CompletionTrigger trigger)
    {
        _completionTimer.Stop();
        bool dot = _dotPending;
        _dotPending = false;
        if (!CompletionEnabled || IsReadOnly) return;
        if (dot) ProposeAfterDot();
        // Ctrl+Space (the only way a UserRequested trigger reaches here) is an explicit request: it may build a larger model now.
        else Propose(trigger, explicitRequest: trigger == CompletionTrigger.UserRequested);
    }

    // explicitRequest: the user asked (Ctrl+Space): the model of a text up to ExplicitModelCharacters may be built now on the UI
    // thread; otherwise (typing, a change of the classes) only up to TypingModelCharacters.
    private void Propose(CompletionTrigger trigger, bool explicitRequest = false)
    {
        string text = Text;
        var engine = new CompletionEngine(ApiDefinitionCatalog.Current, _symbols.Functions.Count > 0 || _symbols.Identifiers.Count > 0 ? _symbols : null);
        IReadOnlyList<OnlinePlayer>? players = null;
        try
        {
            players = PlayerSource?.Invoke();
        }
        catch (Exception exception)
        {
            UiSafe.Log.Warn("The players for autocomplete could not be read.", exception);
        }
        IntelligenceContext? context = UseContext ? ContextNow(explicitRequest) : null;
        CompletionResult result = engine.Propose(text, _editor.CaretOffset, players, trigger, context);
        // Without a model of this text yet (a long script being analysed) the old proposals stand in; the model asks again.
        _completionWithoutModel = UseContext && context is null;
        ShowCompletion(result, trigger);
    }

    private void ShowCompletion(CompletionResult result, CompletionTrigger trigger)
    {
        _completion = result;
        _completionVersion = _version;
        _completionTrigger = trigger;
        bool details = UseDetails;
        CompletionRows.Clear();
        // The popup takes the look of the editor now (theme, font, zoom), then the rows: the marked characters are what was typed.
        _completionView.Apply(CompletionStyleNow());
        _completionView.ShowDetails = details;
        foreach (CompletionItem item in result.Items.Take(ScriptIntelligence.MaximumProposals)) CompletionRows.Add(new CompletionRow(item, details, result.Prefix));
        if (CompletionRows.Count == 0)
        {
            HideCompletion();
            return;
        }
        _completionList.SelectedIndex = 0;
        UpdatePreview();
        PlaceCompletion();
        _completionPopup.IsOpen = true;
    }

    private void HideCompletion()
    {
        _completionTimer.Stop();
        _completionPopup.IsOpen = false;
        _completion = null;
        CompletionRows.Clear();
    }

    private void UpdatePreview()
    {
        _completionView.Update();
    }

    private void MoveCompletion(int delta)
    {
        if (CompletionRows.Count == 0) return;
        int index = Math.Clamp(_completionList.SelectedIndex + delta, 0, CompletionRows.Count - 1);
        _completionList.SelectedIndex = index;
    }

    // The look of the popup now: the editor's theme, font and size (so it follows the zoom), made again only when one changed.
    private CompletionStyle CompletionStyleNow()
    {
        SyntaxTheme theme = _theme ?? SyntaxThemeLoader.Classic;
        if (_completionStyle is { } current && current.IsFor(theme, _editor.FontFamily, _editor.FontSize)) return current;
        return _completionStyle = CompletionStyle.From(theme, _editor.FontFamily, _editor.FontSize);
    }

    // The open list in the look of the editor as it is now (a theme, font or zoom change).
    private void RestyleCompletion() => _completionView.Apply(CompletionStyleNow());

    // ---- input ------------------------------------------------------------------------------------------------------------

    private void OnPreviewKeyDown(KeyEventArgs e)
    {
        bool control = (e.KeyModifiers & KeyModifiers.Control) != 0;
        bool alt = (e.KeyModifiers & KeyModifiers.Alt) != 0;
        bool shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        if (!IsHoverNeutral(e.Key)) HideHover();
        if (_usages.IsOpen && IsTextFocused() && _usages.HandleKey(e.Key))
        {
            e.Handled = true;
            return;
        }
        if (OnKeymapKey(e))
        {
            e.Handled = true;
            return;
        }
        if (IsTextFocused() && FoldingEnabled && OnFoldingKey(e, control, alt, shift)) return;
        if (e.Key == Key.F12 && !control && !alt && IsTextFocused() && (shift ? UseUsages : UseDefinition))
        {
            if (shift) ShowUsages();
            else GoToDefinition(_editor.CaretOffset);
            e.Handled = true;
            return;
        }
        if (_completionPopup.IsOpen)
        {
            switch (e.Key)
            {
                case Key.Down: MoveCompletion(1); e.Handled = true; return;
                case Key.Up: MoveCompletion(-1); e.Handled = true; return;
                case Key.PageDown: MoveCompletion(8); e.Handled = true; return;
                case Key.PageUp: MoveCompletion(-8); e.Handled = true; return;
                case Key.Enter or Key.Tab when !control && !alt: e.Handled = AcceptCompletion(); return;
                case Key.Escape: HideCompletion(); e.Handled = true; return;
            }
        }
        if (control && !alt)
        {
            switch (e.Key)
            {
                case Key.S:
                    e.Handled = true;
                    if (_ctrlSDown) return;
                    _ctrlSDown = true;
                    SaveRequested?.Invoke(this, EventArgs.Empty);
                    return;
                case Key.F: ShowFind(false); e.Handled = true; return;
                case Key.H: ShowFind(true); e.Handled = true; return;
                case Key.G: ShowGoToLine(); e.Handled = true; return;
                case Key.L when IsTextFocused(): SelectLine(); e.Handled = true; return;
                case Key.D when IsTextFocused(): _carets.SelectNextOccurrence(); e.Handled = true; return;
                case Key.Space when IsTextFocused():
                    AskForCompletion();
                    e.Handled = true;
                    return;
            }
        }
        if (!IsTextFocused()) return;
        if (control && alt && e.Key is Key.Up or Key.Down)
        {
            _carets.AddAdjacent(e.Key == Key.Down ? 1 : -1, shift);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape)
        {
            if (_signaturePopup.IsOpen) _signaturePopup.IsOpen = false;
            if (_carets.Count > 0) { _carets.Clear(); e.Handled = true; }
            return;
        }
        if (_carets.Count > 0 && !control && !alt && !IsReadOnly)
        {
            bool handled = e.Key switch
            {
                Key.Back => _carets.Replace(string.Empty, -1),
                Key.Delete => _carets.Replace(string.Empty, 1),
                Key.Enter => _carets.Replace("\n", 0),
                Key.Tab => _carets.Replace(_editor.Options.ConvertTabsToSpaces ? new string(' ', _editor.Options.IndentationSize) : "\t", 0),
                _ => false,
            };
            if (handled) { e.Handled = true; return; }
        }
        if (e.Key == Key.Home && !control && !(_services?.Options.Current.SmartHomeEnd ?? true))
        {
            DocumentLine line = _editor.Document.GetLineByOffset(_editor.CaretOffset);
            int anchor = _editor.TextArea.Selection.IsEmpty ? _editor.CaretOffset : (_editor.CaretOffset == _editor.SelectionStart ? _editor.SelectionStart + _editor.SelectionLength : _editor.SelectionStart);
            if (shift) _editor.TextArea.Selection = AvaloniaEdit.Editing.Selection.Create(_editor.TextArea, Math.Min(anchor, line.Offset), Math.Max(anchor, line.Offset));
            else _editor.TextArea.ClearSelection();
            _editor.CaretOffset = line.Offset;
            e.Handled = true;
        }
    }

    private void AskForCompletion()
    {
        _completionArmed = true;
        OpenCompletion(CompletionTrigger.UserRequested);
    }

    // Alt+0 folds every block and Alt+Shift+0 opens them; Ctrl+Shift+[ folds the block at the caret and Ctrl+Shift+] opens it.
    private bool OnFoldingKey(KeyEventArgs e, bool control, bool alt, bool shift)
    {
        if (alt && !control && e.Key == Key.D0)
        {
            if (shift) _folding.UnfoldAll();
            else _folding.FoldAll();
        }
        else if (control && shift && !alt && e.Key == Key.OemOpenBrackets) _folding.FoldAt(_editor.CaretOffset);
        else if (control && shift && !alt && e.Key == Key.OemCloseBrackets) _folding.UnfoldAt(_editor.CaretOffset);
        else return false;
        // The lines under the caret moved: a list, hint or hover placed at the old place would now cover other text.
        HidePopups();
        e.Handled = true;
        return true;
    }

    private void OnPreviewTextInput(TextInputEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Text)) return;
        if (_vim is not null && _vim.OnText(e.Text))
        {
            e.Handled = true;
            return;
        }
        if (IsReadOnly) return;
        if (_carets.Count > 0)
        {
            _carets.Replace(e.Text, 0);
            e.Handled = true;
        }
    }

    private void OnTextEntered(TextInputEventArgs e)
    {
        string text = e.Text ?? string.Empty;
        if (text.Length == 0 || !CompletionEnabled) return;
        bool printable = text.All(c => !char.IsControl(c));
        if (printable) _completionArmed = true;
        bool identifier = text.All(c => char.IsLetterOrDigit(c) || c == '_' || c == '$');
        if (_completionPopup.IsOpen)
        {
            if (identifier)
            {
                Propose(CompletionTrigger.Interactive);
                return;
            }
            // Any other character ends the list; what it starts (members after "." or "::", the signature after "(" or ",")
            // follows as when no list was open.
            HideCompletion();
        }
        // A dot (or the second colon of "::") opens the members of what is before it, when the completion by context knows them.
        _dotPending = printable && IsMemberTrigger(text) && UseContext;
        if (_dotPending)
        {
            _completionTimer.Stop();
            _completionTimer.Start();
            RestartSignature();
            return;
        }
        if (identifier && printable)
        {
            _completionTimer.Stop();
            _completionTimer.Start();
        }
        RestartSignature();
    }

    // Whether the text just typed ends with a dot, or with the second colon of "::".
    private bool IsMemberTrigger(string typed)
    {
        if (typed.EndsWith('.')) return true;
        if (!typed.EndsWith(':')) return false;
        int caret = _editor.CaretOffset;
        TextDocument document = _editor.Document;
        return caret >= 2 && caret <= document.TextLength && document.GetCharAt(caret - 1) == ':' && document.GetCharAt(caret - 2) == ':';
    }

    private void OnPreviewPointerPressed(PointerPressedEventArgs e)
    {
        HideHover();
        PointerPoint point = e.GetCurrentPoint(_editor.TextArea.TextView);
        if (!point.Properties.IsLeftButtonPressed) return;
        if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt)) == KeyModifiers.Control && UseDefinition && OffsetAt(point.Position) is { } target)
        {
            // Ctrl+click: go to the definition of what is clicked (the caret goes there first, as a click puts it).
            _carets.Clear();
            if (_completionPopup.IsOpen) HideCompletion();
            SetCaret(target);
            _editor.TextArea.Focus();
            GoToDefinition(target);
            e.Handled = true;
            return;
        }
        if ((e.KeyModifiers & KeyModifiers.Alt) == 0)
        {
            _carets.Clear();
            if (_completionPopup.IsOpen) HideCompletion();
            return;
        }
        int? offset = OffsetAt(point.Position);
        if (offset is not { } value) return;
        if ((e.KeyModifiers & KeyModifiers.Shift) != 0 && _carets.Count > 0) _carets.MoveLast(value);
        else _carets.Add(value, value);
        e.Handled = true;
    }

    private void OnPreviewWheel(PointerWheelEventArgs e)
    {
        HideHover();
        if ((e.KeyModifiers & KeyModifiers.Control) == 0) return;
        int change = e.Delta.Y > 0 ? 1 : e.Delta.Y < 0 ? -1 : 0;
        e.Handled = true;
        if (change != 0) Zoom(change);
    }

    /// <summary>Changes the font size by points (Ctrl+wheel), between 6 and 48; not saved.</summary>
    /// <param name="change">The change.</param>
    internal void Zoom(int change)
    {
        _zoomPoints = Math.Clamp(FontPoints + change, 6, 48);
        _editor.FontSize = ThemeFonts.PointsToPixels(_zoomPoints.Value);
        RestyleCompletion();
    }

    private void SelectLine()
    {
        DocumentLine line = _editor.Document.GetLineByOffset(_editor.CaretOffset);
        _editor.Select(line.Offset, line.Length);
    }

    private bool IsTextFocused() => _editor.TextArea.IsKeyboardFocusWithin || _editor.IsKeyboardFocusWithin || TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is null;

    private static bool IsHoverNeutral(Key key) => key is Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt;

    // ---- hover -----------------------------------------------------------------------------------------------------------

    private void OnHoverMoved(PointerEventArgs e)
    {
        if (_mode != ScriptEditorMode.Script) return;
        PointerPoint point = e.GetCurrentPoint(_editor.TextArea.TextView);
        if (point.Properties.IsLeftButtonPressed || point.Properties.IsRightButtonPressed) return;
        if (_hoverPopup.IsOpen && Math.Abs(point.Position.X - _hoverPoint.X) + Math.Abs(point.Position.Y - _hoverPoint.Y) < 3) return;
        HideHover();
        _hoverPoint = point.Position;
        _hoverTimer.Start();
    }

    private void ShowHoverAtPointer()
    {
        _hoverTimer.Stop();
        if (OffsetAt(_hoverPoint) is { } offset) ShowHover(offset);
    }

    private void HideHover()
    {
        _hoverTimer.Stop();
        if (_hoverPopup.IsOpen) _hoverPopup.IsOpen = false;
    }

    private int? OffsetAt(Point point)
    {
        var textView = _editor.TextArea.TextView;
        TextViewPosition? position = textView.GetPosition(point + textView.ScrollOffset);
        if (position is not { } value) return null;
        return _editor.Document.GetOffset(value.Location);
    }

    // ---- popups ----------------------------------------------------------------------------------------------------------

    internal void HidePopups()
    {
        HideCompletion();
        HideHover();
        _signaturePopup.IsOpen = false;
        _usages.Hide();
    }

    private Rect Place(Popup popup, int offset, bool above)
    {
        var textView = _editor.TextArea.TextView;
        Rect rect;
        try
        {
            TextLocation location = _editor.Document.GetLocation(Math.Clamp(offset, 0, _editor.Document.TextLength));
            var position = new TextViewPosition(location);
            Point top = textView.GetVisualPosition(position, AvaloniaEdit.Rendering.VisualYPosition.LineTop) - textView.ScrollOffset;
            Point bottom = textView.GetVisualPosition(position, AvaloniaEdit.Rendering.VisualYPosition.LineBottom) - textView.ScrollOffset;
            rect = new Rect(top.X, top.Y, 1, Math.Max(1, bottom.Y - top.Y));
            if (double.IsNaN(rect.X) || double.IsNaN(rect.Y)) rect = new Rect(0, 0, 1, 1);
        }
        catch (InvalidOperationException)
        {
            rect = new Rect(0, 0, 1, 1);
        }
        popup.PlacementTarget = textView;
        popup.Placement = PlacementMode.AnchorAndGravity;
        popup.PlacementRect = rect;
        popup.PlacementAnchor = above ? PopupAnchor.TopLeft : PopupAnchor.BottomLeft;
        popup.PlacementGravity = above ? PopupGravity.TopRight : PopupGravity.BottomRight;
        return rect;
    }

    // The completion list goes below the caret line, or above it when there is more room there and the list does not fit below, and
    // it is made no taller than the room (the strip under the rows is kept, the list gets shorter): it never covers the caret line.
    private void PlaceCompletion()
    {
        CompletionStyle style = CompletionStyleNow();
        var textView = _editor.TextArea.TextView;
        bool above = false;
        double room = double.PositiveInfinity;
        Rect line = Place(_completionPopup, _editor.CaretOffset, above: false);
        if (TopLevel.GetTopLevel(textView) is { } top && textView.TranslatePoint(line.TopLeft, top) is { } topLeft)
        {
            const double margin = 4;
            double strip = _completionView.ShowDetails ? style.DetailsSize * 1.35 * 5 + 13 : 0;
            double below = top.ClientSize.Height - (topLeft.Y + line.Height) - margin;
            double over = topLeft.Y - margin;
            double wanted = Math.Min(CompletionRows.Count, CompletionStyle.VisibleRows) * style.RowHeight + strip + 2;
            above = below < wanted && over > below;
            room = Math.Max(above ? over : below, 3 * style.RowHeight + strip + 2);
        }

        _completionView.MaxHeight = room;
        if (above) Place(_completionPopup, _editor.CaretOffset, above: true);
    }

    // The hover's colours: the editor's theme, highlighting and font as they are now.
    private HoverStyle HoverStyleNow() => HoverStyle.From(_theme ?? SyntaxThemeLoader.Classic,
        _mode == ScriptEditorMode.Script ? _editor.SyntaxHighlighting : null, _editor.FontFamily, _editor.FontSize);

    private static Popup MakePopup(string name, Control content) => new()
    {
        Name = name,
        IsLightDismissEnabled = false,
        Focusable = false,
        Child = new Border
        {
            Child = content,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            [!Border.BackgroundProperty] = new DynamicResourceExtension(ThemeKeys.SurfaceBrush),
            [!Border.BorderBrushProperty] = new DynamicResourceExtension(ThemeKeys.BorderBrush),
            [!TextElement.ForegroundProperty] = new DynamicResourceExtension(ThemeKeys.TextBrush),
        },
    };

    // ---- find and go to line bars ------------------------------------------------------------------------------------------

    private FindOptions FindOptions() => new() { CaseSensitive = _caseSensitive.IsChecked == true, WholeWord = _wholeWord.IsChecked == true };

    private (Border, TextBox, TextBox, TextBlock, CheckBox, CheckBox, Button, Button, TextBlock) BuildFindBar()
    {
        var findBox = new TextBox { Name = "FindBox", MinWidth = 160 };
        var replaceBox = new TextBox { Name = "ReplaceBox", MinWidth = 160 };
        var replaceLabel = new TextBlock { Text = "Replace:", VerticalAlignment = VerticalAlignment.Center };
        var wholeWord = new CheckBox { Name = "FullWords", Content = "Full words only" };
        var caseSensitive = new CheckBox { Name = "CaseSensitive", Content = "Case sensitive" };
        var close = new Button { Name = "FindCloseButton", Content = "Close" };
        var previous = new Button { Name = "FindPrevButton", Content = "Prev" };
        var next = new Button { Name = "FindNextButton", Content = "Next" };
        var replace = new Button { Name = "ReplaceButton", Content = "Replace" };
        var all = new Button { Name = "ReplaceAllButton", Content = "All" };
        var status = new TextBlock { Name = "FindStatus", VerticalAlignment = VerticalAlignment.Center, Opacity = 0.8 };
        close.Click += UiSafe.Handler<RoutedEventArgs>((_, _) => HideFind(), "find close");
        previous.Click += UiSafe.Handler<RoutedEventArgs>((_, _) => FindNext(true), "find previous");
        next.Click += UiSafe.Handler<RoutedEventArgs>((_, _) => FindNext(), "find next");
        replace.Click += UiSafe.Handler<RoutedEventArgs>((_, _) => ReplaceNext(), "replace");
        all.Click += UiSafe.Handler<RoutedEventArgs>((_, _) => ReplaceAll(), "replace all");
        findBox.KeyDown += UiSafe.Handler<KeyEventArgs>((_, e) =>
        {
            if (e.Key == Key.Enter) { FindNext((e.KeyModifiers & KeyModifiers.Shift) != 0); e.Handled = true; }
            else if (e.Key == Key.Escape) { HideFind(); e.Handled = true; }
        }, "find key");
        replaceBox.KeyDown += UiSafe.Handler<KeyEventArgs>((_, e) =>
        {
            if (e.Key == Key.Enter) { ReplaceNext(); e.Handled = true; }
            else if (e.Key == Key.Escape) { HideFind(); e.Handled = true; }
        }, "replace key");
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto"), Margin = new Thickness(6, 4) };
        void Put(Control control, int row, int column, int span = 1)
        {
            Grid.SetRow(control, row);
            Grid.SetColumn(control, column);
            Grid.SetColumnSpan(control, span);
            grid.Children.Add(control);
        }
        Put(new TextBlock { Text = "Find:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) }, 0, 0);
        Put(findBox, 0, 1);
        replaceLabel.Margin = new Thickness(0, 4, 6, 0);
        replaceBox.Margin = new Thickness(0, 4, 0, 0);
        Put(replaceLabel, 1, 0);
        Put(replaceBox, 1, 1);
        Put(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(0, 4, 0, 0), Children = { wholeWord, caseSensitive, status } }, 2, 1);
        Put(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top, Children = { close, previous, next, replace, all } }, 0, 2);
        var bar = new Border
        {
            Name = "FindBar",
            IsVisible = false,
            Child = grid,
            BorderThickness = new Thickness(0, 0, 0, 1),
            [!Border.BackgroundProperty] = new DynamicResourceExtension(ThemeKeys.SurfaceBrush),
            [!Border.BorderBrushProperty] = new DynamicResourceExtension(ThemeKeys.BorderBrush),
        };
        return (bar, findBox, replaceBox, replaceLabel, wholeWord, caseSensitive, replace, all, status);
    }

    private (Border, TextBox) BuildGoToBar()
    {
        var box = new TextBox { Name = "LineBox", Width = 120 };
        var go = new Button { Name = "GoButton", Content = "Go" };
        var close = new Button { Name = "GoCloseButton", Content = "Close" };
        void Go()
        {
            int line = GoToLineParse(box.Text);
            _goToBar.IsVisible = false;
            GoToLine(line);
        }
        go.Click += UiSafe.Handler<RoutedEventArgs>((_, _) => Go(), "go to line");
        close.Click += UiSafe.Handler<RoutedEventArgs>((_, _) => { _goToBar.IsVisible = false; _editor.TextArea.Focus(); }, "go to line close");
        box.KeyDown += UiSafe.Handler<KeyEventArgs>((_, e) =>
        {
            if (e.Key == Key.Enter) { Go(); e.Handled = true; }
            else if (e.Key == Key.Escape) { _goToBar.IsVisible = false; _editor.TextArea.Focus(); e.Handled = true; }
        }, "go to line key");
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(6, 4),
            Children = { new TextBlock { Text = "Go to line:", VerticalAlignment = VerticalAlignment.Center }, box, go, close },
        };
        var bar = new Border
        {
            Name = "GoToLineBar",
            IsVisible = false,
            Child = panel,
            BorderThickness = new Thickness(0, 0, 0, 1),
            [!Border.BackgroundProperty] = new DynamicResourceExtension(ThemeKeys.SurfaceBrush),
            [!Border.BorderBrushProperty] = new DynamicResourceExtension(ThemeKeys.BorderBrush),
        };
        return (bar, box);
    }

    private int GoToLineParse(string? input) => GoToLine_Parse(input, _editor.Document.LineCount);

    private static int GoToLine_Parse(string? input, int lineCount) => RemoteControl.Scripting.GoToLine.Parse(input, lineCount);

    private DispatcherTimer Timer(int milliseconds, Action action, string context)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            UiSafe.Run(action, context);
        };
        return timer;
    }
}
