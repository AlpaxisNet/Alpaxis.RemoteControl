using System.Text;
using RemoteControl.Scripting.Semantics;
using RemoteControl.Scripting.Server;

namespace RemoteControl.Scripting.Intelligence;

// Reading values for the chain: the last finished assignment of a variable, the first token of a value, the names a dynamic
// "scope.(...)" can make, string literals, and the brackets and kinds of the tokens.
public static partial class ReceiverResolver
{
    private sealed partial class ChainReader
    {
        // The model types a variable by the last assignment in the text, even one whose right-hand side is still being typed
        // (where the dot is). Then the last finished assignment of the same variable before the chain decides. An assignment is
        // finished when a ";", "{" or "}" lies between its "=" and the chain. One that is not is the one being typed only when
        // the chain continues its right-hand side (the token before the chain is an operator such as "=", "+", "(" or ",");
        // otherwise ("temp.v = somecall()" with no ";" yet, then "temp.v.") it is a statement of its own, and it wins.
        private Receiver? LastFinishedAssignment(MemberInfo member, int chainStart)
        {
            if (_base < 0)
            {
                return null;
            }

            string folded = ScriptModel.FoldName(member.Name);
            bool finished = false;
            bool continuesValue = chainStart > 0 && _tokens[chainStart - 1].Kind == Gs2TokenKind.Operator
                && _tokens[chainStart - 1].Text is not (")" or "]" or "}" or ";" or "{");
            int limit = Math.Max(0, chainStart - MaxAssignmentScan);
            for (int i = chainStart - 1; i >= limit; i--)
            {
                if (IsOperator(i, ";") || IsOperator(i, "{") || IsOperator(i, "}"))
                {
                    finished = true;
                    continue;
                }

                if (!IsOperator(i, "=") && !IsOperator(i, ":="))
                {
                    continue;
                }

                int nameToken = i - 1;
                if (!IsIdentifier(nameToken) || ScriptModel.FoldName(_tokens[nameToken].Text) != folded
                    || !ReferenceEquals(VariableAt(nameToken), member))
                {
                    continue;
                }

                if (!finished && continuesValue)
                {
                    // The assignment the dot is in: its right-hand side is being typed.
                    continue;
                }

                if (ReadValue(i + 1, chainStart) is { } read)
                {
                    return read;
                }

                (string type, string argument, IReadOnlyList<string> values) = Infer(i + 1);
                return FromType(type, argument, values, _api, _model) ?? Unknown;
            }

            return null;
        }

        // The variable that "scope.name", or a name without a scope, is at the token of its name; null for a name of something else.
        private MemberInfo? VariableAt(int nameToken)
        {
            string name = _tokens[nameToken].Text;
            if (!IsOperator(nameToken - 1, "."))
            {
                return _model.FindVariable(name, _base + _tokens[nameToken].Start);
            }

            return IsIdentifier(nameToken - 2) && !IsOperator(nameToken - 3, ".")
                ? _model.FindMember(_tokens[nameToken - 2].Text, name, _base + _tokens[nameToken - 2].Start)
                : null;
        }

        // A value that is one chain of steps from a word ("level.players[0]", "temp.list.addrow(0, "a")") and ends before a token;
        // null for any other value, or when the chain leads to no object. Assignments are followed MaxFollowed deep.
        private Receiver? ReadValue(int first, int before)
        {
            if (_followed >= MaxFollowed || !IsIdentifier(first))
            {
                return null;
            }

            int next = first + 1;
            bool steps = false;
            while (next < before)
            {
                if (IsOperator(next, ".") && IsIdentifier(next + 1))
                {
                    next += 2;
                }
                else if ((IsOperator(next, "(") || IsOperator(next, "[")) && Match(next) > next)
                {
                    next = Match(next) + 1;
                }
                else
                {
                    break;
                }

                steps = true;
            }

            if (!steps || next > before || (next < before && !IsOperator(next, ";")))
            {
                return null;
            }

            _followed++;
            Receiver value = Evaluate(first, next - 1);
            _followed--;
            return value.Kind is ReceiverKind.None or ReceiverKind.String ? null : value;
        }

