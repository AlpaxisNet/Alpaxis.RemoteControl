namespace RemoteControl.Scripting;

/// <summary>What a Vim text object covers.</summary>
/// <param name="Start">The first offset.</param>
/// <param name="End">The offset after the last one.</param>
/// <param name="Linewise">Whether it is whole lines.</param>
public readonly record struct VimObject(int Start, int End, bool Linewise);

/// <summary>
/// The movements and text objects of Vim over a <see cref="string"/>, independent of any control. Words are those of Vim: letters,
/// digits and <c>_</c> are one kind, other characters another, and a WORD (<c>big</c>) is anything between blanks.
/// </summary>
public static class VimText
{
    /// <summary>The offset where the line of an offset starts.</summary>
    /// <param name="text">The text.</param>
    /// <param name="offset">The offset.</param>
    /// <returns>The offset.</returns>
    public static int LineStart(string text, int offset)
    {
        while (offset > 0 && text[offset - 1] != '\n') offset--;
        return offset;
    }

    /// <summary>The offset where the line of an offset ends, before its line end.</summary>
    /// <param name="text">The text.</param>
    /// <param name="offset">The offset.</param>
    /// <returns>The offset.</returns>
    public static int LineEnd(string text, int offset)
    {
        int end = text.IndexOf('\n', offset);
        if (end < 0) return text.Length;
        return end > 0 && text[end - 1] == '\r' && end > LineStart(text, offset) ? end - 1 : end;
    }

    /// <summary>The offset where the next line starts, or the end of the text.</summary>
    /// <param name="text">The text.</param>
    /// <param name="offset">The offset.</param>
    /// <returns>The offset.</returns>
    public static int NextLine(string text, int offset)
    {
        int end = text.IndexOf('\n', offset);
        return end < 0 ? text.Length : end + 1;
    }

    /// <summary>The first character of the line that is not blank, or the end of a blank line.</summary>
    /// <param name="text">The text.</param>
    /// <param name="offset">An offset in the line.</param>
    /// <returns>The offset.</returns>
    public static int FirstNonBlank(string text, int offset)
    {
        int at = LineStart(text, offset);
        while (at < text.Length && text[at] is ' ' or '\t') at++;
        return at;
    }

    /// <summary>The start of the next word (<c>w</c>, <c>W</c>); an empty line is a word.</summary>
    /// <param name="text">The text.</param>
    /// <param name="offset">Where to start.</param>
    /// <param name="big">Whether words are only divided by blanks.</param>
    /// <returns>The offset.</returns>
    public static int NextWord(string text, int offset, bool big)
    {
        int at = offset;
        if (at >= text.Length) return text.Length;
        int kind = Kind(text[at], big);
        if (kind != 0) while (at < text.Length && Kind(text[at], big) == kind) at++;
        while (at < text.Length && Kind(text[at], big) == 0)
        {
            if (at > offset && IsEmptyLine(text, at)) return at;
            at++;
        }
        return at;
    }

    /// <summary>The last character of the word (<c>e</c>, <c>E</c>).</summary>
    /// <param name="text">The text.</param>
    /// <param name="offset">Where to start.</param>
    /// <param name="big">Whether words are only divided by blanks.</param>
    /// <returns>The offset.</returns>
    public static int WordEnd(string text, int offset, bool big)
    {
        int at = offset + 1;
        while (at < text.Length && Kind(text[at], big) == 0) at++;
        if (at >= text.Length) return Math.Max(0, text.Length - 1);
        int kind = Kind(text[at], big);
        while (at + 1 < text.Length && Kind(text[at + 1], big) == kind) at++;
        return at;
    }

