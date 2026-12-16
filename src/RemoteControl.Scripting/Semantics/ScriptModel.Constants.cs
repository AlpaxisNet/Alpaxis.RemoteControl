namespace RemoteControl.Scripting.Semantics;

// The constants of a script, read as the server reads "const NAME = expression;": the word const (lower case), a name, "=", an
// expression and an optional ";", at any depth of the script. The server compiles the part before //#CLIENTSIDE and the part after
// it as two scripts, replaces a constant by its value from its declaration on (a use before it is an ordinary variable), compares
// names with their case, and when a name is declared twice the last value is the one it puts everywhere.
public sealed partial class ScriptModel
{
    /// <summary>The most constants kept.</summary>
    internal const int MaxConstants = 20_000;

    // The most tokens read for the value of one constant, and the most lines and characters of the comment kept as its documentation.
    private const int MaxConstantTokens = 256;
    private const int MaxDocLines = 32;
    private const int MaxDocLength = 2000;

    /// <summary>
    /// The constant a name written at an offset stands for, as the server sees it: a constant of the same part of the script, with the
    /// same spelling (case counts), declared before the offset; or the declaration whose name is at the offset.
    /// </summary>
    /// <param name="name">The name as written.</param>
    /// <param name="offset">Where it is written.</param>
    /// <returns>
    /// The declaration at the offset, else the last declaration of the name in that part (the server puts the last value everywhere),
    /// or null when the name is no constant there.
    /// </returns>
    public ConstantInfo? FindConstant(string name, int offset)
    {
        if (string.IsNullOrEmpty(name) || _constants.Count == 0)
        {
            return null;
        }

        ScriptSide side = SideAt(offset);
        ConstantInfo? last = null;
        bool known = false;
        foreach (ConstantInfo constant in _constants)
        {
            if (constant.Side != side || !constant.Name.Equals(name, StringComparison.Ordinal))
            {
                continue;
            }

            if (offset >= constant.NameStart && offset <= constant.NameStart + constant.Name.Length)
            {
                return constant;
            }

            known |= constant.End <= offset;
            last = constant;
        }

        return known ? last : null;
    }

    /// <summary>The constants a name may stand for at an offset: those of its part of the script declared before it, in the order written.</summary>
    /// <param name="offset">An offset in the text.</param>
    /// <returns>The constants.</returns>
    public IEnumerable<ConstantInfo> ConstantsKnownAt(int offset)
    {
        ScriptSide side = SideAt(offset);
        foreach (ConstantInfo constant in _constants)
        {
            if (constant.Side == side && constant.End <= offset)
            {
                yield return constant;
            }
        }
    }

    private sealed partial class StructureReader
    {
        public List<ConstantInfo> Constants { get; } = [];

        // Words of the language that may stand in a value; any other ends it (a statement that follows without a ";").
        private static bool IsValueWord(string word) => word is "true" or "false" or "null" or "NULL" or "new" or "int" or "float" or "in" or "xor";

        // "const NAME = expression [;]". The tokens of the value are read again by the main loop, so a "new Gui...() {" or a brace
        // in it still counts there.
        private void ReadConst(int index)
        {
            int name = index + 1;
            if (!IsIdentifier(name) || IsQualified(tokens[name].Text) || !IsOperator(name + 1, "=") || Constants.Count >= MaxConstants)
            {
                return;
            }

            int first = name + 2;
            int position = first;
            int depth = 0;
            int end = -1;
            while (position < _count && position - first < MaxConstantTokens)
            {
                Gs2Token token = tokens[position];
                string operatorText = token.Kind == Gs2TokenKind.Operator ? token.Text : string.Empty;
                if (depth == 0 && operatorText == ";")
                {
                    end = token.End;
                    break;
                }

                if ((depth == 0 && operatorText is ")" or "]" or "}" or ",") || (depth == 0 && token.Kind == Gs2TokenKind.Keyword && !IsValueWord(token.Text)))
                {
                    break;
                }

                depth += operatorText is "(" or "[" or "{" ? 1 : operatorText is ")" or "]" or "}" ? -1 : 0;
                position++;
            }

            int last = position - 1;
            if (last < first)
            {
                return;
            }

            if (end < 0)
            {
                end = tokens[last].End;
            }

            string value = Bounded(tokens[first].Start, tokens[last].End, MaxExpressionLength);
            (string? literal, string type) = Literal(first, last, value);
            Constants.Add(new ConstantInfo(tokens[name].Text, tokens[name].Start, end, value, literal, type, ScriptSide.Server, ConstantDoc(index)));
        }

        // The value as written and its type when it is one literal: a number (with a "-" before it), a string, true, false or null.
        private (string? Literal, string Type) Literal(int first, int last, string value)
        {
            Gs2Token token = tokens[last];
            if (first == last - 1 && IsOperator(first, "-") && token.Kind == Gs2TokenKind.Number)
            {
                return (value, "number");
            }

            if (first != last)
            {
                return (null, string.Empty);
            }

            return token.Kind switch
            {
                Gs2TokenKind.Number => (value, "number"),
                Gs2TokenKind.String => (value, "string"),
                Gs2TokenKind.Keyword when token.Text is "true" or "false" => (value, "bool"),
                Gs2TokenKind.Keyword when token.Text is "null" or "NULL" => (value, "null"),
                _ => (null, string.Empty),
            };
        }

        // The documentation of a constant: the /** */ comment right before it, else the "//" lines right above its line (each alone
        // on its line, no empty line between them and the declaration). A "//#" line (//#CLIENTSIDE) is no documentation.
        private string ConstantDoc(int index)
        {
            JsDoc doc = DocBefore(index);
            if (!doc.IsEmpty)
            {
                return doc.ToText();
            }

            int keyword = tokens[index].Start;
            int gapStart = index > 0 ? tokens[index - 1].End : 0;
            int lineStart = LineStartOf(keyword);
            if (!IsBlank(lineStart, keyword))
            {
                return string.Empty;
            }

            var lines = new List<string>();
            while (lineStart > 0 && lines.Count < MaxDocLines)
            {
                int previousEnd = lineStart - 1;
                if (previousEnd > 0 && text[previousEnd] == '\n' && text[previousEnd - 1] == '\r')
                {
                    previousEnd--;
                }

                int previousStart = LineStartOf(previousEnd);
                ReadOnlySpan<char> line = text.AsSpan(previousStart, previousEnd - previousStart).Trim();
                int commentStart = previousEnd - text.AsSpan(previousStart, previousEnd - previousStart).TrimStart().Length;
                if (!line.StartsWith("//", StringComparison.Ordinal) || line.StartsWith("//#", StringComparison.Ordinal) || commentStart < gapStart)
                {
                    break;
                }

                lines.Add(line.TrimStart('/').Trim().ToString());
                lineStart = previousStart;
            }

            lines.Reverse();
            string joined = string.Join('\n', lines.Where(line => line.Length > 0));
            return joined.Length <= MaxDocLength ? joined : joined[..MaxDocLength];
        }

        // The start of the line an offset is on: after the last \n or \r before it.
        private int LineStartOf(int offset)
        {
            int at = offset;
            while (at > 0 && text[at - 1] is not ('\n' or '\r'))
            {
                at--;
            }

            return at;
        }

        private bool IsBlank(int start, int end)
        {
            for (int at = start; at < end; at++)
            {
                if (!char.IsWhiteSpace(text[at]) && text[at] != '﻿')
                {
                    return false;
                }
            }

            return true;
        }
    }
}
