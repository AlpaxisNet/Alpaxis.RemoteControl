using RemoteControl.Scripting;

namespace RemoteControl.Ui.Scripts;

/// <summary>
/// One line of the autocomplete list: a kind letter, the label (the typed characters marked), the type and the scope, and for the
/// details strip under the list the signature and up to three lines of documentation.
/// </summary>
internal sealed class CompletionRow
{
    /// <summary>The most documentation lines of the details strip.</summary>
    internal const int MaxDocumentationLines = 3;

    // The longest type and documentation line shown.
    private const int MaxType = 40;
    private const int MaxDocumentationLength = 300;

    // The lines of an item's text that say again what the row or the signature says.
    private static readonly string[] RepeatedPrefixes = ["Parameters:", "Returns:", "Type:", "Example:"];

    public CompletionRow(CompletionItem item, bool details = true, string prefix = "")
    {
        Item = item;
        ShowsType = details;
        Badge = item.Kind switch
        {
            CompletionItemKind.Class => "C",
            CompletionItemKind.Property => "P",
            CompletionItemKind.Player => "@",
            CompletionItemKind.Identifier => "a",
            CompletionItemKind.Variable => "v",
            CompletionItemKind.Enum => "E",
            CompletionItemKind.Member => "m",
            CompletionItemKind.Keyword => "k",
            CompletionItemKind.Constant => "#",
            _ => "ƒ",
        };
        Type = details ? TypeOf(item) : string.Empty;
        Matches = MatchesOf(item.Label, prefix);
        (Signature, DocumentationLines) = DetailsOf(item);
    }

    /// <summary>The proposal.</summary>
    public CompletionItem Item { get; }

    /// <summary>The kind as a one-character letter (shown in a tile).</summary>
    public string Badge { get; }

    /// <summary>The list text.</summary>
    public string Label => Item.Label;

    /// <summary>The scope after the type (THIS, TEMP, GLOBAL, CLIENTSIDE, SERVERSIDE...).</summary>
    public string Scope => Item.Scope;

    /// <summary>What the proposal is or gives: the return type of a function, the type of a member or variable; empty when unknown.</summary>
    public string Type { get; }

    /// <summary>Whether the type is shown (the details option).</summary>
    public bool ShowsType { get; }

    /// <summary>The characters of the label that match what was typed: start and length, in order, not overlapping.</summary>
    public IReadOnlyList<(int Start, int Length)> Matches { get; }

    /// <summary>The first line of the details strip: the signature, or what the item is.</summary>
    public string Signature { get; }

    /// <summary>The lines under the signature: the description and notes, at most <see cref="MaxDocumentationLines"/>.</summary>
    public IReadOnlyList<string> DocumentationLines { get; }

    /// <summary>Whether the details strip has anything to show.</summary>
    public bool HasDetails => Signature.Length > 0 || DocumentationLines.Count > 0;

    /// <summary>The details strip as text: the signature and the documentation lines.</summary>
    public string Preview => string.Join("\n", DocumentationLines.Prepend(Signature).Where(line => line.Length > 0));

    /// <inheritdoc />
    public override string ToString() => Label;

    // What was typed inside the name of the label: a prefix or other substring as one range, else its letters in order as one
    // range for each run of neighbours; nothing when the letters are not all there. The parameter list of a function label and
    // the bracket text of a player label are not searched.
    private static IReadOnlyList<(int Start, int Length)> MatchesOf(string label, string typed)
    {
        if (typed.Length == 0 || label.Length == 0) return [];
        int end = label.Length;
        int bracket = label.IndexOf('(');
        if (bracket > 0) end = bracket;
        int player = label.IndexOf("  [", StringComparison.Ordinal);
        if (player > 0 && player < end) end = player;
        ReadOnlySpan<char> name = label.AsSpan(0, end);
        int at = name.IndexOf(typed, StringComparison.OrdinalIgnoreCase);
        if (at >= 0) return [(at, typed.Length)];
        var found = new List<(int Start, int Length)>();
        int position = 0;
        foreach (char character in typed)
        {
            int next = -1;
            for (int index = position; index < name.Length; index++)
            {
                if (char.ToLowerInvariant(name[index]) != char.ToLowerInvariant(character)) continue;
                next = index;
                break;
            }

            if (next < 0) return [];
            if (found.Count > 0 && found[^1].Start + found[^1].Length == next) found[^1] = (found[^1].Start, found[^1].Length + 1);
            else found.Add((next, 1));
            position = next + 1;
        }

        return found;
    }

    private static string TypeOf(CompletionItem item)
    {
        string type = item.Definition?.Returns ?? string.Empty;
        if (type.Length == 0)
        {
            foreach (string line in (item.Info ?? string.Empty).Split('\n'))
            {
                string trimmed = line.Trim();
                if (!trimmed.StartsWith("Type: ", StringComparison.Ordinal)) continue;
                type = trimmed.Substring("Type: ".Length).Trim();
                break;
            }
        }
        return type.Length <= MaxType ? type : type.Substring(0, MaxType - 1) + "…";
    }

    // The signature is the first line of the summary; the documentation is the rest of the summary, then the lines of the item's text
    // that add something: not the ones that repeat the kind, the parameters, the return type or the type the row shows.
    private static (string Signature, IReadOnlyList<string> Documentation) DetailsOf(CompletionItem item)
    {
        string[] summary = Lines(item.Summary);
        string signature = summary.Length > 0 ? Shorten(summary[0]) : string.Empty;
        var documentation = new List<string>();
        void Add(string line)
        {
            string text = Shorten(line);
            if (text.Length == 0 || text == signature || documentation.Contains(text) || documentation.Count >= MaxDocumentationLines) return;
            documentation.Add(text);
        }

        foreach (string line in summary.Skip(1)) Add(line);
        string kind = item.Definition?.Type ?? string.Empty;
        foreach (string line in Lines(item.Info))
        {
            if (RepeatedPrefixes.Any(prefix => line.StartsWith(prefix, StringComparison.Ordinal))) continue;
            if (kind.Length > 0 && (line == kind || line.StartsWith(kind + "  ", StringComparison.Ordinal))) continue;
            Add(line);
        }

        return (signature, documentation);
    }

    private static string[] Lines(string? text) =>
        (text ?? string.Empty).Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0).ToArray();

    private static string Shorten(string line)
    {
        string text = line.Trim();
        return text.Length <= MaxDocumentationLength ? text : text.Substring(0, MaxDocumentationLength - 1) + "…";
    }
}
