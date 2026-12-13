using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace RemoteControl.App.Updates;

/// <summary>A newer package the release publishes for this system.</summary>
/// <param name="Version">The version.</param>
/// <param name="Url">Where the package is downloaded.</param>
/// <param name="Sha256">The package's SHA-256 as hex.</param>
internal sealed record UpdateOffer(Version Version, string Url, string Sha256);

/// <summary>Reads the signed <c>update.json</c> of the latest release, and installs the package it names over the program's folder.</summary>
internal sealed class AppUpdater(HttpClient http, string appDirectory, Version current, string system)
{
    public const string Repository = "AlpaxisNet/Alpaxis.RemoteControl";
    public const string ManifestUrl = "https://github.com/" + Repository + "/releases/latest/download/update.json";
    public const string PublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE/qs2BLlSSaTOS4QvnLjVzZqmEGxbxk48W2DxGiZIdZsiOEPGF4adGfeo0rpx+2+c5pX05/ZWpbup9EkAH1ev3Q==";
    private const string DownloadPrefix = "https://github.com/" + Repository + "/releases/download/";

    public static string CurrentSystem => (OperatingSystem.IsWindows() ? "win-" : "linux-") + (RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64");

    public static bool Verify(byte[] manifest, byte[] signature, string publicKey = PublicKey)
    {
        using ECDsa key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
        return key.VerifyData(manifest, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
    }

    public static UpdateOffer? Parse(byte[] manifest, byte[] signature, Version current, string system, string publicKey = PublicKey)
    {
        if (!Verify(manifest, signature, publicKey)) return null;
        using JsonDocument document = JsonDocument.Parse(manifest);
        JsonElement root = document.RootElement;
        if (!Version.TryParse(root.GetProperty("version").GetString(), out Version? version) || version <= current) return null;
        if (!root.GetProperty("packages").TryGetProperty(system, out JsonElement package)) return null;
        string url = package.GetProperty("url").GetString() ?? string.Empty, hash = package.GetProperty("sha256").GetString() ?? string.Empty;
        return url.StartsWith(DownloadPrefix, StringComparison.Ordinal) && hash.Length == 64 ? new UpdateOffer(version, url, hash) : null;
    }

    public async Task<UpdateOffer?> CheckAsync(CancellationToken cancellation)
    {
        byte[] manifest = await http.GetByteArrayAsync(ManifestUrl, cancellation).ConfigureAwait(false);
        byte[] signature = await http.GetByteArrayAsync(ManifestUrl + ".sig", cancellation).ConfigureAwait(false);
        return Parse(manifest, signature, current, system);
    }

    public async Task InstallAsync(UpdateOffer offer, CancellationToken cancellation)
    {
        string work = Path.Combine(appDirectory, "update-staging"), archive = Path.Combine(work, "package"), files = Path.Combine(work, "files"), previous = Path.Combine(appDirectory, "update-previous");
        if (Directory.Exists(work)) Directory.Delete(work, true);
        if (Directory.Exists(previous)) Directory.Delete(previous, true);
        Directory.CreateDirectory(files);
        await using (FileStream output = File.Create(archive))
        {
            await using Stream input = await http.GetStreamAsync(offer.Url, cancellation).ConfigureAwait(false);
            await input.CopyToAsync(output, cancellation).ConfigureAwait(false);
        }
        await using (FileStream hashed = File.OpenRead(archive))
            if (!string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(hashed, cancellation).ConfigureAwait(false)), offer.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The downloaded package does not match its published hash.");
        if (offer.Url.EndsWith(".zip", StringComparison.Ordinal)) ZipFile.ExtractToDirectory(archive, files);
        else
        {
            await using var gzip = new GZipStream(File.OpenRead(archive), CompressionMode.Decompress);
            await TarFile.ExtractToDirectoryAsync(gzip, files, true, cancellation).ConfigureAwait(false);
        }
        string[] top = Directory.GetFileSystemEntries(files);
        string root = top.Length == 1 && Directory.Exists(top[0]) ? top[0] : files;
        var moved = new List<(string Target, string Backup)>();
        try
        {
            foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(root, file), target = Path.Combine(appDirectory, relative), backup = Path.Combine(previous, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (File.Exists(target))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                    File.Move(target, backup, true);
                    moved.Add((target, backup));
                }
                File.Move(file, target, true);
            }
        }
        catch
        {
            foreach ((string target, string backup) in moved) File.Move(backup, target, true);
            throw;
        }
        Directory.Delete(work, true);
    }
}
