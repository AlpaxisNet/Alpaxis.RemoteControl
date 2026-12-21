using System.Net;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RemoteControl.App.Updates;
using Xunit;

namespace RemoteControl.App.Tests;

public sealed class UpdaterTests
{
    private const string Url = "https://github.com/AlpaxisNet/Alpaxis.RemoteControl/releases/download/v1.4.0/RemoteControl-1.4.0-win-x64.exe";
    private static readonly string Hash = new('a', 64);

    private static (byte[] Manifest, byte[] Signature, string Key) Sign(string json)
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        byte[] manifest = Encoding.UTF8.GetBytes(json);
        return (manifest, key.SignData(manifest, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence), Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
    }

    private static string Manifest(string version, string url) => "{\"version\":\"" + version + "\",\"packages\":{\"win-x64\":{\"url\":\"" + url + "\",\"sha256\":\"" + Hash + "\"}}}";

    [Fact]
    public void ASignedNewerReleaseIsOffered()
    {
        var (manifest, signature, key) = Sign(Manifest("1.4.0", Url));
        UpdateOffer? offer = AppUpdater.Parse(manifest, signature, new Version(1, 3, 9, 0), "win-x64", key);
        Assert.Equal(new Version(1, 4, 0), offer?.Version);
        Assert.Equal(Url, offer?.Url);
    }

    [Fact]
    public void ATamperedManifestIsRefused()
    {
        var (manifest, signature, key) = Sign(Manifest("1.4.0", Url));
        manifest[^3] ^= 1;
        Assert.Null(AppUpdater.Parse(manifest, signature, new Version(1, 3, 9, 0), "win-x64", key));
    }

    [Fact]
    public void ASignatureOfAnotherKeyIsRefused()
    {
        var (manifest, signature, _) = Sign(Manifest("1.4.0", Url));
        Assert.Null(AppUpdater.Parse(manifest, signature, new Version(1, 3, 9, 0), "win-x64"));
    }

    [Fact]
    public void ThePresentOrAnOlderVersionIsNotOffered()
    {
        var (manifest, signature, key) = Sign(Manifest("1.3.9", Url));
        Assert.Null(AppUpdater.Parse(manifest, signature, new Version(1, 3, 9, 0), "win-x64", key));
    }

    [Fact]
    public void APackageOutsideTheRepositoryReleasesIsRefused()
    {
        var (manifest, signature, key) = Sign(Manifest("1.4.0", "https://example.com/RemoteControl.exe"));
        Assert.Null(AppUpdater.Parse(manifest, signature, new Version(1, 3, 9, 0), "win-x64", key));
    }

    [Fact]
    public void ASystemWithoutAPackageGetsNoOffer()
    {
        var (manifest, signature, key) = Sign(Manifest("1.4.0", Url));
        Assert.Null(AppUpdater.Parse(manifest, signature, new Version(1, 3, 9, 0), "linux-x64", key));
    }

    private sealed class Serve(byte[] body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
    }

    private static byte[] Package() => System.Text.Encoding.UTF8.GetBytes("new");

