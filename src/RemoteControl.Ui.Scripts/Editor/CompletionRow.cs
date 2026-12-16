using RemoteControl.Scripting;

namespace RemoteControl.Ui.Scripts;

/// <summary>
/// One line of the autocomplete list: a kind badge, the label, the type (with the details option) and the scope right-aligned,
/// and for the preview strip under the list the kind, the summary and the documentation.
/// </summary>
internal sealed class CompletionRow
{
    // The longest type and documentation shown.
    private const int MaxType = 40;
    private const int MaxDocumentation = 2000;

    public CompletionRow(CompletionItem item, bool details = true)
    {
        Item = item;
        ShowsType = details;
        Badge = item.Kind switch
        {
            CompletionItemKind.Class => "C",
            CompletionItemKind.Property => "P",
            CompletionItemKind.Player => "@",
            CompletionItemKind.Identifier => "·",
            CompletionItemKind.Variable => "v",
            CompletionItemKind.Enum => "E",
            CompletionItemKind.Member => "m",
            CompletionItemKind.Keyword => "k",
            _ => "ƒ",
        };
        Type = details ? TypeOf(item) : string.Empty;
        Documentation = details ? DocumentationOf(item) : string.Empty;
    }

    /// <summary>The proposal.</summary>
    public CompletionItem Item { get; }

    /// <summary>The kind as a one-character badge (the C++ showed theme icons).</summary>
    public string Badge { get; }

    /// <summary>The list text.</summary>
    public string Label => Item.Label;

    /// <summary>The scope column (GLOBAL, CLIENTSIDE, SERVERSIDE...).</summary>
    public string Scope => Item.Scope;

    /// <summary>What the proposal is or gives: the return type of a function, the type of a member or variable; empty when unknown.</summary>
    public string Type { get; }

    /// <summary>Whether the type column is shown (the details option).</summary>
    public bool ShowsType { get; }

    /// <summary>The preview strip under the list: <c>Kind | summary</c>.</summary>
    public string Preview => Item.KindLabel + "  |  " + Item.Summary;

    /// <summary>The documentation under the preview (JSDoc of a script function, the server's text of a member); empty when it says no more.</summary>
    public string Documentation { get; }

    /// <inheritdoc />
    public override string ToString() => Label;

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

    private static string DocumentationOf(CompletionItem item)
    {
        string info = (item.Info ?? string.Empty).Trim();
        string summary = (item.Summary ?? string.Empty).Trim();
        if (info.Length == 0 || string.Equals(info, summary, StringComparison.Ordinal) || summary.Contains(info, StringComparison.Ordinal)) return string.Empty;
        return info.Length <= MaxDocumentation ? info : info.Substring(0, MaxDocumentation - 1) + "…";
    }
}