        // What the value that starts at a token is, read from that token as the model reads it.
        private (string Type, string Argument, IReadOnlyList<string> Values) Infer(int index)
        {
            if (index < 0 || index >= _count)
            {
                return (string.Empty, string.Empty, []);
            }

            Gs2Token token = _tokens[index];
            switch (token.Kind)
            {
                case Gs2TokenKind.String:
                    return ("string", string.Empty, StringValue(token) is { } text ? [text] : []);
                case Gs2TokenKind.Number:
                    return ("number", string.Empty, []);
                case Gs2TokenKind.Keyword:
                    return token.Text switch
                    {
                        "true" or "false" => ("bool", string.Empty, []),
                        "null" or "NULL" => ("nil", string.Empty, []),
                        "new" when IsIdentifier(index + 1) => (_tokens[index + 1].Text, string.Empty, []),
                        _ => (string.Empty, string.Empty, []),
                    };
                case Gs2TokenKind.Operator when token.Text is "{" or "[":
                    return ("array", string.Empty, []);
                case Gs2TokenKind.Identifier:
                    break;
                default:
                    return (string.Empty, string.Empty, []);
            }

            string word = ScriptModel.FoldName(token.Text);
            int offset = _base + token.Start;
            if (word is "true" or "false")
            {
                return ("bool", string.Empty, []);
            }

            if (word is "nil" or "null")
            {
                return ("nil", string.Empty, []);
            }

            if (IsOperator(index + 1, "("))
            {
                int close = Match(index + 1);
                return close > index && EndsValue(close + 1) && Finder(word, index + 1, close) is { } found
                    ? (ObjectTypes.OfFunction(word), found.Name, [])
                    : (string.Empty, string.Empty, []);
            }

            if (ScriptModel.IsVariableScope(word) && IsOperator(index + 1, ".") && IsIdentifier(index + 2)
                && !IsOperator(index + 3, ".") && !IsOperator(index + 3, "(") && !IsOperator(index + 3, "["))
            {
                return _model.FindMember(word, _tokens[index + 2].Text, offset) is { } source
                    ? (source.Type, source.TypeArgument, source.Values)
                    : (string.Empty, string.Empty, []);
            }

            if (!EndsValue(index + 1))
            {
                return (string.Empty, string.Empty, []);
            }

            return _model.FindVariable(token.Text, offset) is { } variable
                ? (variable.Type, variable.TypeArgument, variable.Values)
                : (_model.TypeOfParameter(token.Text, offset), string.Empty, []);
        }

        // Whether a value is over before a token: no step ("." or "[") and no operator ("p == q" is not what p is) follows.
        private bool EndsValue(int next) =>
            next >= _count || _tokens[next].Kind != Gs2TokenKind.Operator || _tokens[next].Text is ";" or "," or ")" or "]" or "}";

        // The names that "a" @ temp.b @ ... between two tokens (the second excluded) can make: every part a string, a number or
        // a variable with known values, joined by "@", "SPC", "TAB" or "NL". Empty when they cannot be known.
        private List<string> DynamicNames(int start, int end)
        {
            var terms = new List<IReadOnlyList<string>>();
            bool expectTerm = true;
            int position = start;
            while (position < end)
            {
                Gs2Token token = _tokens[position];
                if (!expectTerm)
                {
                    if (!IsOperator(position, "@"))
                    {
                        return [];
                    }

                    string? joiner = _text.AsSpan(token.Start, token.End - token.Start) switch
                    {
                        "SPC" => " ",
                        "TAB" => "\t",
                        "NL" => "\n",
                        _ => null,
                    };
                    if (joiner is not null)
                    {
                        terms.Add([joiner]);
                    }

                    expectTerm = true;
                    position++;
                    continue;
                }

                if (terms.Count >= MaxNameTerms)
                {
                    return [];
                }

                if (token.Kind == Gs2TokenKind.String && StringValue(token) is { } text)
                {
                    terms.Add([text]);
                    position++;
                }
                else if (token.Kind == Gs2TokenKind.Number)
                {
                    terms.Add([_text.Substring(token.Start, token.End - token.Start)]);
                    position++;
                }
                else if (IsIdentifier(position) && ScriptModel.IsVariableScope(token.Text) && IsOperator(position + 1, ".")
                    && IsIdentifier(position + 2) && position + 2 < end
                    && _model.FindMember(token.Text, _tokens[position + 2].Text, _at) is { Values.Count: > 0 } member)
                {
                    terms.Add(member.Values);
                    position += 3;
                }
                else
                {
                    return [];
                }

                expectTerm = false;
            }

            if (expectTerm)
            {
                return [];
            }

            List<string> names = [string.Empty];
            int steps = 0;
            foreach (IReadOnlyList<string> term in terms)
            {
                var next = new List<string>();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (string prefix in names)
                {
                    foreach (string part in term)
                    {
                        if (++steps > MaxCombineSteps)
                        {
                            return [];
                        }

                        if (prefix.Length + part.Length <= MaxValueLength && next.Count < MaxDynamicNames && seen.Add(prefix + part))
                        {
                            next.Add(prefix + part);
                        }
                    }
                }

                names = next;
            }

            names.RemoveAll(name => name.Length == 0);
            return names;
        }

