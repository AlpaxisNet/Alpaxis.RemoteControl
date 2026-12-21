using System.Diagnostics;
using System.Reflection;
using RemoteControl.Ui.Common;

namespace RemoteControl.App.Updates;

/// <summary>The start-up update check: asks before installing a newer release, shows a window with the download and installation, then restarts into it.</summary>
internal static class AppUpdates
{
    public static async Task RunAsync(AppShell shell, AppServices services, bool manual = false)
    {
        string? process = Environment.ProcessPath;
        if (process is null || Path.GetFileNameWithoutExtension(process) != "RemoteControl") return;
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("RemoteControl");
        var updater = new AppUpdater(http, Path.GetDirectoryName(process)!, Path.Combine(services.Paths.UserDirectory, "updates"), Path.GetFileName(process), Assembly.GetEntryAssembly()!.GetName().Version!, AppUpdater.CurrentSystem);
        updater.CleanUp();
        if (!(manual || services.Options.Current.CheckForUpdates)) return;
        UpdateOffer? offer;
        try { offer = await updater.CheckAsync(CancellationToken.None).ConfigureAwait(true); }
        catch (Exception exception)
        {
            services.Log.Warn("The update check failed: " + exception.Message);
            if (manual) await Dialogs.ShowErrorAsync("Update", "The update check failed:\n\n" + exception.Message).ConfigureAwait(true);
            return;
        }
        if (offer is null && manual) await Dialogs.ShowMessageAsync("Update", "Remote Control is up to date.").ConfigureAwait(true);
        if (offer is null ||!await Dialogs.ConfirmAsync("Update", "Remote Control " + offer.Version + " is available. Install it and restart now?", null, "Update", "Later").ConfigureAwait(true)) return;
        UpdateProgressWindow? window = Dialogs.Unattended ? null : new UpdateProgressWindow(offer.Version);
        window?.Open();
        try { await updater.InstallAsync(offer, window?.Token ?? CancellationToken.None, window).ConfigureAwait(true); }
        catch (OperationCanceledException) when (window is { Cancelled: true })
        {
            services.Log.Info("The update was cancelled.");
            window.Finish();
            return;
        }
        catch (Exception exception)
        {
            services.Log.Warn("The update failed: " + exception.Message);
            window?.Finish();
            await Dialogs.ShowErrorAsync("Update", "The update could not be installed:\n\n" + exception.Message).ConfigureAwait(true);
            return;
        }
        window?.Restarting();
        Process.Start(new ProcessStartInfo(process) { UseShellExecute = false });
        shell.Quit();
    }
}
