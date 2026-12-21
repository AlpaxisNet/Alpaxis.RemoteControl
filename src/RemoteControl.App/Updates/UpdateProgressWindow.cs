using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using RemoteControl.Ui.Common;

namespace RemoteControl.App.Updates;

/// <summary>
/// The window that follows an update while it is installed: the download with its size and percentage, then the check of the package and the
/// replacing of the program. Cancel (or closing the window) stops the download; once the package is being installed it can no longer be stopped.
/// </summary>
internal sealed class UpdateProgressWindow : RcWindow, IProgress<UpdateProgress>
{
    /// <summary>The name of the status text (for tests).</summary>
    public const string StatusName = "UpdateStatus";

    /// <summary>The name of the progress bar (for tests).</summary>
    public const string BarName = "UpdateBar";

    /// <summary>The name of the Cancel button (for tests).</summary>
    public const string CancelName = "UpdateCancel";

    private readonly CancellationTokenSource _cancel = new();
    private readonly TextBlock _status;
    private readonly TextBlock _detail;
    private readonly ProgressBar _bar;
    private readonly Button _cancelButton;
    private bool _stoppable = true;

    public UpdateProgressWindow(Version version)
    {
        Title = "Updating Remote Control";
        Width = 400;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = true;

        _status = new TextBlock { Name = StatusName, Text = "Starting the download…", TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        _bar = new ProgressBar { Name = BarName, Minimum = 0, Maximum = 1, Value = 0, IsIndeterminate = true, Height = 6, MinHeight = 6, Margin = new Thickness(0, 8, 0, 4) };
        _detail = new TextBlock { Text = string.Empty, FontSize = 12, Foreground = Avalonia.Media.Brushes.Gray, MinHeight = 16 };
        _cancelButton = new Button { Name = CancelName, Content = "Cancel", MinWidth = 80, MinHeight = 24, HorizontalContentAlignment = HorizontalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        _cancelButton.Click += (_, _) => RequestCancel();
        var heading = new TextBlock { Text = "Remote Control " + version, FontWeight = Avalonia.Media.FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 6) };
        Content = new StackPanel { Margin = new Thickness(14), Children = { heading, _status, _bar, _detail, _cancelButton } };
    }

    /// <summary>Cancelled when the user stops the download.</summary>
    public CancellationToken Token => _cancel.Token;

    /// <summary>Whether the user stopped the update.</summary>
    public bool Cancelled => _cancel.IsCancellationRequested;

    /// <summary>Shows the window.</summary>
    public void Open()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(Open);
            return;
        }
        Show();
        Activate();
    }

    /// <summary>Shows the new progress (from any thread).</summary>
    /// <param name="value">The progress.</param>
    public void Report(UpdateProgress value)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => Report(value));
            return;
        }
        if (IsClosed || _cancel.IsCancellationRequested) return;
        switch (value.Phase)
        {
            case UpdatePhase.Downloading when value.Total is > 0:
                double fraction = Math.Clamp((double)value.Bytes / value.Total.Value, 0, 1);
                _bar.IsIndeterminate = false;
                _bar.Value = fraction;
                _status.Text = "Downloading… " + (fraction * 100).ToString("0", CultureInfo.InvariantCulture) + "%";
                _detail.Text = Megabytes(value.Bytes) + " of " + Megabytes(value.Total.Value);
                break;
            case UpdatePhase.Downloading:
                _bar.IsIndeterminate = true;
                _status.Text = "Downloading…";
                _detail.Text = value.Bytes > 0 ? Megabytes(value.Bytes) : string.Empty;
                break;
            case UpdatePhase.Verifying:
                Lock("Checking the download…");
                break;
            case UpdatePhase.Installing:
                Lock("Installing…");
                break;
        }
    }

    /// <summary>Tells that the update is installed and the program restarts at once.</summary>
    public void Restarting()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(Restarting);
            return;
        }
        if (IsClosed) return;
        Lock("Update installed. Restarting Remote Control…");
    }

    /// <summary>Closes the window from code (the user closing it only asks to stop the download).</summary>
    public void Finish()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(Finish);
            return;
        }
        if (!IsClosed) Close();
    }

    /// <inheritdoc />
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!e.IsProgrammatic)
        {
            // The window stays until the installation answers; during the download closing it is the same as Cancel.
            e.Cancel = true;
            RequestCancel();
            return;
        }
        base.OnClosing(e);
    }

    /// <inheritdoc />
    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _cancel.Dispose();
    }

    private void RequestCancel()
    {
        if (!_stoppable || _cancel.IsCancellationRequested) return;
        _cancelButton.IsEnabled = false;
        _status.Text = "Cancelling…";
        _cancel.Cancel();
    }

    private void Lock(string status)
    {
        _stoppable = false;
        _cancelButton.IsEnabled = false;
        _bar.IsIndeterminate = true;
        _status.Text = status;
        _detail.Text = string.Empty;
    }

    private static string Megabytes(long bytes) => (bytes / 1048576d).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
}
