using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;

namespace RemoteControl.Ui.Files.Tests;

public sealed class LogViewScrollTests
{
    [AvaloniaFact]
    public void AppendedLinesScrollToTheLastLineWithoutEmptySpace()
    {
        Application.Current!.Styles.Add(new Avalonia.Markup.Xaml.Styling.StyleInclude(new Uri("avares://RemoteControl.Ui.Files")) { Source = new Uri("avares://AvaloniaEdit/Themes/Fluent/AvaloniaEdit.xaml") });
        var log = new LogView();
        var window = new Window { Width = 360, Height = 110, Content = log };
        window.Show();
        window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        for (int i = 0; i < 12; i++)
        {
            log.Append("Downloaded file C:\\Users\\someone\\AppData\\Local\\Client\\Downloads\\Login\\databases\\main" + i + ".db");
            window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        }
        window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        var view = log.Editor.TextArea.TextView;
        var scroll = (Avalonia.Controls.Primitives.IScrollable)view;
        Assert.True(scroll.Viewport.Height > 0 && Math.Abs(scroll.Offset.Y + scroll.Viewport.Height - view.DocumentHeight) < 2, $"offset {scroll.Offset.Y}, viewport {scroll.Viewport.Height}, extent {scroll.Extent.Height}, doc {view.DocumentHeight}, bounds {view.Bounds.Height}");
        window.Close();
    }
}
