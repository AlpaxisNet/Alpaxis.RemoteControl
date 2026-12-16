using System.Text.RegularExpressions;
using RemoteControl.Scripting.Server;

namespace ExtractServerTables;

/// <summary>A class named in the server help's table of classes, with how many entries the server's and the client's part of the help have.</summary>
/// <param name="Name">The class name (<c>TSocket</c>).</param>
/// <param name="ServerEntries">Entries in the server's part of the help.</param>
/// <param name="ClientEntries">Entries in the client's part of the help.</param>
public sealed record HelpClass(string Name, int ServerEntries, int ClientEntries);

/// <summary>
/// Reads the two inventory files of the game server (<c>server/docs/gs2-serverside-objects.md</c> and <c>gs2-serverside.md</c>) into
/// <see cref="ServerMember"/> lists. A line scan of markdown tables: a row that does not fit is skipped, nothing throws.
/// </summary>
public static partial class ServerInventoryParser
{
    private const string GlobalsHeading = "Globals: every entry";
    private const string OtherClassesHeading = "The other classes of the help";

    private static readonly (string Heading, string Receiver)[] InventorySections =
    [
        (GlobalsHeading, ""),
        ("T\u0047raalVar members: every entry", "T\u0047raalVar"),
        ("String methods: every entry", "string"),
        ("Array methods: every entry", "array"),
    ];

    /// <summary>
    /// Reads <c>gs2-serverside-objects.md</c>: for each <c>## Class</c> heading, the table under <c>### Implemented</c>
    /// (columns <c>Member | Kind | Uses | Table | Help</c>). Rows under any other heading are ignored.
    /// </summary>
    /// <param name="markdown">The file's text.</param>
    /// <returns>The members, in file order; empty for an empty or unreadable text.</returns>
    public static IReadOnlyList<ServerMember> ParseObjects(string markdown)
    {
        var members = new List<ServerMember>();
        string? receiver = null;
        var implemented = false;
        foreach (var line in Lines(markdown))
        {
            if (line.StartsWith("### ", StringComparison.Ordinal))
            {
                implemented = receiver is not null && line[4..].TrimStart().StartsWith("Implemented", StringComparison.OrdinalIgnoreCase);
            }
            else if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                var heading = line[3..].Trim();
                receiver = ClassName().IsMatch(heading) ? heading : null;
                implemented = false;
            }
            else if (implemented && receiver is not null && Cells(line) is { Count: >= 5 } cells)
            {
                var kind = cells[1].Trim().ToLowerInvariant() switch
                {
                    "function" => ServerMemberKind.Function,
                    "property" => ServerMemberKind.Property,
                    "property (read only)" => ServerMemberKind.ReadOnlyProperty,
                    "event" => ServerMemberKind.Event,
                    _ => (ServerMemberKind?)null,
                };
                if (kind is not null && Unquote(cells[0]) is { } signature && Signature(signature) is { } parsed)
                {
                    var helpText = string.Join("|", cells.Skip(4)).Trim();
                    if (kind == ServerMemberKind.Event && helpText.StartsWith("event", StringComparison.Ordinal))
                    {
                        helpText = helpText[5..].TrimStart().TrimStart('-').TrimStart();
                    }

                    var help = ParseHelp(helpText, kind.Value == ServerMemberKind.Event ? ServerMemberKind.Function : kind.Value);
                    var note = TableNote(cells[3]);
                    if (note.Length > 0)
                    {
                        help = help with { Description = help.Description.Length == 0 ? note : $"{help.Description} ({note})" };
                    }

                    members.Add(new ServerMember(receiver, parsed.Name, kind.Value, parsed.Parameters, help.Returns, help.Description));
                }
            }
        }

