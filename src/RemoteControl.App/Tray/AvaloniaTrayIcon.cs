using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using RemoteControl.Core;
using RemoteControl.Ui.Common;

namespace RemoteControl.App.Tray;

/// <summary>
/// The real tray icon: Avalonia's <see cref="TrayIcon"/> with a <see cref="NativeMenu"/> (the Win32 notification area on Windows, a
/// StatusNotifierItem on the session bus on Linux, the status bar on macOS). Never made in tests.
/// </summary>
internal sealed class AvaloniaTrayIcon : ITrayIcon
{
    private readonly Application _application;
    private readonly TrayIcon _icon;
    private readonly WindowIcon? _normal;
    private readonly WindowIcon? _alert;
    private readonly Func<bool> _shown;
    private readonly IDisposable? _companion;
    private readonly IDisposable _rightReleaseHandler;
    private readonly IDisposable _radioGroups;
    private int _radioGroupCount;
    private Dictionary<string, TrayMenuEntry> _rightClicks = new(StringComparer.Ordinal);
    private List<(NativeMenuItem Item, TrayMenuEntry Entry)> _items = [];
    private Action<TrayMenuEntry>? _invoke;
    private string? _shape;
    private bool _alertShown;
    private bool _disposed;

    /// <summary>Creates the icon and shows it.</summary>
    /// <param name="application">The application.</param>
    /// <param name="paths">Where the pictures are (<c>images/rcicon.png</c>, <c>images/pmicon_tray.png</c>).</param>
    /// <param name="log">Where a missing picture is logged.</param>
    /// <param name="shown">Whether the desktop really shows the icon (see <see cref="TrayAvailability"/>).</param>
    /// <param name="companion">Disposed with the icon (the availability check), or null.</param>
    public AvaloniaTrayIcon(Application application, AppPaths paths, AppLog log, Func<bool> shown, IDisposable? companion = null)
    {
        _companion = companion;
        _application = application ?? throw new ArgumentNullException(nameof(application));
        ArgumentNullException.ThrowIfNull(paths);
        _shown = shown ?? throw new ArgumentNullException(nameof(shown));
        _normal = Load(paths.ResolveImage("rcicon.png"), log);
        _alert = Load(paths.ResolveImage("pmicon_tray.png"), log) ?? _normal;
        _icon = new TrayIcon { Icon = _normal, ToolTipText = "Remote Control", IsVisible = true, Menu = new NativeMenu() };
        _icon.Clicked += (_, _) => Raise();
        TrayIcon.SetIcons(_application, new TrayIcons { _icon });
        _rightReleaseHandler = InputElement.PointerReleasedEvent.AddClassHandler<MenuItem>(OnMenuItemReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        // Radio items of one menu uncheck each other, and the item writes that back to its native item; every session's dot stands alone,
        // so each item made for a native item gets a group of its own as soon as its header is set, before its check and its menu.
        _radioGroups = Avalonia.Controls.Primitives.HeaderedSelectingItemsControl.HeaderProperty.Changed.AddClassHandler<MenuItem>((item, _) =>
        {
            if (item.GroupName is null && item.GetType().Name == "NativeMenuItemPresenter") item.GroupName = "tray-item-" + (++_radioGroupCount).ToString(System.Globalization.CultureInfo.InvariantCulture);
        });
    }

    public bool IsShown => !_disposed && _shown();

    public event EventHandler? Clicked;

    public void SetToolTip(string text)
    {
        if (!_disposed) _icon.ToolTipText = text;
    }

    public void SetAlert(bool alert)
    {
        if (_disposed || alert == _alertShown) return;
        _alertShown = alert;
        _icon.Icon = alert ? _alert : _normal;
    }

    public void SetMenu(IReadOnlyList<TrayMenuEntry> entries, Action<TrayMenuEntry> invoke)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(invoke);
        if (_disposed) return;
        _invoke = invoke;
        _rightClicks = entries.Where(entry => entry.Command == TrayCommand.ShowSession).GroupBy(entry => entry.Label, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First() with { Command = TrayCommand.TogglePrimary }, StringComparer.Ordinal);
        string shape = Shape(entries);
        // Only the dots changed: the items are updated in place, so a menu that is open shows it at once and is not swapped under the pointer.
        if (string.Equals(shape, _shape, StringComparison.Ordinal))
        {
            List<TrayMenuEntry> flat = Flatten(entries).ToList();
            for (int index = 0; index < _items.Count && index < flat.Count; index++)
            {
                _items[index] = (_items[index].Item, flat[index]);
                if (flat[index].Checked is { } isChecked) _items[index].Item.IsChecked = isChecked;
            }
            return;
        }
        _shape = shape;
        var items = new List<(NativeMenuItem Item, TrayMenuEntry Entry)>();
        NativeMenu menu = Build(entries, items);
        _items = items;
        _icon.Menu = menu;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _rightReleaseHandler.Dispose();
        _radioGroups.Dispose();
        try
        {
            _icon.IsVisible = false;
            TrayIcon.SetIcons(_application, new TrayIcons());
            _icon.Dispose();
            _companion?.Dispose();
        }
        catch (Exception exception)
        {
            UiSafe.Log.Warn("The tray icon could not be removed.", exception);
        }
    }

