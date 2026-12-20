using System.Collections.Frozen;

namespace RemoteControl.Protocol.Session;

/// <summary>
/// The account's own rights on the game server, as the server answered the RC program's <c>getmyrights</c> request: one value per
/// right that the answer named, and the folder rights. A right the answer did not name is unknown, which is not the same as denied:
/// <see cref="Get"/> returns <c>null</c> for it. Immutable.
/// </summary>
public sealed class RcMyRights
{
    /// <summary>The most lines an answer may have (rights and folder rows together); an answer with more is not used.</summary>
    public const int MaxLines = 10_000;

    /// <summary>The longest line an answer may have, in characters; an answer with a longer one is not used.</summary>
    public const int MaxLineLength = 1024;

    /// <summary>The key of the right to use the NPC-Control (read and change weapons, classes and NPCs).</summary>
    public const string NpcControlKey = "NPC-Control";

    /// <summary>The rights the server names, in the order it sends them (the order of the client RC's rights window).</summary>
    public static IReadOnlyList<string> RightKeys { get; } =
    [
        "warptoxy", "warptoplayer", "warpplayers", "updatelevel", "disconnectplayers", "viewattributes", "setattributes", "setownattributes",
        "resetattributes", "adminmessage", "changerights", "banplayers", "changecomments", "changestaffaccounts", "setserverflags",
        "changeoptions", "changefolderconfig", "changefolderrights", NpcControlKey,
    ];

    private static readonly Dictionary<string, string> KnownKeys = RightKeys.ToDictionary(key => key, key => key, StringComparer.OrdinalIgnoreCase);

    private readonly FrozenDictionary<string, bool> _rights;

    private RcMyRights(Dictionary<string, bool> rights, IReadOnlyList<string> folderRights)
    {
        // Frozen: the rights cannot be changed, also not through a cast back to IDictionary.
        _rights = rights.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
        FolderRights = folderRights;
    }

    /// <summary>The rights the answer named, by the key as <see cref="RightKeys"/> spells it (looked up without case): <c>true</c> for 1, <c>false</c> for anything else.</summary>
    public IReadOnlyDictionary<string, bool> Rights => _rights;

    /// <summary>The folder rights, one row per entry as the rights window shows them (<c>rw world/*</c>).</summary>
    public IReadOnlyList<string> FolderRights { get; }

    /// <summary>The right to use the NPC-Control, or <c>null</c> when the answer did not name it.</summary>
    public bool? NpcControl => Get(NpcControlKey);

    /// <summary>Whether the answer named a right.</summary>
    /// <param name="key">The right's key (case does not matter).</param>
    /// <returns>Whether it was named.</returns>
    public bool Has(string key) => key is not null && _rights.ContainsKey(key);

    /// <summary>A right's value, or <c>null</c> when the answer did not name it (unknown, not denied).</summary>
    /// <param name="key">The right's key (case does not matter).</param>
    /// <returns>The value, or <c>null</c>.</returns>
    public bool? Get(string key) => key is not null && _rights.TryGetValue(key, out bool value) ? value : null;

    /// <summary>
    /// Reads the lines of an answer (the fields after <c>\u0047raalEngine,myrights,""</c>). A line <c>key=value</c> whose key is one of
    /// <see cref="RightKeys"/> (without case, spaces around it ignored) sets that right: <c>1</c> is <c>true</c>, anything else
    /// <c>false</c>; when a key comes twice the last wins. A line with <c>=</c> whose key is not known and has no space is ignored
    /// (a right of a newer server). Any other line that is not blank is a folder row. Never throws.
    /// </summary>
    /// <param name="lines">The lines.</param>
    /// <param name="problem">Why the answer was not used, or <c>null</c>.</param>
    /// <returns>The rights, or <c>null</c> when there are more than <see cref="MaxLines"/> lines or one is longer than <see cref="MaxLineLength"/>.</returns>
    public static RcMyRights? Parse(IReadOnlyList<string> lines, out string? problem)
    {
        problem = null;
        if (lines is null)
        {
            problem = "it has no lines";
            return null;
        }

        if (lines.Count > MaxLines)
        {
            problem = $"it has {lines.Count} lines, more than {MaxLines}";
            return null;
        }

        var rights = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var folders = new List<string>();
        foreach (string? raw in lines)
        {
            string line = raw ?? string.Empty;
            if (line.Length > MaxLineLength)
            {
                problem = $"a line has {line.Length} characters, more than {MaxLineLength}";
                return null;
            }

            string trimmed = line.Trim();
            if (trimmed.Length == 0) continue;
            int equals = trimmed.IndexOf('=', StringComparison.Ordinal);
            if (equals >= 0)
            {
                string key = trimmed[..equals].Trim();
                if (KnownKeys.TryGetValue(key, out string? known))
                {
                    rights[known] = trimmed[(equals + 1)..].Trim() == "1";
                    continue;
                }

                // A right's key never has a space; a folder row always has one between its letters and its pattern.
                if (!key.Contains(' ', StringComparison.Ordinal)) continue;
            }

            folders.Add(trimmed);
        }

        return new RcMyRights(rights, folders.AsReadOnly());
    }
}

/// <summary>The account's own rights arrived (the answer to <see cref="IRcSession.RequestMyRightsAsync"/>, or the server's push after a change).</summary>
public sealed class MyRightsEventArgs : EventArgs
{
    /// <summary>Creates the arguments.</summary>
    /// <param name="rights">The rights.</param>
    public MyRightsEventArgs(RcMyRights rights) => Rights = rights ?? throw new ArgumentNullException(nameof(rights));

    /// <summary>The rights, as <see cref="IRcSession.MyRights"/> now holds them.</summary>
    public RcMyRights Rights { get; }
}