        return members;
    }

    /// <summary>
    /// Reads <c>gs2-serverside.md</c>: the sections of globals, of T\u0047raalVar members, of string methods and of array methods
    /// (columns <c>Name | Kind | Status | Where / why | Uses | Scripts | Help</c>), keeping the rows whose status is <c>implemented</c>.
    /// The name is spelled as the help spells it; the parameters come from the first parentheses of the help.
    /// </summary>
    /// <param name="markdown">The file's text.</param>
    /// <returns>The members, in file order; empty for an empty or unreadable text.</returns>
    public static IReadOnlyList<ServerMember> ParseInventory(string markdown)
    {
        var members = new List<ServerMember>();
        string? receiver = null;
        foreach (var line in Lines(markdown))
        {
            if (line.StartsWith("##", StringComparison.Ordinal))
            {
                var heading = line.TrimStart('#').Trim();
                receiver = null;
                foreach (var (name, section) in InventorySections)
                {
                    if (heading.Equals(name, StringComparison.OrdinalIgnoreCase))
                    {
                        receiver = section;
                    }
                }
            }
            else if (receiver is not null && Cells(line) is { Count: >= 7 } cells
                && cells[2].Trim().Equals("implemented", StringComparison.OrdinalIgnoreCase)
                && Unquote(cells[0]) is { } column
                && ParseInventoryRow(receiver, column, cells[1].Trim().ToLowerInvariant(), string.Join("|", cells.Skip(6)).Trim()) is { } member)
            {
                members.Add(member);
            }
        }

        return members;
    }

    /// <summary>Reads the table of the section "The other classes of the help" of <c>gs2-serverside.md</c> (class, server entries, client entries).</summary>
    /// <param name="markdown">The file's text.</param>
    /// <returns>The classes, in file order; empty for an empty or unreadable text.</returns>
    public static IReadOnlyList<HelpClass> ParseOtherClasses(string markdown)
    {
        var classes = new List<HelpClass>();
        var inSection = false;
        foreach (var line in Lines(markdown))
        {
            if (line.StartsWith("##", StringComparison.Ordinal))
            {
                inSection = line.TrimStart('#').Trim().Equals(OtherClassesHeading, StringComparison.OrdinalIgnoreCase);
            }
            else if (inSection && Cells(line) is { Count: >= 3 } cells
                && Unquote(cells[0]) is { } name
                && int.TryParse(cells[1].Trim(), out var server)
                && int.TryParse(cells[2].Trim(), out var client))
            {
                classes.Add(new HelpClass(name, server, client));
            }
        }

        return classes;
    }

    private static ServerMember? ParseInventoryRow(string receiver, string column, string kindColumn, string help)
    {
        var text = help;
        if (receiver.Length > 0 && text.StartsWith(receiver + ".", StringComparison.OrdinalIgnoreCase))
        {
            text = text[(receiver.Length + 1)..];
        }

        // The help names the member as the script spells it (onPlayerKilled); the column is lower case.
        var name = column;
        var rest = text;
        if (text.StartsWith(column, StringComparison.OrdinalIgnoreCase)
            && (text.Length == column.Length || !IsIdentifierChar(text[column.Length])))
        {
            name = text[..column.Length];
            rest = text[column.Length..];
        }
        else if (text.Length > 0)
        {
            // The help does not start with the name: all of it is kept as the description.
            rest = "- " + text;
        }

        IReadOnlyList<string> parameters = [];
        rest = rest.TrimStart();
        if (rest.StartsWith('('))
        {
            var close = rest.IndexOf(')');
            if (close < 0)
            {
                // An unterminated parameter list: the row is kept, the parameters are not trusted.
                rest = "";
            }
            else
            {
                parameters = SplitParameters(rest[1..close]);
                rest = rest[(close + 1)..].TrimStart();
            }
        }

        var isEvent = kindColumn == "event" || (name.Length > 2 && name.StartsWith("on", StringComparison.Ordinal) && char.IsUpper(name[2]));
        ServerMemberKind kind;
        if (isEvent && receiver.Length == 0)
        {
            kind = ServerMemberKind.Event;
            if (rest.StartsWith("event", StringComparison.Ordinal) && (rest.Length == 5 || !IsIdentifierChar(rest[5])))
            {
                rest = rest[5..].TrimStart();
            }
        }
        else if (kindColumn == "function")
        {
            kind = ServerMemberKind.Function;
        }
        else if (kindColumn == "variable")
        {
            kind = ServerMemberKind.Variable;
        }
        else
        {
            return null;
        }

        var parsed = ParseHelp(rest.StartsWith("- ", StringComparison.Ordinal) ? rest[2..].Trim() : rest, kind == ServerMemberKind.Variable ? ServerMemberKind.Property : kind);
        return new ServerMember(receiver, name, kind, parameters, parsed.Returns, parsed.Description);
    }

    // "returns object - text", "string (read only) - text", "boolean", "text" -> the type and the description.
    private static (string Returns, string Description) ParseHelp(string help, ServerMemberKind kind)
    {
        help = help.Trim();
        var match = kind == ServerMemberKind.Function ? ReturnsHelp().Match(help) : PropertyHelp().Match(help);
        return match.Success
            ? (match.Groups["type"].Value, match.Groups["text"].Value.Trim())
            : ("", help);
    }

    private static (string Name, IReadOnlyList<string> Parameters)? Signature(string signature)
    {
        var open = signature.IndexOf('(');
        if (open < 0)
        {
            return IsIdentifier(signature) ? (signature, []) : null;
        }

        var close = signature.LastIndexOf(')');
        var name = signature[..open].Trim();
        return close > open && IsIdentifier(name) ? (name, SplitParameters(signature[(open + 1)..close])) : null;
    }

    // "index[,length]" -> ["index", "length?"]: a parameter inside square brackets is optional.
    private static List<string> SplitParameters(string text)
    {
        var parameters = new List<string>();
        var depth = 0;
        foreach (var segment in text.Split(','))
        {
            var trimmed = segment.Trim();
            var optional = depth > 0 || trimmed.StartsWith('[');
            depth = Math.Max(0, depth + trimmed.Count(c => c == '[') - trimmed.Count(c => c == ']'));
            var name = trimmed.Replace("[", "").Replace("]", "").Trim();
            if (name.Length > 0)
            {
                parameters.Add(optional ? name + "?" : name);
            }
        }

        return parameters;
    }

    // The part of the "Table" cell after the first semicolon is a note on what the server does differently ("does less: ...").
    private static string TableNote(string table)
    {
        var semicolon = table.IndexOf(';');
        return semicolon < 0 ? "" : table[(semicolon + 1)..].Trim();
    }

    private static IEnumerable<string> Lines(string? markdown)
    {
        if (string.IsNullOrEmpty(markdown))
        {
            yield break;
        }

        foreach (var raw in markdown.Split('\n'))
        {
            yield return raw.Trim();
        }
    }

    // The cells of a table row; null for a line that is no row, a separator or a row of dashes.
    private static List<string>? Cells(string line)
    {
        if (line.Length < 2 || line[0] != '|')
        {
            return null;
        }

        var inner = line[1..];
        if (inner.EndsWith('|'))
        {
            inner = inner[..^1];
        }

        var cells = inner.Replace("\\|", "\u0001").Split('|').Select(c => c.Replace('\u0001', '|').Trim()).ToList();
        return cells.All(c => c.Length > 0 && c.All(ch => ch is '-' or ':')) ? null : cells;
    }

    // `text` -> text; null when the cell is not wrapped in backticks or is empty.
    private static string? Unquote(string cell)
    {
        cell = cell.Trim();
        return cell.Length > 2 && cell[0] == '`' && cell[^1] == '`' ? cell[1..^1].Trim() : null;
    }

    private static bool IsIdentifier(string text) => text.Length > 0 && !char.IsDigit(text[0]) && text.All(IsIdentifierChar);

    private static bool IsIdentifierChar(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex ClassName();

    [GeneratedRegex(@"^returns (?<type>\S+)(?:\s+-\s+(?<text>.*))?$", RegexOptions.Singleline)]
    private static partial Regex ReturnsHelp();

    [GeneratedRegex(@"^(?<type>[A-Za-z]+)(?: \(read only\))?(?:\s+-\s+(?<text>.*))?$", RegexOptions.Singleline)]
    private static partial Regex PropertyHelp();
}