    /// <summary>Makes the native menu; every item but a separator is listed in <paramref name="items"/>, in the order of <see cref="Flatten"/>.</summary>
    private NativeMenu Build(IReadOnlyList<TrayMenuEntry> entries, List<(NativeMenuItem Item, TrayMenuEntry Entry)> items)
    {
        var menu = new NativeMenu();
        foreach (TrayMenuEntry entry in entries)
        {
            if (entry.Command == TrayCommand.Separator)
            {
                menu.Items.Add(new NativeMenuItemSeparator());
                continue;
            }
            var item = new NativeMenuItem { Header = entry.Label };
            int index = items.Count;
            items.Add((item, entry));
            if (entry.Command == TrayCommand.Submenu) item.Menu = Build(entry.Items, items);
            else
            {
                if (entry.Checked is { } isChecked)
                {
                    item.ToggleType = entry.Command == TrayCommand.ShowSession ? NativeMenuItemToggleType.Radio : NativeMenuItemToggleType.CheckBox;
                    item.IsChecked = isChecked;
                }
                item.Click += (_, _) => OnUiThread(() => { if (index < _items.Count) _invoke?.Invoke(_items[index].Entry); });
            }
            menu.Items.Add(item);
        }
        return menu;
    }

    /// <summary>The entries but separators, each followed by those of its submenu.</summary>
    private static IEnumerable<TrayMenuEntry> Flatten(IReadOnlyList<TrayMenuEntry> entries)
    {
        foreach (TrayMenuEntry entry in entries.Where(entry => entry.Command != TrayCommand.Separator))
        {
            yield return entry;
            foreach (TrayMenuEntry child in Flatten(entry.Items)) yield return child;
        }
    }

    /// <summary>The menu without its ticks: two menus of the same shape differ only in which items are ticked.</summary>
    private static string Shape(IReadOnlyList<TrayMenuEntry> entries) =>
        string.Join("\n", entries.Select(entry => (int)entry.Command + "|" + entry.Label + "|" + entry.Session + "|" + (entry.Checked is null ? '-' : '+') + "[" + Shape(entry.Items) + "]"));

    /// <summary>
    /// A right click on a session's entry of the tray menu (the menu Avalonia draws itself on Windows): the session is marked primary or
    /// not (the active one keeps its dot) and the open menu shows it at once. Menu items of any other window are not touched.
    /// </summary>
    private void OnMenuItemReleased(MenuItem item, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Right || RightClickToggle(item) is not { } toggle) return;
        e.Handled = true;
        OnUiThread(() =>
        {
            _invoke?.Invoke(toggle);
            foreach ((NativeMenuItem native, TrayMenuEntry entry) in _items) if (entry.Checked is { } isChecked) native.IsChecked = isChecked;
        });
    }

    /// <summary>What a right click on a menu item of the tray popup does: the toggle of its session's primary mark, or null.</summary>
    private TrayMenuEntry? RightClickToggle(MenuItem item)
    {
        if (_disposed || TopLevel.GetTopLevel(item)?.GetType().Name.Contains("TrayPopupRoot", StringComparison.Ordinal) != true) return null;
        string? label = (item.DataContext as NativeMenuItem)?.Header ?? item.Header as string;
        return label is not null && _rightClicks.TryGetValue(label, out TrayMenuEntry? toggle) ? toggle : null;
    }

    private void Raise() => OnUiThread(() => Clicked?.Invoke(this, EventArgs.Empty));

    private static void OnUiThread(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess()) UiSafe.Run(action, "tray");
        else UiDispatch.Post(action, "tray");
    }

    private static WindowIcon? Load(string path, AppLog log)
    {
        try
        {
            return File.Exists(path) ? new WindowIcon(path) : null;
        }
        catch (Exception exception)
        {
            log.Warn("The tray picture " + path + " could not be read.", exception);
            return null;
        }
    }
}