    /// <summary>The start of the word before (<c>b</c>, <c>B</c>).</summary>
    /// <param name="text">The text.</param>
    /// <param name="offset">Where to start.</param>
    /// <param name="big">Whether words are only divided by blanks.</param>
    /// <returns>The offset.</returns>
    public static int PreviousWord(string text, int offset, bool big)
    {
        int at = offset - 1;
        while (at >= 0 && Kind(text[at], big) == 0)
        {
            if (IsEmptyLine(text, at)) return at;
            at--;
        }
        if (at < 0) return 0;
        int kind = Kind(text[at], big);
        while (at > 0 && Kind(text[at - 1], big) == kind) at--;
        return at;
    }

    /// <summary>The last character of the word before (<c>ge</c>, <c>gE</c>).</summary>
    /// <param name="text">The text.</param>
    /// <param name="offset">Where to start.</param>
    /// <param name="big">Whether words are only divided by blanks.</param>
    /// <returns>The offset.</returns>
    public static int PreviousWordEnd(string text, int offset, bool big)
    {
        int at = Math.Min(offset, text.Length - 1);
        if (at < 0) return 0;
        int kind = Kind(text[at], big);
        if (kind != 0) while (at >= 0 && Kind(text[at], big) == kind) at--;
        while (at >= 0 && Kind(text[at], big) == 0) at--;
        return Math.Max(0, at);
    }

    /// <summary>The blank line after or before a paragraph (<c>}</c>, <c>{</c>), or the end or start of the text.</summary>
    /// <param name="text">The text.</param>
    /// <param name="offset">Where to start.</param>
    /// <param name="forward">Towards the end.</param>
    /// <returns>The offset.</returns>
    public static int Paragraph(string text, int offset, bool forward)
    {
        int at = LineStart(text, offset);
        bool written = LineEnd(text, at) > at;
        while (true)
        {
            if (forward)
            {
                int next = NextLine(text, at);
                if (next >= text.Length) return text.Length;
                at = next;
            }
            else
            {
                if (at == 0) return 0;
                at = LineStart(text, at - 1);
            }
            bool empty = LineEnd(text, at) == at;
            if (empty && written) return at;
            written |= !empty;
        }
    }

    /// <summary>A character in the line (<c>f</c>, <c>F</c>, <c>t</c>, <c>T</c>).</summary>
    /// <param name="text">The text.</param>
    /// <param name="offset">Where to start.</param>
    /// <param name="wanted">The character.</param>
    /// <param name="forward">Towards the line end.</param>
    /// <param name="till">Stop beside it instead of on it.</param>
    /// <param name="count">Which one, from 1.</param>
    /// <returns>The offset, or null when the line does not have it.</returns>
    public static int? FindInLine(string text, int offset, char wanted, bool forward, bool till, int count)
    {
        int start = LineStart(text, offset);
        int end = LineEnd(text, offset);
        int step = forward ? 1 : -1;
        for (int at = offset + step; at >= start && at < end; at += step)
            if (text[at] == wanted && --count == 0) return till ? at - step : at;
        return null;
    }

    /// <summary>A text object (<c>iw</c>, <c>a"</c>, <c>i{</c>, <c>ap</c> and so on).</summary>
    /// <param name="text">The text.</param>
    /// <param name="offset">The caret.</param>
    /// <param name="kind">Its letter: <c>w W " ' ` ( ) b [ ] { } B p</c>.</param>
    /// <param name="around">With what is around it (<c>a</c>) instead of only what is inside (<c>i</c>).</param>
    /// <returns>The object, or null when there is none at the caret.</returns>
    public static VimObject? Object(string text, int offset, char kind, bool around) => kind switch
    {
        'w' or 'W' => Word(text, offset, kind == 'W', around),
        '"' or '\'' or '`' => Quoted(text, offset, kind, around),
        '(' or ')' or 'b' => Bracketed(text, offset, '(', around),
        '[' or ']' => Bracketed(text, offset, '[', around),
        '{' or '}' or 'B' => Bracketed(text, offset, '{', around),
        'p' => ParagraphObject(text, offset, around),
        _ => null,
    };

