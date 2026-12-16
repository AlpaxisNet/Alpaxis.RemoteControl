namespace RemoteControl.Scripting;

/// <summary>A block of a script that can be folded: from its opening <c>{</c> (or <c>/*</c>) to just after its closing <c>}</c> (or <c>*/</c>).</summary>
/// <param name="Start">The offset of the opening <c>{</c> or <c>/*</c>.</param>
/// <param name="End">The offset just after the matching <c>}</c> or <c>*/</c>.</param>
public readonly record struct FoldRegion(int Start, int End);

/// <summary>Finds the blocks of a GS2 script that the editor can fold: braces that close on another line and multi-line block comments.</summary>
public static class Gs2Folding
{
    /// <summary>The most regions returned; a script with more has the first ones in text order folded.</summary>
    public const int MaximumRegions = 5000;

    /// <summary>
    /// Reads the text once, front to back, and returns its foldable regions in text order (by start, an outer block before the ones inside it).
    /// Braces inside strings and comments do not count; a <c>{</c> that never closes and a stray <c>}</c> make no region; a region whose
    /// two ends are on the same line is left out. Never throws.
    /// </summary>
    /// <param name="text">The script.</param>
    /// <returns>At most <see cref="MaximumRegions"/> regions.</returns>
    public static IReadOnlyList<FoldRegion> Regions(string? text)
    {
        if (string.IsNullOrEmpty(text)) return Array.Empty<FoldRegion>();
        var found = new List<FoldRegion>();
        // The open braces: their offsets and the number of the line each is on (counted from 0).
        var openOffsets = new List<int>();
        var openLines = new List<int>();
        int line = 0;
        int i = 0;
        int length = text.Length;
        while (i < length)
        {
            char c = text[i];
            switch (c)
            {
                case '\n':
                    line++;
                    i++;
                    break;
                case '\r':
                    line++;
                    i += i + 1 < length && text[i + 1] == '\n' ? 2 : 1;
                    break;
                case '"' or '\'':
                    i = SkipString(text, i);
                    break;
                case '/' when i + 1 < length && text[i + 1] == '/':
                    i += 2;
                    while (i < length && text[i] != '\n' && text[i] != '\r') i++;
                    break;
                case '/' when i + 1 < length && text[i + 1] == '*':
                    {
                        int start = i;
                        int startLine = line;
                        i += 2;
                        bool closed = false;
                        while (i < length)
                        {
                            char d = text[i];
                            if (d == '*' && i + 1 < length && text[i + 1] == '/')
                            {
                                i += 2;
                                closed = true;
                                break;
                            }
                            if (d == '\n') line++;
                            else if (d == '\r')
                            {
                                line++;
                                if (i + 1 < length && text[i + 1] == '\n') i++;
                            }
                            i++;
                        }
                        if (closed && line > startLine) found.Add(new FoldRegion(start, i));
                    }
                    break;
                case '{':
                    openOffsets.Add(i);
                    openLines.Add(line);
                    i++;
                    break;
                case '}':
                    i++;
                    if (openOffsets.Count > 0)
                    {
                        int last = openOffsets.Count - 1;
                        if (openLines[last] != line) found.Add(new FoldRegion(openOffsets[last], i));
                        openOffsets.RemoveAt(last);
                        openLines.RemoveAt(last);
                    }
                    break;
                default:
                    i++;
                    break;
            }
        }
        found.Sort(static (a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : b.End.CompareTo(a.End));
        if (found.Count > MaximumRegions) found.RemoveRange(MaximumRegions, found.Count - MaximumRegions);
        return found;
    }

    // The offset after the string that starts at the quote at `start`: after its closing quote, or at the end of the line when it is not closed.
    private static int SkipString(string text, int start)
    {
        char quote = text[start];
        int i = start + 1;
        while (i < text.Length)
        {
            char c = text[i];
            if (c == '\n' || c == '\r') return i;
            if (c == '\\' && i + 1 < text.Length && text[i + 1] != '\n' && text[i + 1] != '\r')
            {
                i += 2;
                continue;
            }
            i++;
            if (c == quote) return i;
        }
        return i;
    }
}
