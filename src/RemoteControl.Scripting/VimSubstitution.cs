using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace RemoteControl.Scripting;

/// <summary>What a substitution changes.</summary>
/// <param name="Edits">The edits, in ascending order.</param>
/// <param name="Lines">On how many lines they are.</param>
public sealed record VimSubstitutionResult(IReadOnlyList<TextEdit> Edits, int Lines);

/// <summary>
/// The <c>:s/pattern/replacement/flags</c> of Vim, read once and used on any part of a text. Patterns are those of Vim
/// (<c>\(a\|b\)\+</c>, <c>\&lt;word\&gt;</c>, <c>\v</c>, <c>\zs</c>), in the replacement <c>&amp;</c>, <c>\1</c>, <c>\r</c>, <c>\u</c> and
/// <c>\U...\E</c> work, and the flags are <c>g c i I n e</c>. Lookaround (<c>\@=</c>) and expressions (<c>\=</c>) are not there.
/// </summary>
public sealed class VimSubstitution
{
    private const string Flags = "gciIne";
    private static readonly TimeSpan s_limit = TimeSpan.FromSeconds(3);

    private readonly Regex _regex;
    private readonly bool _spansLines;
    private readonly string _replacement;

    private VimSubstitution(string pattern, Regex regex, bool spansLines, string replacement, string flags)
    {
        Pattern = pattern;
        _regex = regex;
        _spansLines = spansLines;
        _replacement = replacement;
        Global = flags.Contains('g');
        Confirm = flags.Contains('c');
        CountOnly = flags.Contains('n');
        Quiet = flags.Contains('e');
    }

    /// <summary>The pattern as it was written.</summary>
    public string Pattern { get; }

    /// <summary>Whether every match of a line is replaced, not only the first (<c>g</c>).</summary>
    public bool Global { get; }

    /// <summary>Whether each replacement is asked for (<c>c</c>).</summary>
    public bool Confirm { get; }

    /// <summary>Whether the matches are only counted (<c>n</c>).</summary>
    public bool CountOnly { get; }

    /// <summary>Whether finding nothing is no error (<c>e</c>).</summary>
    public bool Quiet { get; }

