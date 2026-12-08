using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace RemoteControl.Ui.Common;

/// <summary>
/// Type-to-search for lists and trees (<c>TTreeSearch.h</c>: GTK's interactive search with a case-insensitive "contains" match).
/// Typing while a <see cref="ListBox"/>, <see cref="TreeView"/> or other <see cref="SelectingItemsControl"/> has
/// the focus shows a search box and selects the first item whose text contains what was typed (case ignored). Up and Down step through
/// the matches, Ctrl+F opens the box, and Escape, Enter, a click, leaving the list or the window, or <see cref="ResetDelay"/> without typing closes it. Text typed into a text box inside an item is left alone. For a tree, the expanded (visible) items are searched.
/// </summary>
/// <example>
/// <code>
/// Track(ListSearch.Attach(playerList, item =&gt; ((PlayerRow)item).Account));   // in a RcWindow
/// Track(ListSearch.Attach(fileTree));                                           // item.ToString()
/// </code>
/// </example>
public sealed class ListSearch : IDisposable
{
    private readonly SelectingItemsControl? _list;
    private readonly TreeView? _tree;
    private readonly Control _control;
    private readonly Func<object, string?> _textOf;
    private readonly DispatcherTimer _reset;
    private readonly Popup _popup;
    private readonly TextBlock _box;
    private Window? _window;
    private bool _disposed;

    private ListSearch(Control control, Func<object, string?>? textOf)
    {
        _control = control;
        _list = control as SelectingItemsControl;
        _tree = control as TreeView;
        _textOf = textOf ?? (item => item is ContentControl { Content: { } content } ? content.ToString() : item?.ToString());
        _reset = new DispatcherTimer { Interval = ResetDelay };
        _reset.Tick += (_, _) => Close();
        _box = new TextBlock { MinWidth = 140, TextTrimming = TextTrimming.CharacterEllipsis };
        var frame = new Border { Child = _box, Padding = new Thickness(8, 4), BorderThickness = new Thickness(1) };
        frame.Bind(Border.BackgroundProperty, frame.GetResourceObservable("RcSurfaceBrush"));
        frame.Bind(Border.BorderBrushProperty, frame.GetResourceObservable("RcAccentBrush"));
        _popup = new Popup { PlacementTarget = control, Placement = PlacementMode.AnchorAndGravity, PlacementAnchor = PopupAnchor.BottomRight, PlacementGravity = PopupGravity.TopLeft, IsHitTestVisible = false, Child = frame };
        ((ISetLogicalParent)_popup).SetParent(control);
        control.AddHandler(InputElement.TextInputEvent, OnTextInput, RoutingStrategies.Bubble);
        control.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        control.AddHandler(InputElement.PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        control.LostFocus += OnLostFocus;
        control.DetachedFromVisualTree += OnDetached;
    }

    /// <summary>How long a pause closes the search box.</summary>
    public static TimeSpan ResetDelay { get; } = TimeSpan.FromSeconds(5);

    /// <summary>Whether the search box is shown.</summary>
    public bool IsOpen => _popup.IsOpen;

    /// <summary>Shows the search box and restarts its timeout.</summary>
    public void Open()
    {
        if (_disposed) return;
        _box.Text = Query;
        if (TopLevel.GetTopLevel(_control) is not null) _popup.IsOpen = true;
        if (_window is null && TopLevel.GetTopLevel(_control) is Window window) (_window = window).Deactivated += OnDeactivated;
        _reset.Stop();
        _reset.Start();
    }

    /// <summary>Hides the search box and forgets what was typed.</summary>
    public void Close()
    {
        _reset.Stop();
        Query = string.Empty;
        _popup.IsOpen = false;
        if (_window is not null) _window.Deactivated -= OnDeactivated;
        _window = null;
    }

    /// <summary>What was typed so far.</summary>
    public string Query { get; private set; } = string.Empty;

    /// <summary>Adds type-to-search to a list (any <see cref="SelectingItemsControl"/>) or a <see cref="TreeView"/>.</summary>
    /// <param name="control">The list or tree.</param>
    /// <param name="textOf">The text of an item; by default a content control's content or the item's <c>ToString()</c>.</param>
    /// <returns>The behaviour; dispose it to remove it.</returns>
    public static ListSearch Attach(Control control, Func<object, string?>? textOf = null)
    {
        ArgumentNullException.ThrowIfNull(control);
        if (control is not (SelectingItemsControl or TreeView)) throw new ArgumentException("Type-to-search needs a list or a tree.", nameof(control));
        return new ListSearch(control, textOf);
    }

    /// <summary>Whether <paramref name="candidate"/> contains <paramref name="query"/>, case ignored (the C++ match).</summary>
    /// <param name="candidate">The item text.</param>
    /// <param name="query">What was typed.</param>
    /// <returns><c>true</c> on a match; an empty query matches everything.</returns>
    public static bool Matches(string? candidate, string? query) =>
        string.IsNullOrEmpty(query) || (candidate ?? string.Empty).Contains(query, StringComparison.OrdinalIgnoreCase);

    /// <summary>The index of the first text, from <paramref name="start"/> on and wrapping around, that contains <paramref name="query"/>.</summary>
    /// <param name="texts">The item texts in order.</param>
    /// <param name="start">Where to begin (the selected item; it is tried first).</param>
    /// <param name="query">What was typed.</param>
    /// <returns>The index, or -1.</returns>
    public static int FindNext(IReadOnlyList<string?> texts, int start, string query)
    {
        ArgumentNullException.ThrowIfNull(texts);
        if (texts.Count == 0 || string.IsNullOrEmpty(query)) return -1;
        int first = Math.Clamp(start, 0, texts.Count - 1);
        for (int step = 0; step < texts.Count; step++)
        {
            int index = (first + step) % texts.Count;
            if (Matches(texts[index], query)) return index;
        }
        return -1;
    }

    /// <summary>Searches for <paramref name="text"/> as if it had been typed after what was typed so far.</summary>
    /// <param name="text">The typed text.</param>
    /// <returns>Whether an item matched and was selected.</returns>
    public bool Type(string text)
    {
        if (_disposed || string.IsNullOrEmpty(text)) return false;
        Query += text;
        Open();
        return Search(0);
    }

    /// <summary>Removes the behaviour.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Close();
        _control.RemoveHandler(InputElement.TextInputEvent, OnTextInput);
        _control.RemoveHandler(InputElement.KeyDownEvent, OnKeyDown);
        _control.RemoveHandler(InputElement.PointerPressedEvent, OnPointerPressed);
        _control.LostFocus -= OnLostFocus;
        _control.DetachedFromVisualTree -= OnDetached;
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e) => Close();

