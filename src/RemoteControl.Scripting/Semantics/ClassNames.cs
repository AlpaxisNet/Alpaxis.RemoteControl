namespace RemoteControl.Scripting.Semantics;

/// <summary>
/// The one rule for a name of a class, weapon or NPC that a script writes and the editor may look up or say something about. The
/// name comes from a script or a server and is untrusted: a name that looks like a path is never asked for and nothing is claimed
/// about it.
/// </summary>
internal static class ClassNames
{
    /// <summary>The longest name that is looked up.</summary>
    internal const int MaxLength = 128;

    /// <summary>
    /// Whether a name may be looked up: not blank, at most <see cref="MaxLength"/> characters, no control character, and none of
    /// <c>..</c>, <c>:</c>, <c>/</c> or <c>\</c> anywhere (class names are flat; a folder, a parent folder or a drive is refused).
    /// </summary>
    /// <param name="name">The name as written.</param>
    /// <returns>True when the name is safe to ask for.</returns>
    internal static bool IsSafe(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > MaxLength || name.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (char character in name)
        {
            if (char.IsControl(character) || character is ':' or '/' or '\\')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Whether the name of a weapon or a database NPC may be looked up. These names are not class names: the server spells weapons
    /// in folders (<c>Tools/Bow</c>), so one <c>/</c> between parts is allowed. Otherwise the rule of <see cref="IsSafe"/> holds: not
    /// blank, at most <see cref="MaxLength"/> characters, no control character, no <c>..</c>, no <c>:</c>, no <c>\</c>, and no
    /// <c>/</c> at the start or the end or twice in a row.
    /// </summary>
    /// <param name="name">The name as written.</param>
    /// <returns>True when the name is safe to ask for.</returns>
    internal static bool IsSafeScriptName(string? name)
    {
        if (name is null || name.StartsWith('/') || name.EndsWith('/') || name.Contains("//", StringComparison.Ordinal))
        {
            return false;
        }

        return IsSafe(name.Replace('/', '_'));
    }
}