    [Fact]
    public async Task InstallingReplacesTheProgramAndKeepsNoCopy()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "RemoteControl.exe"), "old");
            byte[] package = Package();
            string updates = Path.Combine(folder, "user", "updates");
            var updater = new AppUpdater(new HttpClient(new Serve(package)), folder, updates, "RemoteControl.exe", new Version(1, 3, 9, 0), "win-x64");
            await updater.InstallAsync(new UpdateOffer(new Version(1, 4, 0), Url, Convert.ToHexString(SHA256.HashData(package))), CancellationToken.None);
            Assert.Equal("new", File.ReadAllText(Path.Combine(folder, "RemoteControl.exe")));
            Assert.Equal(["RemoteControl.exe"], Directory.GetFiles(folder).Select(Path.GetFileName));
            Assert.False(Directory.Exists(updates));
        }
        finally { Directory.Delete(folder, true); }
    }

    private sealed class Collect : IProgress<UpdateProgress>
    {
        public List<UpdateProgress> Reports { get; } = [];

        public void Report(UpdateProgress value) => Reports.Add(value);
    }

    [Fact]
    public async Task InstallingReportsTheDownloadThenTheCheckThenTheInstallation()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "RemoteControl.exe"), "old");
            byte[] package = Package();
            var updater = new AppUpdater(new HttpClient(new Serve(package)), folder, Path.Combine(folder, "user", "updates"), "RemoteControl.exe", new Version(1, 3, 9, 0), "win-x64");
            var progress = new Collect();
            await updater.InstallAsync(new UpdateOffer(new Version(1, 4, 0), Url, Convert.ToHexString(SHA256.HashData(package))), CancellationToken.None, progress);
            Assert.Equal([UpdatePhase.Downloading, UpdatePhase.Verifying, UpdatePhase.Installing], progress.Reports.Select(r => r.Phase).Distinct());
            UpdateProgress last = progress.Reports.Last(r => r.Phase == UpdatePhase.Downloading);
            Assert.Equal(package.Length, last.Bytes);
            Assert.Equal(package.Length, last.Total);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task ACancelledDownloadChangesNothing()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "RemoteControl.exe"), "old");
            string updates = Path.Combine(folder, "user", "updates");
            var updater = new AppUpdater(new HttpClient(new Serve(Package())), folder, updates, "RemoteControl.exe", new Version(1, 3, 9, 0), "win-x64");
            using var cancel = new CancellationTokenSource();
            await cancel.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => updater.InstallAsync(new UpdateOffer(new Version(1, 4, 0), Url, Hash), cancel.Token));
            Assert.Equal("old", File.ReadAllText(Path.Combine(folder, "RemoteControl.exe")));
            Assert.False(Directory.Exists(updates));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task APackageWithAWrongHashChangesNothing()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "RemoteControl.exe"), "old");
            string updates = Path.Combine(folder, "user", "updates");
            var updater = new AppUpdater(new HttpClient(new Serve(Package())), folder, updates, "RemoteControl.exe", new Version(1, 3, 9, 0), "win-x64");
            await Assert.ThrowsAsync<InvalidDataException>(() => updater.InstallAsync(new UpdateOffer(new Version(1, 4, 0), Url, Hash), CancellationToken.None));
            Assert.Equal("old", File.ReadAllText(Path.Combine(folder, "RemoteControl.exe")));
            Assert.False(Directory.Exists(updates));
        }
        finally { Directory.Delete(folder, true); }
    }

    private static T Find<T>(Window window, string name) where T : Control => window.GetVisualDescendants().OfType<T>().First(control => control.Name == name);

    [AvaloniaFact]
    public void TheProgressWindowShowsThePercentageThenLocksWhileInstalling()
    {
        var window = new UpdateProgressWindow(new Version(1, 4, 0));
        window.Open();
        Assert.True(window.IsVisible);
        ProgressBar bar = Find<ProgressBar>(window, UpdateProgressWindow.BarName);
        TextBlock status = Find<TextBlock>(window, UpdateProgressWindow.StatusName);
        Button cancel = Find<Button>(window, UpdateProgressWindow.CancelName);

        window.Report(new UpdateProgress(UpdatePhase.Downloading, 25, 100));
        Assert.False(bar.IsIndeterminate);
        Assert.Equal(0.25, bar.Value, 3);
        Assert.Contains("25%", status.Text);
        Assert.True(cancel.IsEnabled);

        window.Report(new UpdateProgress(UpdatePhase.Installing));
        Assert.True(bar.IsIndeterminate);
        Assert.False(cancel.IsEnabled);
        Assert.False(window.Cancelled);
        window.Finish();
        Assert.True(window.IsClosed);
    }

    [AvaloniaFact]
    public void TheCancelButtonOfTheProgressWindowStopsTheDownload()
    {
        var window = new UpdateProgressWindow(new Version(1, 4, 0));
        window.Open();
        window.Report(new UpdateProgress(UpdatePhase.Downloading, 1, 100));

        Find<Button>(window, UpdateProgressWindow.CancelName).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Assert.True(window.Cancelled);
        Assert.True(window.Token.IsCancellationRequested);
        Assert.False(window.IsClosed);
        window.Finish();
        Assert.True(window.IsClosed);
    }
}