    /// <summary>Whether a letter names a text object.</summary>
    /// <param name="kind">The letter.</param>
    /// <returns>Whether <see cref="Object"/> knows it.</returns>
    public static bool IsObject(char kind) => kind is 'w' or 'W' or '"' or '\'' or '`' or '(' or ')' or 'b' or '[' or ']' or '{' or '}' or 'B' or 'p';

    private static VimObject? Word(string text, int offset, bool big, bool around)
    {
        int lineStart = LineStart(text, offset);
        int lineEnd = LineEnd(text, offset);
        if (lineStart == lineEnd || offset >= lineEnd) return null;
        int kind = Kind(text[offset], big);
        int start = offset;
        int end = offset + 1;
        while (start > lineStart && Kind(text[start - 1], big) == kind) start--;
        while (end < lineEnd && Kind(text[end], big) == kind) end++;
        if (!around) return new VimObject(start, end, false);
        if (kind == 0)
        {
            // On blanks: they and the word after them.
            if (end < lineEnd)
            {
                int next = Kind(text[end], big);
                while (end < lineEnd && Kind(text[end], big) == next) end++;
            }
            return new VimObject(start, end, false);
        }
        int after = end;
        while (after < lineEnd && Kind(text[after], big) == 0) after++;
        if (after > end) return new VimObject(start, after, false);
        while (start > lineStart && Kind(text[start - 1], big) == 0) start--;
        return new VimObject(start, end, false);
    }

    private static VimObject? Quoted(string text, int offset, char quote, bool around)
    {
        int end = LineEnd(text, offset);
        int open = -1;
        for (int at = LineStart(text, offset); at < end; at++)
        {
            if (text[at] == '\\') at++;
            else if (text[at] == quote)
            {
                if (open < 0) open = at;
                else if (at < offset) open = -1;
                // The string the caret is in, or else the first one after it.
                else
                {
                    if (!around) return new VimObject(open + 1, at, false);
                    int after = at + 1;
                    while (after < end && text[after] is ' ' or '\t') after++;
                    return new VimObject(open, after, false);
                }
            }
        }
        return null;
    }

    private static VimObject? Bracketed(string text, int offset, char kind, bool around)
    {
        // Pairs are listed as they close, so the first that surrounds the caret is the innermost.
        foreach (CodePair pair in CodePairs.Find(text))
        {
            if (pair.Kind != kind || pair.Open > offset || pair.Close < offset) continue;
            if (around) return new VimObject(pair.Open, pair.Close + 1, false);
            int start = pair.Open + 1;
            int closing = LineStart(text, pair.Close);
            // A block over several lines: the lines between its brackets.
            if (LineEnd(text, start) == start && FirstNonBlank(text, pair.Close) == pair.Close && closing > NextLine(text, start)) return new VimObject(NextLine(text, start), closing, true);
            return new VimObject(start, pair.Close, false);
        }
        return null;
    }

    private static VimObject? ParagraphObject(string text, int offset, bool around)
    {
        if (text.Length == 0) return null;
        bool Blank(int at) => text.AsSpan(at, LineEnd(text, at) - at).Trim().Length == 0;
        int start = LineStart(text, Math.Min(offset, text.Length));
        int end = NextLine(text, start);
        bool blank = Blank(start);
        while (start > 0 && Blank(LineStart(text, start - 1)) == blank) start = LineStart(text, start - 1);
        void Take(bool blanks)
        {
            while (end < text.Length && Blank(end) == blanks) end = NextLine(text, end);
        }
        Take(blank);
        if (around) Take(!blank);
        return new VimObject(start, end, true);
    }

    private static bool IsEmptyLine(string text, int at) => text[at] == '\n' && (at == 0 || text[at - 1] == '\n') || text[at] == '\r' && (at == 0 || text[at - 1] == '\n');

    // 0 for blanks, 1 for the characters of words, 2 for the others.
    private static int Kind(char c, bool big) => char.IsWhiteSpace(c) ? 0 : big || char.IsLetterOrDigit(c) || c == '_' ? 1 : 2;
}
