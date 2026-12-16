using System.Text;

namespace RemoteControl.Scripting.Semantics;

// Step 2 of the members, continued: the names a "scope.(...)" access can make, and the text of string tokens.
public sealed partial class ScriptModel
{
    private const int MaxComposedParts = 16;
    private const int ComposeStepBudget = 1 << 20;
    private const int ComposeCharacterBudget = 1 << 24;

    private sealed partial class TypeReasoner
    {
        // Spent by every name composed in the whole build, so that "scope.(...)" can never multiply out of bounds.
        private int _composeSteps = ComposeStepBudget;
        private int _composeCharacters = ComposeCharacterBudget;

        // The names "scope.(...)" can make between two tokens (the second excluded): parts that are strings, numbers or members
        // with known strings, glued by "@", "SPC", "TAB" or "NL". Empty when any part is something else.
        private IReadOnlyList<string> Compose(int from, int to, Spot spot)
        {
            var parts = new List<IReadOnlyList<string>>();
            bool wantPart = true;
            int at = from;
            while (at < to)
            {
                Gs2Token token = _view[at];
                if (!wantPart)
                {
                    if (!_view.IsSymbol(at, "@"))
                    {
                        return EmptyValues;
                    }

                    if (Glue(token) is { } glue)
                    {
                        parts.Add([glue]);
                    }

                    wantPart = true;
                    at++;
                    continue;
                }

                if (parts.Count >= MaxComposedParts)
                {
                    return EmptyValues;
                }

                int used = PartAt(at, to, spot, out IReadOnlyList<string>? part);
                if (part is null)
                {
                    return EmptyValues;
                }

                parts.Add(part);
                at += used;
                wantPart = false;
            }

            return wantPart ? EmptyValues : Multiply(parts);
        }

        // One part of a composed name: how many tokens it takes and what texts it may be (null when it cannot be known).
        private int PartAt(int at, int to, Spot spot, out IReadOnlyList<string>? texts)
        {
            Gs2Token token = _view[at];
            texts = null;
            if (token.Kind == Gs2TokenKind.String)
            {
                texts = Unquote(token) is { } text ? [text] : null;
                return 1;
            }

            if (token.Kind == Gs2TokenKind.Number)
            {
                texts = [_view.Text.Substring(token.Start, token.End - token.Start)];
                return 1;
            }

            if (_view.IsScopeName(at) && _view.IsSymbol(at + 1, ".") && _view.IsName(at + 2) && at + 2 < to
                && Ledger.Find(token.Text, _view[at + 2].Text, spot) is { Values.Count: > 0 } member)
            {
                texts = member.Values;
                return 3;
            }

            return 1;
        }

        // "SPC", "TAB" and "NL" are read as "@" by the tokenizer and put a character between the parts; "@" itself puts nothing.
        private string? Glue(Gs2Token token) =>
            _view.Text.AsSpan(token.Start, token.End - token.Start) switch
            {
                "SPC" => " ",
                "TAB" => "\t",
                "NL" => "\n",
                _ => null,
            };

        // Every way of taking one text of each part in turn, without repeats at each step: at most MaxDynamicNames at a time,
        // none longer than MaxValueLength, and within the build's budget (spent: nothing at all is known).
        private IReadOnlyList<string> Multiply(List<IReadOnlyList<string>> parts)
        {
            List<string> made = [string.Empty];
            foreach (IReadOnlyList<string> part in parts)
            {
                var longer = new List<string>();
                var unique = new HashSet<string>(StringComparer.Ordinal);
                for (int p = 0; p < made.Count && longer.Count < MaxDynamicNames; p++)
                {
                    for (int q = 0; q < part.Count && longer.Count < MaxDynamicNames; q++)
                    {
                        int length = made[p].Length + part[q].Length;
                        if (!Spend(length))
                        {
                            return EmptyValues;
                        }

                        if (length <= MaxValueLength && unique.Add(made[p] + part[q]))
                        {
                            longer.Add(made[p] + part[q]);
                        }
                    }
                }

                made = longer;
            }

            made.RemoveAll(text => text.Length == 0);
            return made;
        }

        private bool Spend(int characters)
        {
            if (--_composeSteps < 0)
            {
                return false;
            }

            _composeCharacters -= characters;
            return _composeCharacters >= 0;
        }

        // A string token without its quotes, with \n \t \r \\ \" \' read (any other escape kept as written); null when longer
        // than a value may be. A string that is not closed keeps all it has.
        private string? Unquote(Gs2Token token)
        {
            int from = token.Start + 1;
            int to = token.End;
            if (to - from > (MaxValueLength * 2) + 1)
            {
                return null;
            }

            string text = _view.Text;
            char quote = text[token.Start];
            var value = new StringBuilder(to - from);
            int at = from;
            while (at < to)
            {
                char current = text[at];
                if (current == '\\' && at + 1 < to)
                {
                    char escaped = text[at + 1];
                    value.Append(escaped switch
                    {
                        'n' => "\n",
                        't' => "\t",
                        'r' => "\r",
                        '\\' or '"' or '\'' => escaped.ToString(),
                        _ => "\\" + escaped,
                    });
                    at += 2;
                    continue;
                }

                if (current == quote && at == to - 1)
                {
                    break;
                }

                value.Append(current);
                at++;
            }

            return value.Length > MaxValueLength ? null : value.ToString();
        }
    }
}