    /// <summary>Reads what follows the <c>s</c> of the command.</summary>
    /// <param name="arguments">For example <c>/old/new/g</c>.</param>
    /// <param name="lastPattern">The pattern an empty one stands for, or null when there was none.</param>
    /// <param name="problem">Why it cannot be read, as a sentence for the user; empty when it can.</param>
    /// <returns>The substitution, or null.</returns>
    public static VimSubstitution? Parse(string arguments, string? lastPattern, out string problem)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        problem = string.Empty;
        if (arguments.Length == 0 || char.IsLetterOrDigit(arguments[0]) || char.IsWhiteSpace(arguments[0]) || arguments[0] is '"' or '\\' or '|')
        {
            problem = "A substitution is written :s/old/new/";
            return null;
        }
        char delimiter = arguments[0];
        int at = 1;
        string pattern = Part(arguments, delimiter, ref at);
        string replacement = Part(arguments, delimiter, ref at);
        string flags = arguments[at..].Trim();
        if (flags.FirstOrDefault(flag => !Flags.Contains(flag, StringComparison.Ordinal)) is var unknown and not '\0')
        {
            problem = "Not a flag of :s: " + unknown;
            return null;
        }
        if (pattern.Length == 0)
        {
            if (lastPattern is null)
            {
                problem = "There is no pattern yet.";
                return null;
            }
            pattern = lastPattern;
        }
        if (replacement.StartsWith("\\=", StringComparison.Ordinal))
        {
            problem = "Expressions (\\=) cannot be used here.";
            return null;
        }
        try
        {
            string translated = VimPattern.Translate(pattern, out bool? ignoreCase, out bool spansLines);
            if (flags.Contains('i')) ignoreCase = true;
            if (flags.Contains('I')) ignoreCase = false;
            var regex = new Regex(translated, RegexOptions.CultureInvariant | (ignoreCase == true ? RegexOptions.IgnoreCase : RegexOptions.None), s_limit);
            return new VimSubstitution(pattern, regex, spansLines, replacement, flags);
        }
        catch (FormatException exception)
        {
            problem = exception.Message;
        }
        catch (ArgumentException)
        {
            problem = "The pattern cannot be read: " + pattern;
        }
        return null;
    }

    /// <summary>Finds what it changes on whole lines of a text.</summary>
    /// <param name="text">The text.</param>
    /// <param name="start">Where the first line starts.</param>
    /// <param name="last">An offset in the last line.</param>
    /// <returns>The edits.</returns>
    /// <exception cref="RegexMatchTimeoutException">The pattern takes too long on this text.</exception>
    public VimSubstitutionResult Find(string text, int start, int last)
    {
        ArgumentNullException.ThrowIfNull(text);
        int end = VimText.LineEnd(text, last);
        // A pattern with a line end in it may take the one of the last line.
        string part = text[start..(_spansLines ? VimText.NextLine(text, last) : end)];
        string newLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var edits = new List<TextEdit>();
        var watch = Stopwatch.StartNew();
        int line = -1;
        int lines = 0;
        for (Match match = _regex.Match(part); match.Success; match = match.NextMatch())
        {
            if (watch.Elapsed > s_limit) throw new RegexMatchTimeoutException(part, Pattern, s_limit);
            int at = start + match.Index;
            if (at > end) break;
            // Never between the two characters of a line end.
            if (at > 0 && at < text.Length && text[at] == '\n' && text[at - 1] == '\r') continue;
            int from = at == 0 ? 0 : text.LastIndexOf('\n', at - 1) + 1;
            bool again = from == line;
            // The end of a line is no match of its own after another one: s/;*$/;/g leaves one semicolon.
            if (again && (!Global || match.Length == 0 && at == VimText.LineEnd(text, at))) continue;
            if (!again) lines++;
            line = from;
            edits.Add(new TextEdit(at, match.Length, Replacement(match, newLine)));
        }
        return new VimSubstitutionResult(edits, lines);
    }

    // Up to the next delimiter, which a backslash makes part of the text.
    private static string Part(string arguments, char delimiter, ref int at)
    {
        var part = new StringBuilder();
        for (; at < arguments.Length; at++)
        {
            char c = arguments[at];
            if (c == delimiter)
            {
                at++;
                break;
            }
            if (c == '\\' && at + 1 < arguments.Length)
            {
                at++;
                if (arguments[at] != delimiter) part.Append('\\');
                part.Append(arguments[at]);
            }
            else part.Append(c);
        }
        return part.ToString();
    }

    private string Replacement(Match match, string newLine)
    {
        var result = new StringBuilder();
        char all = 'E';
        char next = 'E';
        for (int at = 0; at < _replacement.Length; at++)
        {
            char c = _replacement[at];
            if (c == '&') Add(match.Value);
            else if (c != '\\' || at + 1 >= _replacement.Length) Add(c.ToString());
            else
            {
                c = _replacement[++at];
                switch (c)
                {
                    case >= '0' and <= '9': Add(match.Groups[c - '0'].Value); break;
                    case 'r' or 'n': result.Append(newLine); break;
                    case 't': result.Append('\t'); break;
                    case 'u' or 'l': next = c; break;
                    case 'U' or 'L': all = c; break;
                    case 'E' or 'e': all = next = 'E'; break;
                    default: Add(c.ToString()); break;
                }
            }
        }
        return result.ToString();

        void Add(string added)
        {
            if (added.Length == 0) return;
            added = all == 'U' ? added.ToUpperInvariant() : all == 'L' ? added.ToLowerInvariant() : added;
            if (next != 'E') added = (next == 'u' ? char.ToUpperInvariant(added[0]) : char.ToLowerInvariant(added[0])) + added[1..];
            next = 'E';
            result.Append(added);
        }
    }
}

/// <summary>Writes a pattern of Vim as a .NET regular expression.</summary>
internal static class VimPattern
{
    private const string Newline = "\\r?\\n";

