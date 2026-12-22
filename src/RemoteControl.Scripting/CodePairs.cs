namespace RemoteControl.Scripting;

/// <summary>A pair of brackets or quotes of a script.</summary>
/// <param name="Open">The offset of the opening character.</param>
/// <param name="Close">The offset of the closing character.</param>
/// <param name="Kind">The opening character: <c>(</c>, <c>[</c>, <c>{</c>, <c>"</c> or <c>'</c>.</param>
public readonly record struct CodePair(int Open, int Close, char Kind);

/// <summary>
/// The matching brackets and quotes of a script, for the editor commands that jump between them or select what is inside. Brackets in
/// strings and comments do not count; a bracket without a partner is left out.
/// </summary>
public static class CodePairs
{
    /// <summary>Finds every pair.</summary>
    /// <param name="text">The script.</param>
    /// <returns>The pairs, in the order they close.</returns>
    public static IReadOnlyList<CodePair> Find(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var pairs = new List<CodePair>();
        var open = new List<(char Kind, int Offset)>();
        int index = 0;
        while (index < text.Length)
        {
            char c = text[index];
            if (c == '/' && index + 1 < text.Length && text[index + 1] is '/' or '*')
            {
                int end = text[index + 1] == '/' ? text.IndexOf('\n', index) : text.IndexOf("*/", index + 2, StringComparison.Ordinal);
                if (end < 0) break;
                index = text[index + 1] == '/' ? end : end + 2;
                continue;
            }
            if (c is '"' or '\'')
            {
                int end = index + 1;
                while (end < text.Length && text[end] != c && text[end] is not ('\n' or '\r')) end += text[end] == '\\' && end + 1 < text.Length ? 2 : 1;
                if (end < text.Length && text[end] == c)
                {
                    pairs.Add(new CodePair(index, end, c));
                    index = end + 1;
                }
                else index++;
                continue;
            }
            if (c is '(' or '[' or '{') open.Add((c, index));
            else if (c is ')' or ']' or '}')
            {
                char kind = c == ')' ? '(' : c == ']' ? '[' : '{';
                int at = open.FindLastIndex(item => item.Kind == kind);
                if (at >= 0)
                {
                    pairs.Add(new CodePair(open[at].Offset, index, kind));
                    // What was opened inside and never closed has no partner.
                    open.RemoveRange(at, open.Count - at);
                }
            }
            index++;
        }
        return pairs;
    }

    /// <summary>
    /// Where the caret goes to reach the partner of a bracket: the one at the offset (or just before it) jumps to its partner, and
    /// anywhere else inside brackets the caret goes to the closing one.
    /// </summary>
    /// <param name="text">The script.</param>
    /// <param name="offset">The caret.</param>
    /// <returns>The offset of the bracket to go to, or null when there is none.</returns>
    public static int? Partner(string text, int offset)
    {
        CodePair[] brackets = Find(text).Where(pair => pair.Kind is '(' or '[' or '{').ToArray();
        foreach (int at in new[] { offset, offset - 1 })
        {
            foreach (CodePair pair in brackets)
            {
                if (pair.Open == at) return pair.Close;
                if (pair.Close == at) return pair.Open;
            }
        }
        // Pairs are listed as they close, so the first that surrounds the caret is the innermost.
        foreach (CodePair pair in brackets)
            if (pair.Open < offset && offset <= pair.Close) return pair.Close;
        return null;
    }
}