    private void OnDeactivated(object? sender, EventArgs e) => Close();

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e) => Close();

    private void OnLostFocus(object? sender, RoutedEventArgs e) => Dispatcher.UIThread.Post(() => { if (!_control.IsKeyboardFocusWithin) Close(); });

    private static int Find(IReadOnlyList<string?> texts, int current, int step, string query)
    {
        if (step == 0) return FindNext(texts, 0, query);
        for (int moved = 1; moved <= texts.Count; moved++)
        {
            int index = ((current + step * moved) % texts.Count + texts.Count) % texts.Count;
            if (Matches(texts[index], query)) return index;
        }
        return -1;
    }

    private bool Search(int step)
    {
        if (Query.Length == 0) return false;
        if (_tree is not null) return SearchTree(step);
        if (_list is null) return false;
        var items = _list.Items.Cast<object?>().ToList();
        var texts = items.Select(item => item is null ? null : _textOf(item)).ToList();
        int index = Find(texts, _list.SelectedIndex, step, Query);
        if (index < 0) return false;
        bool focused = _list.IsKeyboardFocusWithin;
        _list.SelectedIndex = index;
        if (_list is ListBox listBox && items[index] is { } item) listBox.ScrollIntoView(item);
        if (focused && !_list.IsKeyboardFocusWithin) { _list.UpdateLayout(); (_list.ContainerFromIndex(index) ?? _list).Focus(); }
        return true;
    }

    private bool SearchTree(int step)
    {
        TreeView tree = _tree!;
        var visible = new List<(TreeViewItem Container, object Item)>();
        foreach (TreeViewItem container in tree.GetVisualDescendants().OfType<TreeViewItem>())
        {
            if (!container.IsEffectivelyVisible) continue;
            bool shown = true;
            for (Visual? parent = container.GetVisualParent(); parent is not null && !ReferenceEquals(parent, tree); parent = parent.GetVisualParent())
                if (parent is TreeViewItem { IsExpanded: false }) { shown = false; break; }
            if (!shown) continue;
            object? item = tree.TreeItemFromContainer(container) ?? container.DataContext ?? container;
            visible.Add((container, item));
        }
        if (visible.Count == 0) return false;
        int start = 0;
        for (int index = 0; index < visible.Count; index++)
            if (ReferenceEquals(visible[index].Item, tree.SelectedItem)) { start = index; break; }
        var texts = visible.Select(entry => _textOf(entry.Item is TreeViewItem own && ReferenceEquals(own, entry.Container) ? (own.Header ?? own) : entry.Item)).ToList();
        int found = Find(texts, start, step, Query);
        if (found < 0) return false;
        bool focused = tree.IsKeyboardFocusWithin;
        tree.SelectedItem = visible[found].Item;
        visible[found].Container.BringIntoView();
        if (focused && !tree.IsKeyboardFocusWithin) { tree.UpdateLayout(); (tree.ContainerFromItem(visible[found].Item) ?? tree).Focus(); }
        return true;
    }

    private void OnTextInput(object? sender, TextInputEventArgs e)
    {
        if (e.Handled || string.IsNullOrEmpty(e.Text) || e.Source is TextBox || char.IsControl(e.Text[0])) return;
        if (Type(e.Text)) e.Handled = true;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Source is TextBox) return;
        if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control)
        {
            Open();
            e.Handled = true;
            return;
        }
        if (Query.Length == 0 && !IsOpen) return;
        switch (e.Key)
        {
            case Key.Escape:
                Close();
                break;
            case Key.Back when Query.Length > 0:
                Query = Query[..^1];
                if (Query.Length == 0) Close();
                else { Open(); Search(0); }
                break;
            case Key.Up or Key.Down when Query.Length > 0:
                Open();
                Search(e.Key == Key.Down ? 1 : -1);
                break;
            case Key.Enter:
                Close();
                return;
            default:
                return;
        }
        e.Handled = true;
    }
}
