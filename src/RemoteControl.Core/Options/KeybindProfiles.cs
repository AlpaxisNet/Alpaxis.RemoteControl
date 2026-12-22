using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace RemoteControl.Core;

/// <summary>
/// A keybind profile the user made for the script editor. It inherits the keys of one of the built-in editors and holds only what the
/// user changed, so a later correction of the built-in keys reaches the profile as well.
/// </summary>
/// <param name="Name">The name, which no other profile has.</param>
/// <param name="Base">The editor whose keys it inherits, as <c>scriptkeymap</c> names it (<c>vscode</c>), or empty for none.</param>
/// <param name="Keys">What the user changed: the keys (<c>Ctrl+K Ctrl+C</c>) with the name of their command, or with an empty text when they are not used.</param>
public sealed record KeybindProfile(string Name, string Base, IReadOnlyDictionary<string, string> Keys)
{
    /// <summary>The value of the option <c>scriptkeymap</c> that chooses this profile.</summary>
    public string OptionValue => KeybindProfiles.OptionPrefix + Name;
}

/// <summary>Reads and writes the option <c>scriptkeyprofiles</c>: the user's keybind profiles as one line of JSON.</summary>
public static class KeybindProfiles
{
    /// <summary>What a profile's value of <c>scriptkeymap</c> starts with, before its name.</summary>
    public const string OptionPrefix = "custom:";

    /// <summary>The longest name of a profile.</summary>
    public const int MaximumNameLength = 40;

    private static readonly JsonWriterOptions s_writer = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Reads the profiles; what is not a profile is left out, so a damaged value costs no more than what is damaged.</summary>
    /// <param name="value">The option's value.</param>
    /// <returns>The profiles in their order.</returns>
    public static IReadOnlyList<KeybindProfile> Parse(string? value)
    {
        var profiles = new List<KeybindProfile>();
        if (string.IsNullOrWhiteSpace(value)) return profiles;
        try
        {
            using JsonDocument document = JsonDocument.Parse(value);
            if (document.RootElement.ValueKind != JsonValueKind.Array) return profiles;
            foreach (JsonElement item in document.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                string name = Text(item, "name").Trim();
                if (NameProblem(name, profiles) is not null) continue;
                var keys = new Dictionary<string, string>(StringComparer.Ordinal);
                if (item.TryGetProperty("keys", out JsonElement entries) && entries.ValueKind == JsonValueKind.Object)
                    foreach (JsonProperty entry in entries.EnumerateObject())
                        if (entry.Value.ValueKind == JsonValueKind.String) keys[entry.Name] = entry.Value.GetString()!;
                profiles.Add(new KeybindProfile(name, Text(item, "base"), keys));
            }
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            // Not JSON, or a text in it that is no valid Unicode: what was read before it stays.
        }
        return profiles;
    }

    /// <summary>Writes profiles as the option holds them.</summary>
    /// <param name="profiles">The profiles.</param>
    /// <returns>One line; empty without profiles.</returns>
    public static string Write(IReadOnlyCollection<KeybindProfile> profiles)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        if (profiles.Count == 0) return string.Empty;
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, s_writer))
        {
            writer.WriteStartArray();
            foreach (KeybindProfile profile in profiles)
            {
                writer.WriteStartObject();
                writer.WriteString("name", profile.Name);
                writer.WriteString("base", profile.Base);
                writer.WriteStartObject("keys");
                foreach ((string keys, string command) in profile.Keys) writer.WriteString(keys, command);
                writer.WriteEndObject();
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>The profile the options choose, or null when they choose a built-in editor or a profile that is not there.</summary>
    /// <param name="options">The options.</param>
    /// <returns>The profile.</returns>
    public static KeybindProfile? Chosen(RcOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.ScriptKeymap.StartsWith(OptionPrefix, StringComparison.Ordinal)
            ? Parse(options.ScriptKeyProfiles).FirstOrDefault(profile => profile.OptionValue == options.ScriptKeymap)
            : null;
    }

    /// <summary>Why a profile cannot have a name.</summary>
    /// <param name="name">The name, without spaces around it.</param>
    /// <param name="others">The other profiles.</param>
    /// <returns>A sentence for the user, or null when it can.</returns>
    public static string? NameProblem(string name, IEnumerable<KeybindProfile> others)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(others);
        if (name.Length == 0) return "Give the profile a name.";
        if (name.Length > MaximumNameLength) return "The name can have at most " + MaximumNameLength + " characters.";
        if (name.Any(char.IsControl)) return "The name has a character that cannot be used.";
        return others.Any(other => string.Equals(other.Name, name, StringComparison.OrdinalIgnoreCase)) ? "There is a profile with this name already." : null;
    }

    private static string Text(JsonElement item, string property) =>
        item.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : string.Empty;
}