        // The text of a string token without its quotes, with the escapes \n \t \r \\ \" \' read; null when it is too long.
        private string? StringValue(Gs2Token token)
        {
            int start = token.Start + 1;
            int end = token.End;
            if (end - start > (MaxValueLength * 2) + 1 || start > end)
            {
                return null;
            }

            char quote = _text[token.Start];
            var value = new StringBuilder(end - start);
            for (int i = start; i < end; i++)
            {
                char character = _text[i];
                if (character == '\\' && i + 1 < end)
                {
                    char escaped = _text[++i];
                    value.Append(escaped switch { 'n' => "\n", 't' => "\t", 'r' => "\r", '\\' or '"' or '\'' => escaped.ToString(), _ => "\\" + escaped });
                    continue;
                }

                if (character == quote && i == end - 1)
                {
                    break;
                }

                value.Append(character);
            }

            return value.Length > MaxValueLength ? null : value.ToString();
        }

        private static string Normalize(ReadOnlySpan<char> text)
        {
            var normalized = new StringBuilder(text.Length);
            foreach (char character in text)
            {
                if (!char.IsWhiteSpace(character))
                {
                    normalized.Append(character is >= 'A' and <= 'Z' ? (char)(character + 32) : character);
                }
            }

            return normalized.ToString();
        }

        // For every bracket, the index of the one that matches it (both ways), else -1. A closer that does not match the innermost
        // open bracket closes it only when an opener of its kind is waiting.
        private static int[] MatchBrackets(List<Gs2Token> tokens, int count)
        {
            var matches = new int[Math.Max(count, 0)];
            var open = new Stack<int>();
            var waiting = new int[3];
            for (int i = 0; i < count; i++)
            {
                matches[i] = -1;
                Gs2Token token = tokens[i];
                if (token.Kind != Gs2TokenKind.Operator)
                {
                    continue;
                }

                int opener = token.Text switch { "(" => 0, "[" => 1, "{" => 2, _ => -1 };
                if (opener >= 0)
                {
                    open.Push(i);
                    waiting[opener]++;
                    continue;
                }

                int closer = token.Text switch { ")" => 0, "]" => 1, "}" => 2, _ => -1 };
                if (closer < 0 || waiting[closer] == 0)
                {
                    continue;
                }

                while (open.TryPop(out int top))
                {
                    int kind = tokens[top].Text switch { "(" => 0, "[" => 1, _ => 2 };
                    waiting[kind]--;
                    if (kind == closer)
                    {
                        matches[top] = i;
                        matches[i] = top;
                        break;
                    }
                }
            }

            return matches;
        }

        private int Match(int index) => index >= 0 && index < _count ? _matches[index] : -1;

        private bool IsOperator(int index, string text) =>
            index >= 0 && index < _count && _tokens[index].Kind == Gs2TokenKind.Operator && _tokens[index].Text == text;

        private bool IsKeyword(int index, string text) =>
            index >= 0 && index < _count && _tokens[index].Kind == Gs2TokenKind.Keyword && _tokens[index].Text == text;

        private bool IsIdentifier(int index) => index >= 0 && index < _count && _tokens[index].Kind == Gs2TokenKind.Identifier;
    }
}