    /// <summary>Translates a pattern.</summary>
    /// <param name="pattern">The pattern.</param>
    /// <param name="ignoreCase">What <c>\c</c> and <c>\C</c> in it say, or null.</param>
    /// <param name="spansLines">Whether it can match a line end.</param>
    /// <returns>The expression.</returns>
    /// <exception cref="FormatException">It uses something that is not there; the message says what.</exception>
    public static string Translate(string pattern, out bool? ignoreCase, out bool spansLines)
    {
        ignoreCase = null;
        spansLines = false;
        var result = new StringBuilder();
        // 'v' very magic, 'm' magic (as Vim starts), 'M' and 'V' less.
        char magic = 'm';
        int depth = 0;
        bool ends = false;
        // Whether a branch begins here, where ^ is the start of a line and * is a star.
        bool first = true;
        for (int at = 0; at < pattern.Length; at++)
        {
            char c = pattern[at];
            bool escaped = c == '\\' && at + 1 < pattern.Length;
            if (escaped) c = pattern[++at];
            bool wasFirst = first;
            first = false;
            if ("()|+=?{<>@&%".Contains(c, StringComparison.Ordinal) && escaped != (magic == 'v'))
            {
                switch (c)
                {
                    case '(':
                        result.Append('(');
                        depth++;
                        first = true;
                        break;
                    case ')':
                        result.Append(')');
                        depth--;
                        break;
                    case '|':
                        result.Append('|');
                        first = true;
                        break;
                    case '+': result.Append('+'); break;
                    case '=' or '?': result.Append('?'); break;
                    case '<': result.Append(@"(?<!\w)(?=\w)"); break;
                    case '>': result.Append(@"(?<=\w)(?!\w)"); break;
                    case '{': result.Append(Repetition(pattern, ref at)); break;
                    case '%' when at + 1 < pattern.Length && pattern[at + 1] == '(':
                        at++;
                        result.Append("(?:");
                        depth++;
                        first = true;
                        break;
                    default: throw new FormatException("\\" + c + " cannot be used in a pattern here.");
                }
                continue;
            }
            if (c is '*' or '.' or '[' && escaped == (magic is 'M' or 'V'))
            {
                if (c == '.') result.Append(@"[^\r\n]");
                else if (c == '*') result.Append(wasFirst ? "\\*" : "*");
                else if (Set(pattern, ref at, ref spansLines) is { } set) result.Append(set);
                else result.Append("\\[");
                continue;
            }
            if (!escaped)
            {
                if (c == '^' && (wasFirst || magic == 'v'))
                {
                    result.Append(@"(?<![^\n])");
                    first = true;
                }
                else if (c == '$' && (magic == 'v' || EndsBranch(pattern, at + 1))) result.Append(@"(?<!\r)(?=\r?\n|\z)");
                else result.Append(Regex.Escape(c.ToString()));
                continue;
            }
            switch (c)
            {
                case 'v' or 'm' or 'M' or 'V':
                    magic = c;
                    first = wasFirst;
                    break;
                case 'c' or 'C':
                    ignoreCase = c == 'c';
                    first = wasFirst;
                    break;
                case 'n':
                    result.Append(Newline);
                    spansLines = first = true;
                    break;
                case 't': result.Append("\\t"); break;
                case >= '1' and <= '9': result.Append("(?:\\").Append(c).Append(')'); break;
                case 'z' when at + 1 < pattern.Length && pattern[at + 1] is 's' or 'e':
                    if (depth != 0) throw new FormatException("\\z" + pattern[at + 1] + " cannot be used inside \\( \\).");
                    if (pattern[++at] == 's') result.Insert(0, "(?<=").Append(')');
                    else if (!ends)
                    {
                        result.Append("(?=");
                        ends = true;
                    }
                    break;
                case '_' when at + 1 < pattern.Length && pattern[at + 1] is '.' or 's':
                    result.Append(pattern[++at] == '.' ? @"[\s\S]" : @"[ \t\r\n]");
                    spansLines = true;
                    break;
                default: result.Append(Class(c) is { } known ? known : char.IsAsciiLetterOrDigit(c) || c == '_' ? throw new FormatException("\\" + c + " cannot be used in a pattern here.") : Regex.Escape(c.ToString())); break;
            }
        }
        if (ends) result.Append(')');
        return result.ToString();
    }

    // Whether $ is the end of a line: at the end, or before \) \| \n.
    private static bool EndsBranch(string pattern, int at) => at >= pattern.Length || pattern[at] == '\\' && at + 1 < pattern.Length && (pattern[at + 1] is ')' or '|' or 'n' || pattern.AsSpan(at).StartsWith("\\ze"));

