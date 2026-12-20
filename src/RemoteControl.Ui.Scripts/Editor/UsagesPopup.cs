using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using RemoteControl.Scripting.Intelligence;
using RemoteControl.Ui.Common;

namespace RemoteControl.Ui.Scripts;

/// <summary>One place in the usages list: its text (<c>script:line  text</c>), the script and the place in it.</summary>
/// <param name="Label">What the row shows.</param>
/// <param name="Script">The script the place is in.</param>
/// <param name="Hit">The place.</param>
internal sealed record UsageRow(string Label, ScriptText Script, UsageHit Hit)
{
    /// <inheritdoc />
    public override string ToString() => Label;
}

/// <summary>
/// The list of the places a name is used (Shift+F12): a title, one row per place and a footer that says what was searched. The
/// keyboard works as in the completion list (arrows, page keys, Enter, Escape); a click or Enter opens the place. UI thread only.
/// </summary>
internal sealed class UsagesPopup
{
    private const int VisibleRows = 12;

    private readonly ObservableCollection<UsageRow> _rows = [];
    private readonly ListBox _list;
    private readonly TextBlock _title;
    private readonly TextBlock _footer;
    private readonly Action<UsageRow> _open;

    /// <summary>Builds the popup.</summary>
    /// <param name="makePopup">Makes a popup with the editor's look around a content.</param>
    /// <param name="open">Opens the place of a row (the popup is still open when it is called).</param>
    public UsagesPopup(Func<string, Control, Popup> makePopup, Action<UsageRow> open)
    {
        _open = open;
        _title = new TextBlock { Name = "UsagesTitle", FontWeight = FontWeight.Bold, Margin = new Thickness(6, 4) };
        _footer = new TextBlock { Name = "UsagesFooter", FontSize = 11, Opacity = 0.75, Margin = new Thickness(6, 4), TextWrapping = TextWrapping.Wrap };
        _list = new ListBox
        {
            Name = "UsagesList",
            MaxHeight = VisibleRows * 24,
            ItemsSource = _rows,
            Focusable = false,
            ItemTemplate = new FuncDataTemplate<UsageRow>((_, _) =>
            {
                var label = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, FontFamily = new FontFamily("monospace") };
                label.Bind(TextBlock.TextProperty, new Avalonia.Data.Binding(nameof(UsageRow.Label)));
                return label;
            }),
        };
        _list.AddHandler(InputElement.PointerReleasedEvent, UiSafe.Handler<PointerReleasedEventArgs>((_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Left) OpenSelected();
        }, "usages click"), RoutingStrategies.Tunnel | RoutingStrategies.Bubble, true);

        var panel = new DockPanel { Width = 520 };
        var footer = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = _footer, [!Border.BorderBrushProperty] = new DynamicResourceExtension(ThemeKeys.BorderBrush) };
        DockPanel.SetDock(_title, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        panel.Children.Add(_title);
        panel.Children.Add(footer);
        panel.Children.Add(_list);
        Popup = makePopup("UsagesPopup", panel);
    }

    /// <summary>The popup, to place and add to the editor.</summary>
    public Popup Popup { get; }

    /// <summary>Whether it is shown.</summary>
    public bool IsOpen => Popup.IsOpen;

    /// <summary>The texts of the rows.</summary>
    public IReadOnlyList<string> Rows => _rows.Select(row => row.Label).ToArray();

    /// <summary>The footer.</summary>
    public string Footer => _footer.Text ?? string.Empty;

    /// <summary>Shows a list (the caller places the popup).</summary>
    /// <param name="title">The title.</param>
    /// <param name="rows">The places.</param>
    /// <param name="footer">What was searched.</param>
    public void Show(string title, IReadOnlyList<UsageRow> rows, string footer)
    {
        _title.Text = title;
        _footer.Text = footer;
        _rows.Clear();
        foreach (UsageRow row in rows) _rows.Add(row);
        _list.IsVisible = _rows.Count > 0;
        _list.SelectedIndex = _rows.Count > 0 ? 0 : -1;
        Popup.IsOpen = true;
    }

    /// <summary>Hides the list.</summary>
    public void Hide()
    {
        if (!Popup.IsOpen && _rows.Count == 0) return;
        Popup.IsOpen = false;
        _rows.Clear();
    }

    /// <summary>A key pressed while the list is shown: the arrows and page keys move, Enter opens, Escape hides.</summary>
    /// <param name="key">The key.</param>
    /// <returns>Whether the key was the list's.</returns>
    public bool HandleKey(Key key)
    {
        switch (key)
        {
            case Key.Down: Move(1); return true;
            case Key.Up: Move(-1); return true;
            case Key.PageDown: Move(8); return true;
            case Key.PageUp: Move(-8); return true;
            case Key.Enter: OpenSelected(); return true;
            case Key.Escape: Hide(); return true;
            default: return false;
        }
    }

    private void Move(int delta)
    {
        if (_rows.Count == 0) return;
        _list.SelectedIndex = Math.Clamp(_list.SelectedIndex + delta, 0, _rows.Count - 1);
        if (_list.SelectedItem is { } item) _list.ScrollIntoView(item);
    }

    private void OpenSelected()
    {
        if (_list.SelectedItem is UsageRow row) _open(row);
        else Hide();
    }
}
