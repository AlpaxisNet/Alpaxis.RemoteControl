using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace RemoteControl.App.Updates;

/// <summary>A newer package the release publishes for this system.</summary>
/// <param name="Version">The version.</param>
/// <param name="Url">Where the package is downloaded.</param>
/// <param name="Sha256">The package's SHA-256 as hex.</param>
internal sealed record UpdateOffer(Version Version, string Url, string Sha256);

/// <summary>The steps of installing an update, in order.</summary>
internal enum UpdatePhase
{
    /// <summary>The package is being downloaded.</summary>
    Downloading,

    /// <summary>The downloaded package is checked against its published hash.</summary>
    Verifying,

    /// <summary>The program file is being replaced.</summary>
    Installing,
}

/// <summary>How far an installation is.</summary>
/// <param name="Phase">The step.</param>
/// <param name="Bytes">The bytes downloaded so far (while downloading).</param>
/// <param name="Total">The size of the package when the server told it, or <c>null</c>.</param>
internal readonly record struct UpdateProgress(UpdatePhase Phase, long Bytes = 0, long? Total = null);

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

    /// <summary>Downloads the package, checks its hash and replaces the program file with it.</summary>
    /// <param name="offer">The release to install.</param>
    /// <param name="cancellation">Cancels the installation; the program file is left as it was.</param>
    /// <param name="progress">Told each step and, while downloading, how many bytes arrived. It is called on a thread of the pool.</param>
    public async Task InstallAsync(UpdateOffer offer, CancellationToken cancellation, IProgress<UpdateProgress>? progress = null)
    {
        string work = Path.Combine(updatesDirectory, offer.Sha256[..16].ToLowerInvariant()), package = Path.Combine(work, programName), program = Path.Combine(appDirectory, programName);
        if (Directory.Exists(work)) Directory.Delete(work, true);
        Directory.CreateDirectory(work);
        try
        {
            progress?.Report(new UpdateProgress(UpdatePhase.Downloading));
            await using (FileStream output = File.Create(package))
            {
                using HttpResponseMessage response = await http.GetAsync(offer.Url, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                long? total = response.Content.Headers.ContentLength;
                await using Stream input = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
                byte[] buffer = new byte[81920];
                long received = 0;
                progress?.Report(new UpdateProgress(UpdatePhase.Downloading, 0, total));
                int read;
                while ((read = await input.ReadAsync(buffer, cancellation).ConfigureAwait(false)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellation).ConfigureAwait(false);
                    received += read;
                    progress?.Report(new UpdateProgress(UpdatePhase.Downloading, received, total));
                }
            }
            progress?.Report(new UpdateProgress(UpdatePhase.Verifying));
            await using (FileStream hashed = File.OpenRead(package))
                if (!string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(hashed, cancellation).ConfigureAwait(false)), offer.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The downloaded package does not match its published hash.");
            progress?.Report(new UpdateProgress(UpdatePhase.Installing));
            string old = Path.Combine(string.Equals(Path.GetPathRoot(Path.GetFullPath(work)), Path.GetPathRoot(Path.GetFullPath(appDirectory)), StringComparison.OrdinalIgnoreCase) ? work : appDirectory, programName + ".old");
            bool moved = File.Exists(program);
            if (moved) await MoveAsync(program, old, cancellation).ConfigureAwait(false);
            try { await MoveAsync(package, program, cancellation).ConfigureAwait(false); }
            catch
            {
                if (moved) await MoveAsync(old, program, CancellationToken.None).ConfigureAwait(false);
                throw;
            }
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
        finally { CleanUp(); }
    }

    /// <summary>Moves a file, trying again for up to five seconds while another process holds it (a virus scanner reads a new program file right after it is written).</summary>
    private static async Task MoveAsync(string source, string destination, CancellationToken cancellation)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(source, destination, true);
                return;
            }
            catch (IOException) when (attempt < 20)
            {
                await Task.Delay(250, cancellation).ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException) when (attempt < 20)
            {
                await Task.Delay(250, cancellation).ConfigureAwait(false);
            }
        }
    }
}
