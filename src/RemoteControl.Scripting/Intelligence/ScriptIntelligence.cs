using RemoteControl.Scripting.Semantics;

namespace RemoteControl.Scripting.Intelligence;

/// <summary>
/// The editor's language features that know the place they are asked at: what the script declares there, what the object before
/// a dot is, and the classes the script imports and joins, read through the class source. Each request answers from one
/// <see cref="IntelligenceContext"/> and does bounded work. A request that has no opinion answers null, and the editor then does
/// what it did before this layer existed.
/// </summary>
public static partial class ScriptIntelligence
{
    /// <summary>The most proposals a completion by context gives; the editor's list scrolls.</summary>
    public const int MaximumProposals = 150;

    // The longest word, dynamic name or class name a request works with.
    private const int MaxName = 128;

    /// <summary>
    /// The completion proposals at a caret, by context (the first that applies): after <c>function</c>, the events of the side;
    /// after <c>new</c>, what can be made; inside the string of <c>scope.("</c>, the names known in that scope; after a dot, the
    /// members of the object before it; after <c>Class::</c>, the public functions of the class; nothing inside a comment; inside
    /// the first string of a finder, the names of its list (not ranked or counted by use), and nothing inside any other string;
    /// otherwise the variables, parameters and functions of the script, the
    /// functions of the classes it joins and imports, then the API.
    /// </summary>
    /// <param name="context">The model of the script (its text is the text the caret is in) and what goes with it.</param>
    /// <param name="caret">The caret offset in the model's text; it is kept inside the text.</param>
    /// <param name="trigger">How the completion was asked for: while typing, a word of one character gives no proposals.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    /// <returns>
    /// At most <see cref="MaximumProposals"/> proposals, best first; null when this layer has no opinion (no model, a text too
    /// large to analyse, an object that is not known, or a failure), in which case the old completion applies.
    /// </returns>
    /// <exception cref="OperationCanceledException">The token was cancelled. Nothing else is thrown.</exception>
    public static CompletionResult? Complete(IntelligenceContext context, int caret, CompletionTrigger trigger, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (context?.Model is null || EditorLimits.IsLargeContent(context.Model.Text))
            {
                return null;
            }

            return new CompletionRequest(context, caret, trigger, cancellationToken).Run();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>What a place of the text is, as the tokenizer reads it.</summary>
    internal enum LexicalKind
    {
        /// <summary>Code.</summary>
        Code,

        /// <summary>Inside a <c>//</c> or <c>/* */</c> comment.</summary>
        Comment,

        /// <summary>Inside a string literal.</summary>
        String,
    }

    /// <summary>What a place is, and for a string the offset of its opening quote.</summary>
    internal readonly record struct Lexical(LexicalKind Kind, int StringStart);

    /// <summary>
    /// Whether an offset is in code, a comment or a string, read from the start of the text the way <c>Gs2Tokenizer</c> reads
    /// it: a string runs to its closing quote, even on a later line, or to the end of its line when it is never closed. An
    /// offset right after a closing quote or <c>*/</c> is code; one right after the opening quote is in the string.
    /// </summary>
    internal static Lexical LexicalAt(string text, int offset)
    {
        int end = Math.Clamp(offset, 0, text.Length);
        int unterminatedDouble = -1;
        int unterminatedSingle = -1;
        int index = 0;
        while (index < end)
        {
            char character = text[index];
            char next = index + 1 < text.Length ? text[index + 1] : '\0';
            if (character == '/' && next == '/')
            {
                int lineEnd = text.IndexOf('\n', index);
                if (end >= index + 2 && (lineEnd < 0 || end <= lineEnd))
                {
                    return new Lexical(LexicalKind.Comment, -1);
                }

                index = lineEnd < 0 ? text.Length : lineEnd;
                continue;
            }

            if (character == '/' && next == '*')
            {
                int close = index + 2 <= text.Length ? text.IndexOf("*/", index + 2, StringComparison.Ordinal) : -1;
                int after = close < 0 ? text.Length : close + 2;
                if (end >= index + 2 && (close < 0 || end < after))
                {
                    return new Lexical(LexicalKind.Comment, -1);
                }

                index = after;
                continue;
            }

            if (character is '"' or '\'')
            {
                int start = index;
                int after = -1;
                int known = character == '"' ? unterminatedDouble : unterminatedSingle;
                if (known < 0 || start <= known)
                {
                    for (int scan = start + 1; scan < text.Length; scan++)
                    {
                        if (text[scan] == '\\')
                        {
                            scan++;
                            continue;
                        }

                        if (text[scan] == character)
                        {
                            after = scan + 1;
                            break;
                        }
                    }
                }

                if (after < 0)
                {
                    // Never closed: the tokenizer ends it at its line break, and a later quote of the same kind is unclosed too.
                    if (character == '"')
                    {
                        unterminatedDouble = start;
                    }
                    else
                    {
                        unterminatedSingle = start;
                    }

                    int lineBreak = text.IndexOf('\n', start);
                    int stop = lineBreak < 0 ? text.Length : lineBreak;
                    if (end <= stop)
                    {
                        return new Lexical(LexicalKind.String, start);
                    }

                    index = stop;
                    continue;
                }

                if (end < after)
                {
                    return new Lexical(LexicalKind.String, start);
                }

                index = after;
                continue;
            }

            if (Gs2Tokenizer.IsIdentifierStart(character))
            {
                // A whole word is skipped, so a quote or a slash is only looked at where a token can start.
                index++;
                while (index < end && Gs2Tokenizer.IsIdentifierPart(text[index]))
                {
                    index++;
                }

                continue;
            }

            index++;
        }

        return new Lexical(LexicalKind.Code, -1);
    }

    // Whether the word right before an offset, past spaces and tabs on the same line, is a given keyword (without case) that
    // is a whole word and not a member after a dot.
    private static bool AfterKeyword(string text, int offset, string keyword)
    {
        int end = offset;
        while (end > 0 && text[end - 1] is ' ' or '\t')
        {
            end--;
        }

        int start = end - keyword.Length;
        if (end == offset || start < 0 || string.Compare(text, start, keyword, 0, keyword.Length, StringComparison.OrdinalIgnoreCase) != 0)
        {
            return false;
        }

        return start == 0 || !(Gs2Tokenizer.IsIdentifierPart(text[start - 1]) || text[start - 1] == '.');
    }

    // The identifier that ends right before an offset (empty when there is none or it is longer than a name may be), and
    // whether a dot comes right before it.
    private static string WordBefore(string text, int end, out bool afterDot)
    {
        int start = end;
        while (start > 0 && end - start <= MaxName && TextHelpers.IsWordCharacterBefore(text, start, out int previous))
        {
            start = previous;
        }

        afterDot = start > 0 && text[start - 1] == '.';
        if (start == end || end - start > MaxName || !Gs2Tokenizer.IsIdentifierStart(text[start]) || TextHelpers.IsDigit(text[start]))
        {
            return string.Empty;
        }

        return text.Substring(start, end - start);
    }

    // The scope word of "scope.(" right before the opening quote of a string (a "@" may come between), in lower case, or null.
    private static string? DynamicScopeBefore(string text, int quote)
    {
        int index = SkipSpacesBack(text, quote);
        if (index > 0 && text[index - 1] == '@')
        {
            index = SkipSpacesBack(text, index - 1);
        }

        if (index == 0 || text[index - 1] != '(')
        {
            return null;
        }

        index = SkipSpacesBack(text, index - 1);
        if (index == 0 || text[index - 1] != '.')
        {
            return null;
        }

        string word = WordBefore(text, index - 1, out bool afterDot);
        return word.Length > 0 && !afterDot && ScriptModel.IsVariableScope(word) ? ScriptModel.FoldName(word) : null;
    }

    // The list a string is the first argument of, when it comes right after "name(" and the name is a finder or another function of
    // the server that takes a name of the game (not "x = ...", not a later argument, not a string that goes on with "@").
    private static FinderList? FinderBefore(string text, int quote)
    {
        int open = SkipSpacesBack(text, quote);
        if (open == 0 || text[open - 1] != '(')
        {
            return null;
        }

        string word = WordBefore(text, SkipSpacesBack(text, open - 1), out bool afterDot);
        return word.Length == 0 ? null : FinderNames.ListFor(word, afterDot);
    }

    // Whether a name of the game can be offered: it has text, and nothing a string cannot hold (a control character).
    private static bool IsWritableName(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > MaxName)
        {
            return false;
        }

        foreach (char character in name)
        {
            if (char.IsControl(character))
            {
                return false;
            }
        }

        return true;
    }

    private static int SkipSpacesBack(string text, int index)
    {
        while (index > 0 && char.IsWhiteSpace(text[index - 1]))
        {
            index--;
        }

        return index;
    }

    // Whether a name can be written as it is: a letter, '_' or '$', then letters, digits, '_' and '$'.
    private static bool IsPlainName(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > MaxName || !Gs2Tokenizer.IsIdentifierStart(name[0]))
        {
            return false;
        }

        foreach (char character in name)
        {
            if (!Gs2Tokenizer.IsIdentifierPart(character))
            {
                return false;
            }
        }

        return true;
    }

    // A name written inside a string of the given quote.
    private static string Escape(string name, char quote) =>
        name.Replace("\\", "\\\\", StringComparison.Ordinal).Replace(quote.ToString(), "\\" + quote, StringComparison.Ordinal);
}
