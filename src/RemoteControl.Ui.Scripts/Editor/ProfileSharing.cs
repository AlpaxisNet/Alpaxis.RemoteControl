using System.Globalization;
using System.Text.Json;
using RemoteControl.Core;

namespace RemoteControl.Ui.Scripts;

/// <summary>What an import found.</summary>
/// <param name="Profile">The profile with the keys this version knows, or null when the text is none.</param>
/// <param name="Message">What was wrong with the text, or what was left out of the profile; empty when everything was read.</param>
internal sealed record ProfileImport(KeybindProfile? Profile, string Message);

/// <summary>
/// Keybind profiles as text to give to others: the JSON of one profile in a code block, so that a chat shows it as it is. The text read
/// comes from anyone, so only what this version knows is taken from it: a name, one of the built-in editors, and keys with a command.
/// </summary>
internal static class ProfileSharing
{
    private const int MaximumLength = 100_000;
    private const int MaximumKeys = 1000;
    private const string NoProfile = "This is no keybind profile. Copy the whole text that \"Copy as text\" gives.";

    /// <summary>Writes a profile to share.</summary>
    /// <param name="profile">The profile.</param>
    /// <returns>The text.</returns>
    public static string Export(KeybindProfile profile) => "```json\n" + KeybindProfiles.Write([profile])[1..^1] + "\n```";

    /// <summary>Whether a text looks like a profile, so that it is offered at once.</summary>
    /// <param name="text">The text.</param>
    /// <returns>Whether it can be imported.</returns>
    public static bool IsProfile(string? text) => Import(text).Profile is not null;

    /// <summary>Reads a shared profile, with or without the text of the message around it.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The profile and what there is to say about it.</returns>
    public static ProfileImport Import(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new ProfileImport(null, string.Empty);
        if (text.Length > MaximumLength) return new ProfileImport(null, "This text is too long for a keybind profile.");
        int start = text.IndexOf('{');
        if (start < 0) return new ProfileImport(null, NoProfile);
        int end = text.LastIndexOf('}');
        try
        {
            using JsonDocument document = JsonDocument.Parse(text.AsMemory(start, Math.Max(start, end) - start + 1));
            JsonElement root = document.RootElement;
            if (!root.TryGetProperty("name", out JsonElement name) || name.ValueKind != JsonValueKind.String
                || !root.TryGetProperty("base", out JsonElement from) || from.ValueKind != JsonValueKind.String
                || !root.TryGetProperty("keys", out JsonElement entries) || entries.ValueKind != JsonValueKind.Object) return new ProfileImport(null, NoProfile);
            string id = from.GetString()!;
            if (ProfileEditing.Bases.All(item => item.Id != id)) return new ProfileImport(null, "It inherits the keys of \"" + Shown(id) + "\", which this version does not know.");
            var keys = new Dictionary<string, string>(StringComparer.Ordinal);
            var unknown = new List<string>();
            int count = 0;
            foreach (JsonProperty entry in entries.EnumerateObject())
            {
                if (++count > MaximumKeys) return new ProfileImport(null, "It has too many keys for a keybind profile.");
                string? command = entry.Value.ValueKind == JsonValueKind.String ? entry.Value.GetString() : null;
                if (ProfileEditing.Normalize(entry.Name) is { } known && command is not null && (command.Length == 0 || EditorCommands.Find(command) is not null)) keys[known] = command;
                else unknown.Add(Shown(entry.Name) + (command is { Length: > 0 } ? " (" + Shown(command) + ")" : string.Empty));
            }
            string left = unknown.Count == 0 ? string.Empty : "Left out, because this version does not know " + (unknown.Count == 1 ? "it: " : "them: ")
                + string.Join(", ", unknown.Take(3)) + (unknown.Count > 3 ? " and " + (unknown.Count - 3) + " more" : string.Empty) + ".";
            return new ProfileImport(new KeybindProfile(NameFrom(name.GetString()!), id, keys), left);
        }
        catch (JsonException)
        {
            return new ProfileImport(null, "This keybind profile is damaged or not complete. Copy the whole text again.");
        }
        catch (InvalidOperationException)
        {
            // A text in it that is no valid Unicode.
            return new ProfileImport(null, "This keybind profile is damaged. Copy the whole text again.");
        }
    }

    /// <summary>A name no profile has: the one asked for, or that one with a number.</summary>
    /// <param name="name">The name.</param>
    /// <param name="profiles">The profiles there are.</param>
    /// <returns>The name.</returns>
    public static string FreeName(string name, IReadOnlyCollection<KeybindProfile> profiles)
    {
        string free = name;
        for (int number = 2; profiles.Any(profile => string.Equals(profile.Name, free, StringComparison.OrdinalIgnoreCase)); number++)
        {
            string end = " " + number.ToString(CultureInfo.InvariantCulture);
            free = Cut(name, KeybindProfiles.MaximumNameLength - end.Length).TrimEnd() + end;
        }
        return free;
    }

    // Without what cannot be seen, such as the characters that turn the direction of a text around.
    private static string NameFrom(string name)
    {
        string clean = Cut(Visible(name).Trim(), KeybindProfiles.MaximumNameLength).Trim();
        return clean.Length > 0 ? clean : "Imported keybinds";
    }

    private static string Shown(string text) => Visible(text) is { Length: > 40 } visible ? Cut(visible, 40) + "..." : Visible(text);

    private static string Visible(string text) =>
        string.Concat(text.Where(c => char.GetUnicodeCategory(c) is not (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)));

    private static string Cut(string text, int length) => text.Length <= length ? text : text[..(char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)];
}
