using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using RemoteControl.App.Updates;
using Xunit;

namespace RemoteControl.App.Tests;

public sealed class UpdaterTests
{
    private const string Url = "https://github.com/AlpaxisNet/Alpaxis.RemoteControl/releases/download/v1.4.0/RemoteControl-1.4.0-win-x64.zip";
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
        var (manifest, signature, key) = Sign(Manifest("1.4.0", "https://example.com/RemoteControl.zip"));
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

    private static byte[] Package()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            foreach ((string name, string text) in new[] { ("RemoteControl-1.4.0-win-x64/RemoteControl.exe", "new"), ("RemoteControl-1.4.0-win-x64/images/a.png", "icon") })
                using (var writer = new StreamWriter(zip.CreateEntry(name).Open())) writer.Write(text);
        }
        return stream.ToArray();
    }

    [Fact]
    public async Task InstallingReplacesFilesAndKeepsTheOldOnes()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "RemoteControl.exe"), "old");
            byte[] package = Package();
            var updater = new AppUpdater(new HttpClient(new Serve(package)), folder, new Version(1, 3, 9, 0), "win-x64");
            await updater.InstallAsync(new UpdateOffer(new Version(1, 4, 0), Url, Convert.ToHexString(SHA256.HashData(package))), CancellationToken.None);
            Assert.Equal("new", File.ReadAllText(Path.Combine(folder, "RemoteControl.exe")));
            Assert.Equal("icon", File.ReadAllText(Path.Combine(folder, "images", "a.png")));
            Assert.Equal("old", File.ReadAllText(Path.Combine(folder, "update-previous", "RemoteControl.exe")));
            Assert.False(Directory.Exists(Path.Combine(folder, "update-staging")));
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
            var updater = new AppUpdater(new HttpClient(new Serve(Package())), folder, new Version(1, 3, 9, 0), "win-x64");
            await Assert.ThrowsAsync<InvalidDataException>(() => updater.InstallAsync(new UpdateOffer(new Version(1, 4, 0), Url, Hash), CancellationToken.None));
            Assert.Equal("old", File.ReadAllText(Path.Combine(folder, "RemoteControl.exe")));
        }
        finally { Directory.Delete(folder, true); }
    }
}
