using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using RemoteControl.Ui.Common;

namespace RemoteControl.Ui.Scripts;

/// <summary>
/// The autocomplete popup in the style of the suggest widget of VS Code, in the colours of the editor: a framed list of one-line
/// rows (<see cref="CompletionRowView"/>) with a thin scroll bar, and under it one strip with the signature of the selected row and
/// up to three lines of its documentation. The strip is hidden when the row has no details or the details option is off. The
/// popup follows the editor font: <see cref="Apply"/> takes a <see cref="CompletionStyle"/>. Used on the UI thread.
/// </summary>
internal sealed class CompletionPopupView : Border
{
    private const string ThumbKey = "CompletionThumbBrush";

    private readonly ObservableCollection<CompletionRow> _rows;
    private readonly TextBlock _signature;
    private readonly TextBlock _documentation;
    private CompletionStyle? _style;
    private bool _showDetails = true;

    public CompletionPopupView(ObservableCollection<CompletionRow> rows)
    {
        _rows = rows;
        Name = "CompletionPopupFrame";
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(2);
        ClipToBounds = true;
        this[!BorderBrushProperty] = new DynamicResourceExtension(ThemeKeys.BorderBrush);
        List = new ListBox
        {
            Name = "CompletionList",
            ItemsSource = rows,
            ItemTemplate = new FuncDataTemplate<CompletionRow>((row, _) => row is null || _style is null ? new Border() : new CompletionRowView(row, _style)),
            Focusable = false,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(List, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(List, ScrollBarVisibility.Auto);
        // The bar takes its own column: an overlaid bar would hide the scope of every row.
        ScrollViewer.SetAllowAutoHide(List, false);
        List.Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters =
            {
                new Setter(PaddingProperty, new Thickness(0)),
                new Setter(MarginProperty, new Thickness(0)),
                new Setter(MinHeightProperty, 0.0),
                new Setter(BorderThicknessProperty, new Thickness(0)),
                new Setter(CornerRadiusProperty, new CornerRadius(0)),
                new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch),
                new Setter(ContentControl.VerticalContentAlignmentProperty, VerticalAlignment.Stretch),
            },
        });
        List.Styles.Add(new Style(x => x.OfType<ScrollBar>()) { Setters = { new Setter(ThemeProperty, ThinScrollBar()) } });

        _signature = new TextBlock { Name = "CompletionSignature", TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis };
        _documentation = new TextBlock { Name = "CompletionDocumentation", TextWrapping = TextWrapping.Wrap, MaxLines = CompletionRow.MaxDocumentationLines, TextTrimming = TextTrimming.CharacterEllipsis };
        Strip = new Border
        {
            Name = "CompletionStrip",
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(8, 5, 8, 6),
            Child = new StackPanel { Spacing = 2, Children = { _signature, _documentation } },
            [!Border.BorderBrushProperty] = new DynamicResourceExtension(ThemeKeys.BorderBrush),
        };
        var panel = new DockPanel();
        DockPanel.SetDock(Strip, Dock.Bottom);
        panel.Children.Add(Strip);
        panel.Children.Add(List);
        Child = panel;
        List.SelectionChanged += UiSafe.Handler<SelectionChangedEventArgs>((_, _) => Update(), "completion selection");
    }

    /// <summary>The list of rows.</summary>
    public ListBox List { get; }

    /// <summary>The details strip under the list.</summary>
    public Border Strip { get; }

    /// <summary>Whether the details strip may show (the details option).</summary>
    public bool ShowDetails
    {
        get => _showDetails;
        set
        {
            if (_showDetails == value) return;
            _showDetails = value;
            Update();
        }
    }

    /// <summary>The strip as text: the signature and the documentation lines of the selected row, or empty when it is hidden.</summary>
    public string PreviewText => Strip.IsVisible && List.SelectedItem is CompletionRow row ? row.Preview : string.Empty;

    /// <summary>Takes a look: the sizes and colours of the popup. The rows are drawn again when the look changed.</summary>
    /// <param name="style">The style.</param>
    public void Apply(CompletionStyle style)
    {
        if (ReferenceEquals(_style, style)) return;
        _style = style;
        // The thumb of the scroll bar reads this resource, so it follows a change of theme with the list open.
        Resources[ThumbKey] = style.Thumb;
        Width = style.Width;
        Background = style.Background;
        List.Background = style.Background;
        List.MaxHeight = style.MaxListHeight;
        Strip.Background = style.Details;
        _signature.FontFamily = style.CodeFont;
        _signature.FontSize = style.DetailsSize;
        _signature.Foreground = style.Foreground;
        _documentation.FontFamily = FontFamily.Default;
        _documentation.FontSize = style.DetailsSize;
        _documentation.Foreground = style.Dim;
        // The rows are built from the style: build them again (the selection stays).
        int selected = List.SelectedIndex;
        if (_rows.Count > 0)
        {
            List.ItemsSource = null;
            List.ItemsSource = _rows;
            List.SelectedIndex = Math.Min(selected, _rows.Count - 1);
        }

        Update();
    }

    /// <summary>Shows the strip for the selected row and scrolls the row into view.</summary>
    public void Update()
    {
        CompletionRow? row = List.SelectedItem as CompletionRow;
        bool details = _showDetails && row is { HasDetails: true };
        Strip.IsVisible = details;
        _signature.Text = details ? row!.Signature : string.Empty;
        _signature.IsVisible = _signature.Text.Length > 0;
        _documentation.Text = details ? string.Join("\n", row!.DocumentationLines) : string.Empty;
        _documentation.IsVisible = _documentation.Text.Length > 0;
        if (row is not null) List.ScrollIntoView(row);
    }

    // A scroll bar of 6 pixels: a thumb on a transparent track, no arrows.
    private ControlTheme ThinScrollBar()
    {
        var theme = new ControlTheme(typeof(ScrollBar));
        theme.Setters.Add(new Setter(TemplatedControl.TemplateProperty, new FuncControlTemplate<ScrollBar>((bar, scope) =>
        {
            var thumb = new Thumb
            {
                Name = "thumb",
                Template = new FuncControlTemplate<Thumb>((_, _) => new Border { Name = "CompletionScrollThumb", CornerRadius = new CornerRadius(1), [!Border.BackgroundProperty] = new DynamicResourceExtension(ThumbKey) }),
            };
            var track = new Track
            {
                Name = "PART_Track",
                Thumb = thumb,
                IsDirectionReversed = true,
                [!RangeBase.MinimumProperty] = bar[!RangeBase.MinimumProperty],
                [!RangeBase.MaximumProperty] = bar[!RangeBase.MaximumProperty],
                [!!RangeBase.ValueProperty] = bar[!!RangeBase.ValueProperty],
                [!Track.ViewportSizeProperty] = bar[!ScrollBar.ViewportSizeProperty],
                [!Track.OrientationProperty] = bar[!ScrollBar.OrientationProperty],
            };
            scope.Register("PART_Track", track);
            return new Border { Name = "CompletionScrollBar", Background = Brushes.Transparent, Child = track };
        })));
        theme.Setters.Add(new Setter(WidthProperty, 6.0));
        theme.Setters.Add(new Setter(MinWidthProperty, 6.0));
        theme.Setters.Add(new Setter(Visual.OpacityProperty, 1.0));
        return theme;
    }
}
