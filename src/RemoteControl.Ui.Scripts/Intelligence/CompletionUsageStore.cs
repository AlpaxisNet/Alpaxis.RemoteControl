using System.Text;
using System.Text.Json;
using RemoteControl.Core;
using RemoteControl.Scripting.Intelligence;
using RemoteControl.Ui.Common;

namespace RemoteControl.Ui.Scripts.Intelligence;

/// <summary>
/// Keeps the counts of completion use (<see cref="CompletionUsage"/>: names only, never script text) in
/// <c>completion-usage.json</c> in the editors' cache folder. The file is written whole (a temporary file, then a move); a file
/// that is not a table of counts is never overwritten: it is kept, renamed aside, and the counts start empty. A file that could
/// not be read at all (locked, no access: maybe for a moment) stays where it is, the counts start empty, and nothing is written
/// over it for the rest of the run.
/// </summary>
/// <remarks>
/// One table per file is shared by every editor of the program (<see cref="Shared"/>), whatever session it belongs to, because
/// the file is the program's: two sessions writing their own tables would overwrite each other's counts. The table is read and
/// counted on the UI thread only; <see cref="SaveAsync"/> takes its text there and writes it on another thread.
/// </remarks>
internal static class CompletionUsageStore
{
    /// <summary>The name of the file.</summary>
    public const string FileName = "completion-usage.json";

    // A file larger than this many bytes cannot be a table of counts (the text of one is at most 1 MiB characters).
    private const long MaxFileBytes = 4L * CompletionUsage.MaximumJsonLength;

    private static readonly object s_gate = new();
    private static readonly Dictionary<string, CompletionUsage> s_shared = new(PathComparer);
    private static readonly Dictionary<string, long> s_written = new(PathComparer);

    // The files that could not be read in this run: their counts are unknown, so they are never written over.
    private static readonly HashSet<string> s_unreadable = new(PathComparer);
    private static long s_sequence;

    private static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>The file in a program's folders.</summary>
    /// <param name="paths">The program's folders.</param>
    /// <returns>The path of the file.</returns>
    public static string PathIn(AppPaths paths) => Path.Combine(paths.EditorCacheDirectory, FileName);

    /// <summary>The one table of a file for the whole program, read from it the first time it is asked. UI thread.</summary>
    /// <param name="path">The file.</param>
    /// <returns>The table.</returns>
    public static CompletionUsage Shared(string path)
    {
        string key = Path.GetFullPath(path);
        lock (s_gate)
        {
            if (s_shared.TryGetValue(key, out CompletionUsage? usage)) return usage;
        }
        CompletionUsage loaded = Load(key);
        lock (s_gate)
        {
            return s_shared.TryGetValue(key, out CompletionUsage? usage) ? usage : s_shared[key] = loaded;
        }
    }

    /// <summary>
    /// Reads a table; a missing file gives an empty one. A file that was read but is not a table is renamed aside and gives an
    /// empty one; a file that could not be read at all is left in place, gives an empty one and is not written over in this run.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <returns>The table; never null, never throws.</returns>
    public static CompletionUsage Load(string path)
    {
        string text;
        try
        {
            if (!File.Exists(path)) return new CompletionUsage();
            text = new FileInfo(path).Length <= MaxFileBytes ? File.ReadAllText(path, Encoding.UTF8) : string.Empty;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            UiSafe.Log.Warn("The completion counts " + path + " could not be read; they start empty and the file is left as it is.", exception);
            lock (s_gate) s_unreadable.Add(FullPathOf(path));
            return new CompletionUsage();
        }

        lock (s_gate) s_unreadable.Remove(FullPathOf(path));
        if (text.Length > 0 && IsTable(text)) return CompletionUsage.FromJson(text);
        KeepAside(path);
        return new CompletionUsage();
    }

    /// <summary>Writes a table whole (on the calling thread; the table must not change meanwhile).</summary>
    /// <param name="path">The file; its folder is made when missing.</param>
    /// <param name="usage">The table.</param>
    /// <exception cref="IOException">The file could not be written.</exception>
    public static void Save(string path, CompletionUsage usage)
    {
        ArgumentNullException.ThrowIfNull(usage);
        Write(path, usage.ToJson(), long.MaxValue);
    }

    /// <summary>
    /// Takes the text of a table now (UI thread) and writes it on another thread; a later save of the same file is never
    /// overwritten by an earlier one. Never throws: a failure is logged.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="usage">The table.</param>
    /// <returns>Completes when written (or failed).</returns>
    public static Task SaveAsync(string path, CompletionUsage usage)
    {
        string json;
        long sequence;
        try
        {
            json = usage.ToJson();
            sequence = Interlocked.Increment(ref s_sequence);
        }
        catch (Exception exception)
        {
            UiSafe.Log.Warn("The completion counts could not be saved.", exception);
            return Task.CompletedTask;
        }

        return Task.Run(() =>
        {
            try
            {
                Write(path, json, sequence);
            }
            catch (Exception exception)
            {
                UiSafe.Log.Warn("The completion counts " + path + " could not be saved.", exception);
            }
        });
    }

    // Writes the text unless a later save of the file was written already; one write at a time.
    private static void Write(string path, string json, long sequence)
    {
        string key = Path.GetFullPath(path);
        lock (s_gate)
        {
            if (s_unreadable.Contains(key))
            {
                UiSafe.Log.Warn("The completion counts " + key + " were not saved: the file could not be read in this run.");
                return;
            }

            if (s_written.TryGetValue(key, out long last) && last > sequence && sequence != long.MaxValue) return;
            AtomicFile.WriteAllBytes(key, Encoding.UTF8.GetBytes(json));
            if (sequence != long.MaxValue) s_written[key] = sequence;
        }
    }

    private static string FullPathOf(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }

    // Whether a text is a table of counts this program writes: a JSON object of version 1 with an object of counts.
    private static bool IsTable(string text)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 8 });
            JsonElement root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("v", out JsonElement version) && version.ValueKind == JsonValueKind.Number && version.TryGetInt32(out int number) && number == 1
                && root.TryGetProperty("s", out JsonElement counts) && counts.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static void KeepAside(string path)
    {
        try
        {
            string? aside = AtomicFile.MoveAside(path, "unreadable", DateTime.Now);
            if (aside is not null) UiSafe.Log.Warn("The completion counts could not be read; the file was kept as " + aside + ".");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            UiSafe.Log.Warn("The unreadable completion counts " + path + " could not be moved aside.", exception);
        }
    }
}
