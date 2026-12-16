using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace RemoteControl.App.Updates;

/// <summary>A newer package the release publishes for this system.</summary>
/// <param name="Version">The version.</param>
/// <param name="Url">Where the package is downloaded.</param>
/// <param name="Sha256">The package's SHA-256 as hex.</param>
internal sealed record UpdateOffer(Version Version, string Url, string Sha256);

/// <summary>Reads the signed <c>update.json</c> of the latest release, and replaces the program file with the one it names.</summary>
internal sealed class AppUpdater(HttpClient http, string appDirectory, string updatesDirectory, string programName, Version current, string system)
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

    /// <summary>Deletes what an earlier update left behind: its download folder and the replaced program file, which Windows keeps while it runs.</summary>
    public void CleanUp()
    {
        try { if (Directory.Exists(updatesDirectory)) Directory.Delete(updatesDirectory, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        try { File.Delete(Path.Combine(appDirectory, programName + ".old")); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public async Task InstallAsync(UpdateOffer offer, CancellationToken cancellation)
    {
        string work = Path.Combine(updatesDirectory, offer.Sha256[..16].ToLowerInvariant()), package = Path.Combine(work, programName), program = Path.Combine(appDirectory, programName);
        if (Directory.Exists(work)) Directory.Delete(work, true);
        Directory.CreateDirectory(work);
        try
        {
            await using (FileStream output = File.Create(package))
            {
                await using Stream input = await http.GetStreamAsync(offer.Url, cancellation).ConfigureAwait(false);
                await input.CopyToAsync(output, cancellation).ConfigureAwait(false);
            }
            await using (FileStream hashed = File.OpenRead(package))
                if (!string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(hashed, cancellation).ConfigureAwait(false)), offer.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The downloaded package does not match its published hash.");
            string old = Path.Combine(string.Equals(Path.GetPathRoot(Path.GetFullPath(work)), Path.GetPathRoot(Path.GetFullPath(appDirectory)), StringComparison.OrdinalIgnoreCase) ? work : appDirectory, programName + ".old");
            bool moved = File.Exists(program);
            if (moved) File.Move(program, old, true);
            try { File.Move(package, program, true); }
            catch
            {
                if (moved) File.Move(old, program, true);
                throw;
            }
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
        finally { CleanUp(); }
    }
}
