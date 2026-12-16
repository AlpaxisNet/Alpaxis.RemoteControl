using RemoteControl.Scripting.Semantics;

namespace RemoteControl.Scripting.Intelligence;

// Inline parameter names: every call of the script, read once from the start, with the callee resolved as the signature help does.
public static partial class ScriptIntelligence
{
    // The most calls whose function is looked up in one script; the calls after them get no hint (each lookup has a cost).
    private const int MaxHintCalls = 4 * ParameterHints.MaximumHints;

    // The most characters of text read, in all, to find the receivers of member calls (obj.f, Class::f) of one script.
    private const long MaxHintReceiverWork = 16_000_000;

    // The longest parameter name shown.
    private const int MaxHintName = 64;

    // Words of the language a parenthesis follows that are not calls.
    private static readonly HashSet<string> NotCalls = new(StringComparer.OrdinalIgnoreCase)
    {
        "if", "elseif", "else", "for", "foreach", "while", "do", "switch", "case", "with", "return", "function", "catch", "in", "new",
        "public", "private", "const", "enum", "import", "break", "continue", "default",
    };

    // Words the server's tables and the API use as parameter "names" that are types: a hint with one of them would show a type,
    // not a name, so it is drawn only for a function written in a script (whose author chose the name).
    private static readonly HashSet<string> TypeWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "str", "string", "float", "int", "obj", "object", "bool", "array", "var",
    };

    /// <summary>The hints of a script; the caller has checked the model and the size of its text. Throws only on cancellation.</summary>
    internal static IReadOnlyList<ParameterHint> ParameterHintsOf(IntelligenceContext context, CancellationToken cancellationToken) =>
        new HintScan(context, cancellationToken).Run();

    /// <summary>A call whose arguments are being read: its name, the argument it is in, and where that argument begins and ends.</summary>
    private sealed class HintCall(int nameStart, int nameEnd)
    {
        public int NameStart { get; } = nameStart;
        public int NameEnd { get; } = nameEnd;
        public int Argument { get; set; }
        public int ArgumentStart { get; set; } = -1;
        public int ArgumentEnd { get; set; } = -1;

        // A semicolon directly inside the call: the statement is over and the call no longer has arguments.
        public bool Over { get; set; }
        public bool Resolved { get; set; }
        public IReadOnlyList<string> Parameters { get; set; } = [];

        // Whether the function is written in a script (this one, a class, a weapon or an NPC), not a member of the tables or the API.
        public bool InScript { get; set; }
    }

    /// <summary>A bracket still open while the text is read, with its call when it is the parenthesis of a call.</summary>
    private struct HintBracket
    {
        public char Kind;
        public HintCall? Call;
    }

    private sealed class HintScan(IntelligenceContext context, CancellationToken cancellationToken)
    {
        private readonly string _text = context.Model.Text;
        private readonly List<ParameterHint> _hints = [];
        private readonly HintBracket[] _open = new HintBracket[MaxOpenBrackets];
        private int _depth;
        private int _lookups;
        private long _receiverWork;

        private bool Full => _hints.Count >= ParameterHints.MaximumHints;

        public IReadOnlyList<ParameterHint> Run()
        {
            string text = _text;
            int unterminatedDouble = -1;
            int unterminatedSingle = -1;
            int index = 0;
            int steps = 0;
            while (index < text.Length && !Full)
            {
                if ((++steps & 4095) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                char character = text[index];
                char next = index + 1 < text.Length ? text[index + 1] : '\0';
                if (character == '/' && next == '/')
                {
                    int lineEnd = text.IndexOf('\n', index);
                    index = lineEnd < 0 ? text.Length : lineEnd;
                }
                else if (character == '/' && next == '*')
                {
                    int close = text.IndexOf("*/", index + 2, StringComparison.Ordinal);
                    index = close < 0 ? text.Length : close + 2;
                }
                else if (character is '"' or '\'')
                {
                    Code(index);
                    index = StringEnd(text, index, ref unterminatedDouble, ref unterminatedSingle, out _);
                    CodeEnd(index);
                }
                else if (char.IsWhiteSpace(character))
                {
                    index++;
                }
                else
                {
                    Symbol(character, index);
                    index++;
                }
            }

            // What is still open at the end of the text (a call being typed) keeps the arguments it has.
            while (_depth > 0 && !Full)
            {
                Finish(_open[--_depth].Call);
            }

            _hints.Sort((left, right) => left.Offset.CompareTo(right.Offset));
            return _hints.Count > ParameterHints.MaximumHints ? _hints.GetRange(0, ParameterHints.MaximumHints) : _hints;
        }

        private HintCall? Top => _depth > 0 && _open[_depth - 1].Call is { Over: false } call ? call : null;

        private void Symbol(char character, int index)
        {
            switch (character)
            {
                case '(' or '[' or '{':
                    Code(index);
                    if (_depth == MaxOpenBrackets)
                    {
                        // The oldest half is forgotten: its calls are far back and lose the argument they were in.
                        Array.Copy(_open, MaxOpenBrackets / 2, _open, 0, MaxOpenBrackets / 2);
                        Array.Clear(_open, MaxOpenBrackets / 2, MaxOpenBrackets / 2);
                        _depth = MaxOpenBrackets / 2;
                    }

                    _open[_depth++] = new HintBracket { Kind = character, Call = character == '(' ? CallAt(index) : null };
                    break;
                case ')' or ']' or '}':
                    char opener = character == ')' ? '(' : character == ']' ? '[' : '{';
                    int match = _depth - 1;
                    while (match >= 0 && _open[match].Kind != opener)
                    {
                        match--;
                    }

                    if (match < 0)
                    {
                        // A closing bracket with nothing of its kind open (unfinished code) is part of the argument.
                        Code(index);
                        CodeEnd(index + 1);
                        break;
                    }

                    // It closes that bracket and what was left open inside it.
                    while (_depth > match)
                    {
                        Finish(_open[--_depth].Call);
                        _open[_depth] = default;
                    }

                    CodeEnd(index + 1);
                    break;
                case ',' when Top is { } call:
                    Finish(call);
                    call.Argument++;
                    call.ArgumentStart = -1;
                    call.ArgumentEnd = -1;
                    break;
                case ';' when Top is { } call:
                    Finish(call);
                    call.Over = true;
                    break;
                default:
                    Code(index);
                    CodeEnd(index + 1);
                    break;
            }
        }

        // A character of code at an offset: the argument of the call it is directly in begins there if it has not begun.
        private void Code(int index)
        {
            if (Top is { ArgumentStart: < 0 } call)
            {
                call.ArgumentStart = index;
            }
        }

        // Code of the argument of the call it is directly in ends at an offset (exclusive).
        private void CodeEnd(int end)
        {
            if (Top is { ArgumentStart: >= 0 } call)
            {
                call.ArgumentEnd = end;
            }
        }

        // The call whose parenthesis is at an offset: a name before it that is not a word of the language nor a declaration.
        private HintCall? CallAt(int open)
        {
            int before = SkipSpacesBack(_text, open);
            if (NameBefore(_text, before) is not { } start)
            {
                return null;
            }

            string name = _text.Substring(start, before - start);
            if (NotCalls.Contains(name) || WordEndsAt(_text, SkipSpacesBack(_text, start), "function"))
            {
                return null;
            }

            return new HintCall(start, before);
        }

        // The argument the call is in is over: its hint, when the call's function is known and the argument has one.
        private void Finish(HintCall? call)
        {
            if (call is null || call.Over || call.ArgumentStart < 0 || Full)
            {
                return;
            }

            IReadOnlyList<string> parameters = ParametersOf(call);
            int count = parameters.Count;
            string? parameter = call.Argument < count ? parameters[call.Argument]
                : count > 0 && IsVariadic(parameters[count - 1]) ? parameters[count - 1]
                : null;
            if (parameter is null || HintName(parameter) is not { } name || (!call.InScript && TypeWords.Contains(name)))
            {
                return;
            }

            int end = Math.Max(call.ArgumentEnd, call.ArgumentStart + 1);
            if (IsPlainName(name) && LastNameOf(_text, call.ArgumentStart, end) is { } last && last.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _hints.Add(new ParameterHint(call.ArgumentStart, name + ":"));
        }

        // The parameters of the function a call calls, looked up once per call; none when it is not known.
        private IReadOnlyList<string> ParametersOf(HintCall call)
        {
            if (call.Resolved)
            {
                return call.Parameters;
            }

            call.Resolved = true;
            if (_lookups >= MaxHintCalls)
            {
                return call.Parameters;
            }

            // The receiver of "obj.f(" and "Class::f(" is read from the start of the function around it: what that costs is counted,
            // and past a budget such calls are not looked up (a huge function full of member calls stays fast).
            if (call.NameStart > 0 && _text[call.NameStart - 1] is '.' or ':')
            {
                int dot = call.NameStart - 1;
                int cost = context.Model.FunctionAt(dot) is { BodyStart: >= 0 } function && function.BodyStart < dot ? dot - function.BodyStart : dot;
                if (_receiverWork + cost > MaxHintReceiverWork)
                {
                    return call.Parameters;
                }

                _receiverWork += cost;
            }

            _lookups++;
            try
            {
                (ApiDefinition? definition, FunctionInfo? function) = CalleeOf(context, call.NameStart, call.NameEnd, cancellationToken);
                call.Parameters = definition?.Parameters ?? [];
                call.InScript = function is not null;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // One call that cannot be resolved costs only its own hints.
                call.Parameters = [];
            }

            return call.Parameters;
        }
    }

    // A variadic parameter: dots (two or more) or an ellipsis before or after its name, or nothing but them.
    private static bool IsVariadic(string parameter)
    {
        string trimmed = parameter.Trim();
        return trimmed.EndsWith("..", StringComparison.Ordinal) || trimmed.StartsWith("..", StringComparison.Ordinal)
            || trimmed.EndsWith('\u2026') || trimmed.StartsWith('\u2026');
    }

    // The name a parameter is shown with: its first identifier, followed through ".name" to the last one ("temp.pl" is "pl"),
    // without the dots or the ellipsis of a variadic one, a default value or a type before it; at most MaxHintName characters.
    // Null when it has none (a bare ".." or "…" names nothing).
    private static string? HintName(string parameter)
    {
        string text = parameter.Trim().Trim('.', '\u2026').Trim();
        for (int index = 0; index < text.Length; index++)
        {
            if (IsNameStart(text, index))
            {
                (int start, int end) = LastSegment(text, index);
                return end - start <= MaxHintName ? text.Substring(start, end - start) : null;
            }
        }

        return null;
    }

    private static bool IsNameStart(string text, int index) =>
        text[index] != '\u2026' && Gs2Tokenizer.IsIdentifierStart(text[index]) && !TextHelpers.IsDigit(text[index])
        && (index == 0 || !Gs2Tokenizer.IsIdentifierPart(text[index - 1]));

    // From the identifier at "index", the range of the last identifier of the chain "a.b.c" it starts.
    private static (int Start, int End) LastSegment(string text, int index)
    {
        int start = index;
        int end = index;
        while (end < text.Length && Gs2Tokenizer.IsIdentifierPart(text[end]) && text[end] != '\u2026')
        {
            end++;
        }

        while (end + 1 < text.Length && text[end] == '.' && IsNameStart(text, end + 1))
        {
            start = end + 1;
            end = start;
            while (end < text.Length && Gs2Tokenizer.IsIdentifierPart(text[end]) && text[end] != '\u2026')
            {
                end++;
            }
        }

        return (start, end);
    }

    // The last name of an argument that is only a name or a chain of names ("x", "temp.pl", "this.a.b"), spaces around the dots
    // allowed; null for anything else (a call, a string, an index, an operator).
    private static string? LastNameOf(string text, int start, int end)
    {
        string argument = text.Substring(start, Math.Min(end, text.Length) - start).Trim();
        string? last = null;
        foreach (string part in argument.Split('.'))
        {
            string name = part.Trim();
            if (!IsPlainName(name))
            {
                return null;
            }

            last = name;
        }

        return last;
    }
}
