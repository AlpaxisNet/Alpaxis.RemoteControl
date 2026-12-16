using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using RemoteControl.Ui.Common;

namespace RemoteControl.Ui.Scripts;

/// <summary>
/// One row of the autocomplete list, one line: <c>[kind tile] label … type scope</c>. The label is in the editor font with the typed
/// characters in the accent colour and bold, the type and the scope are dim and right after each other (the scope smaller, in the
/// interface font), and a long label is trimmed with an ellipsis so that the type and the scope always show whole. The row draws its
/// own background (selected, under the pointer), so the list's own item chrome is not needed.
/// </summary>
internal sealed class CompletionRowView : Border
{
    private readonly CompletionRow _row;
    private readonly CompletionStyle _style;
    private readonly TextBlock _label;
    private readonly TextBlock _type;
    private readonly TextBlock _scope;
    private readonly EventHandler<AvaloniaPropertyChangedEventArgs> _onItemChanged;
    private ListBoxItem? _item;
    private bool _hover;

    public CompletionRowView(CompletionRow row, CompletionStyle style)
    {
        _row = row;
        _onItemChanged = UiSafe.Handler<AvaloniaPropertyChangedEventArgs>(OnItemChanged, "completion row selection");
        _style = style;
        Name = "CompletionRow";
        Height = style.RowHeight;
        Padding = new Thickness(6, 0, 8, 0);
        double tile = style.IconSize;
        var letter = new TextBlock
        {
            Name = "CompletionIconLetter",
            Text = row.Badge,
            FontFamily = style.CodeFont,
            FontSize = Math.Max(6, Math.Round(tile * 0.72, 1)),
            FontWeight = FontWeight.Bold,
            Foreground = style.KindBrush(row.Item.Kind),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var icon = new Border
        {
            Name = "CompletionIcon",
            Width = tile,
            Height = tile,
            CornerRadius = new CornerRadius(2),
            Background = style.KindTile(row.Item.Kind),
            VerticalAlignment = VerticalAlignment.Center,
            Child = letter,
        };
        _label = new TextBlock
        {
            Name = "CompletionLabel",
            FontFamily = style.CodeFont,
            FontSize = style.FontSize,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(7, 0, 8, 0),
        };
        _type = new TextBlock
        {
            Name = "CompletionType",
            Text = row.Type,
            FontFamily = style.CodeFont,
            FontSize = style.TypeSize,
            MaxWidth = Math.Round(style.Width * 0.28),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
            IsVisible = row.ShowsType && row.Type.Length > 0,
        };
        _scope = new TextBlock
        {
            Name = "CompletionScope",
            Text = row.Scope,
            FontFamily = FontFamily.Default,
            FontSize = style.ScopeSize,
            TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = row.Scope.Length > 0,
        };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto") };
        Grid.SetColumn(icon, 0);
        Grid.SetColumn(_label, 1);
        Grid.SetColumn(_type, 2);
        Grid.SetColumn(_scope, 3);
        grid.Children.Add(icon);
        grid.Children.Add(_label);
        grid.Children.Add(_type);
        grid.Children.Add(_scope);
        Child = grid;
        PointerEntered += UiSafe.Handler<PointerEventArgs>((_, _) => SetHover(true), "completion row hover");
        PointerExited += UiSafe.Handler<PointerEventArgs>((_, _) => SetHover(false), "completion row hover end");
        Paint();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _item = this.FindAncestorOfType<ListBoxItem>();
        if (_item is not null) _item.PropertyChanged += _onItemChanged;
        UiSafe.Run(Paint, "completion row paint");
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_item is not null) _item.PropertyChanged -= _onItemChanged;
        _item = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnItemChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == ListBoxItem.IsSelectedProperty) Paint();
    }

    private void SetHover(bool hover)
    {
        if (_hover == hover) return;
        _hover = hover;
        Paint();
    }

    // The background, the colours of the text and the marked characters for the state the row is in.
    private void Paint()
    {
        bool selected = _item?.IsSelected == true;
        Background = selected ? _style.SelectedBackgroundBrush : _hover ? _style.HoverBackground : _style.Background;
        IBrush text = selected ? _style.SelectedForegroundBrush : _style.Foreground;
        IBrush dim = selected ? _style.SelectedDim : _style.Dim;
        _label.Foreground = text;
        _type.Foreground = dim;
        _scope.Foreground = dim;
        IReadOnlyList<(int Start, int Length)> matches = _row.Matches;
        string label = _row.Label;
        if (matches.Count == 0)
        {
            _label.Inlines?.Clear();
            _label.Text = label;
            return;
        }

        IBrush accent = selected ? _style.SelectedMatch : _style.Match;
        var inlines = new InlineCollection();
        int position = 0;
        foreach ((int start, int length) in matches)
        {
            if (start < position || start + length > label.Length) continue;
            if (start > position) inlines.Add(new Run(label[position..start]));
            inlines.Add(new Run(label.Substring(start, length)) { FontWeight = FontWeight.Bold, Foreground = accent });
            position = start + length;
        }

        if (position < label.Length) inlines.Add(new Run(label[position..]));
        _label.Text = null;
        _label.Inlines = inlines;
    }
}