    private static string? Class(char c) => c switch
    {
        's' => @"[ \t]",
        'S' => @"[^ \t\r\n]",
        'd' => "[0-9]",
        'D' => @"[^0-9\r\n]",
        'w' => "[0-9A-Za-z_]",
        'W' => @"[^0-9A-Za-z_\r\n]",
        'h' => "[A-Za-z_]",
        'H' => @"[^A-Za-z_\r\n]",
        'a' => "[A-Za-z]",
        'A' => @"[^A-Za-z\r\n]",
        'l' => "(?-i:[a-z])",
        'L' => @"(?-i:[^a-z\r\n])",
        'u' => "(?-i:[A-Z])",
        'U' => @"(?-i:[^A-Z\r\n])",
        'x' => "[0-9A-Fa-f]",
        'X' => @"[^0-9A-Fa-f\r\n]",
        _ => null,
    };

    // {n,m} after its brace; with a minus as few as possible.
    private static string Repetition(string pattern, ref int at)
    {
        int close = pattern.IndexOf('}', at);
        if (close < 0) throw new FormatException("The } of a repetition is missing.");
        string inside = pattern[(at + 1)..close].TrimEnd('\\');
        at = close;
        string lazy = string.Empty;
        if (inside.StartsWith('-'))
        {
            lazy = "?";
            inside = inside[1..];
        }
        if (inside is "" or ",") return "*" + lazy;
        string[] numbers = inside.Split(',');
        if (numbers.Length > 2 || numbers.Any(number => number.Length > 4 || number.Any(digit => !char.IsAsciiDigit(digit)))) throw new FormatException("A repetition is written \\{2,5}.");
        return "{" + (numbers[0].Length == 0 ? "0" : numbers[0]) + (numbers.Length == 2 ? "," + numbers[1] : string.Empty) + "}" + lazy;
    }

    // [...] from its bracket; null when it is never closed, which makes the bracket a plain one.
    private static string? Set(string pattern, ref int at, ref bool spansLines)
    {
        int next = at + 1;
        bool negated = next < pattern.Length && pattern[next] == '^';
        if (negated) next++;
        var set = new StringBuilder(negated ? @"[^\r\n" : "[");
        bool newline = false;
        for (int begin = next; next < pattern.Length; next++)
        {
            char c = pattern[next];
            if (c == ']' && next > begin)
            {
                at = next;
                spansLines |= newline;
                return set.Append(']').ToString();
            }
            if (c == '[' && next + 1 < pattern.Length && pattern[next + 1] == ':' && pattern.IndexOf(":]", next + 2, StringComparison.Ordinal) is var close and > 0
                && Named(pattern[(next + 2)..close]) is { } named)
            {
                set.Append(named);
                next = close + 1;
                continue;
            }
            if (c == '\\' && next + 1 < pattern.Length && pattern[next + 1] is 'n' or 't' or '\\' or ']' or '^' or '-')
            {
                c = pattern[++next];
                if (c == 'n')
                {
                    set.Append("\\r\\n");
                    newline = !negated;
                    continue;
                }
                if (c == 't') c = '\t';
            }
            set.Append(Code(c));
            // A range such as a-z; a minus at the end is one.
            if (next + 2 < pattern.Length && pattern[next + 1] == '-' && pattern[next + 2] is not (']' or '\\'))
            {
                set.Append('-').Append(Code(pattern[next + 2]));
                next += 2;
            }
        }
        return null;
    }

    private static string Code(char c) => char.IsAsciiLetterOrDigit(c) ? c.ToString() : "\\u" + ((int)c).ToString("X4", CultureInfo.InvariantCulture);

    private static string? Named(string name) => name switch
    {
        "alpha" => "A-Za-z",
        "digit" => "0-9",
        "alnum" => "0-9A-Za-z",
        "lower" => "a-z",
        "upper" => "A-Z",
        "space" => " \\t",
        "blank" => " \\t",
        "xdigit" => "0-9A-Fa-f",
        "punct" => @"!-/:-@\[-`{-~",
        _ => null,
    };
}
