using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace RemoteControl.Ui.Common;

/// <summary>Drag grips on header cells; each width is a resource that the header and row cells bind to.</summary>
public static class ColumnResize
{
    /// <summary>Publishes the widths as <c>prefix0</c>, <c>prefix1</c>, ... on the owner and adds a grip to each column of the header.</summary>
    public static void Attach(Control owner, Grid header, string prefix, int firstColumn, params double[] widths)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(widths);
        for (int index = 0; index < widths.Length; index++)
        {
            string key = prefix + index;
            owner.Resources[key] = widths[index];
            var grip = new Thumb
            {
                Width = 5,
                HorizontalAlignment = HorizontalAlignment.Right,
                Cursor = new Cursor(StandardCursorType.SizeWestEast),
                Template = new Avalonia.Controls.Templates.FuncControlTemplate<Thumb>((_, _) => new Border { Background = Brushes.Transparent }),
            };
            grip.DragDelta += (_, e) => owner.Resources[key] = Math.Max(16, (double)owner.Resources[key]! + e.Vector.X);
            Grid.SetColumn(grip, firstColumn + index);
            header.Children.Add(grip);
        }
    }
}
