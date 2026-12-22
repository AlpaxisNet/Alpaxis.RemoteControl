using RemoteControl.Core;

namespace RemoteControl.Ui.Scripts;

/// <summary>
/// The changes the profile window makes to a <see cref="KeybindProfile"/>. A key has one command: giving it to another takes it from
/// the one that had it. The first key of a pair (<c>Ctrl+K Ctrl+C</c>) cannot have a command of its own, so one takes the place of the other.
/// </summary>
internal static class ProfileEditing
{
    /// <summary>The built-in editors a profile can inherit from, as the window names them; the first inherits nothing.</summary>
    public static IReadOnlyList<(string Id, string Title)> Bases { get; } =
        [(string.Empty, "Nothing"), ("vscode", "VS Code"), ("jetbrains", "JetBrains"), ("sublime", "Sublime Text"), (Keymap.Neovim, "Neovim")];

    /// <summary>The name of a built-in editor.</summary>
    /// <param name="id">The id.</param>
    /// <returns>Its title, or the id of one this version does not know.</returns>
    public static string TitleOf(string id) => Bases.FirstOrDefault(item => item.Id == id).Title ?? id;

    /// <summary>Writes keys in the one way they are compared.</summary>
    /// <param name="keys">One stroke, or two with a space between them.</param>
    /// <returns>The keys, or null when they cannot be given to a command.</returns>
    public static string? Normalize(string keys)
    {
        string[] strokes = keys.Split(' ');
        if (strokes.Length > 2) return null;
        KeyStroke[] parsed = strokes.Select(KeyStroke.Parse).ToArray();
        return parsed.All(stroke => stroke.Name.Length > 0 && stroke.CanBind) ? string.Join(' ', parsed) : null;
    }

    /// <summary>Whether two bindings cannot both be there: the same keys, or one is the first key of the other.</summary>
    /// <param name="one">The keys of one.</param>
    /// <param name="other">The keys of the other.</param>
    /// <returns>Whether they collide.</returns>
    public static bool Collide(string one, string other) => one == other || one.StartsWith(other + " ", StringComparison.Ordinal) || other.StartsWith(one + " ", StringComparison.Ordinal);

    /// <summary>The bindings that go away when keys are given to a command.</summary>
    /// <param name="profile">The profile.</param>
    /// <param name="keys">The keys.</param>
    /// <param name="command">The command that gets them.</param>
    /// <returns>The bindings, without the one that is already as asked.</returns>
    public static IReadOnlyList<(string Keys, EditorCommand Command)> Replaced(KeybindProfile profile, string keys, EditorCommand command) =>
        Keymap.FromProfile(profile).Bindings.Where(binding => Collide(binding.Keys, keys) && binding != (keys, command)).ToArray();

    /// <summary>Gives keys to a command.</summary>
    /// <param name="profile">The profile.</param>
    /// <param name="keys">The keys, as <see cref="Normalize"/> writes them.</param>
    /// <param name="command">The command.</param>
    /// <returns>The changed profile.</returns>
    public static KeybindProfile Bind(KeybindProfile profile, string keys, EditorCommand command)
    {
        Dictionary<string, string> changes = Changes(profile);
        foreach (string other in changes.Keys.Where(other => Collide(other, keys)).ToArray()) changes.Remove(other);
        KeybindProfile next = profile with { Keys = changes };
        // What the profile inherits is not written down, so that it goes on following the editor it comes from.
        if (!Has(next, keys, command)) changes[keys] = command.ToString();
        return next;
    }

    /// <summary>
    /// Takes keys from their command. Keys the user had given to it do again what they do in the inherited keymap; inherited ones do
    /// what they do without a keymap.
    /// </summary>
    /// <param name="profile">The profile.</param>
    /// <param name="keys">The keys.</param>
    /// <returns>The changed profile.</returns>
    public static KeybindProfile Unbind(KeybindProfile profile, string keys)
    {
        Dictionary<string, string> changes = Changes(profile);
        if (!changes.Remove(keys)) changes[keys] = string.Empty;
        return profile with { Keys = changes };
    }

    /// <summary>Adds the keys of a built-in editor that do nothing in the profile yet; what the profile has stays.</summary>
    /// <param name="profile">The profile.</param>
    /// <param name="id">The editor.</param>
    /// <returns>The changed profile and how many keys were added.</returns>
    public static (KeybindProfile Profile, int Added) AddFrom(KeybindProfile profile, string id)
    {
        int added = 0;
        foreach ((string keys, EditorCommand command) in Keymap.All[id].Bindings)
        {
            // Keys the user took out of the profile are not brought back.
            if (profile.Keys.ContainsKey(keys) || Has(profile, keys, command) || Replaced(profile, keys, command).Count > 0) continue;
            profile = Bind(profile, keys, command);
            added++;
        }
        return (profile, added);
    }

    private static bool Has(KeybindProfile profile, string keys, EditorCommand command) => Keymap.FromProfile(profile).Bindings.Contains((keys, command));

    // Read by their normal writing, so that keys written by hand in another order are found as well.
    private static Dictionary<string, string> Changes(KeybindProfile profile)
    {
        var changes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string keys, string command) in profile.Keys) changes[Normalize(keys) ?? keys] = command;
        return changes;
    }
}
