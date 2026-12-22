using RemoteControl.Scripting.Semantics;
using RemoteControl.Scripting.Server;

namespace RemoteControl.Scripting.Intelligence;

// Reading the chain of tokens before a dot: "scope.name", "scope.(names)", "finder(...)", "new Type(...)", a literal, then
// ".member" and ".call(...)" steps that the tables can type.
public static partial class ReceiverResolver
{
    private const int MaxChainTokens = 64;
    private const int MaxWithDepth = 4;
    private const int MaxExpressionLength = 512;
    private const int MaxAssignmentScan = 50_000;
    private const int MaxReceiverTextLength = 256;
    private const int MaxNameTerms = 16;
    private const int MaxDynamicNames = 128;
    private const int MaxValueLength = 512;
    private const int MaxCombineSteps = 4096;
    private const int MaxFollowed = 8;

    // ChainStart: nothing before the dot can have members / something is there but cannot be followed.
    private const int NoChain = -1;
    private const int Unfollowable = int.MinValue;

    private sealed partial class ChainReader
    {
        private readonly IntelligenceContext _context;
        private readonly ScriptModel _model;
        private readonly ApiDefinitionSet _api;
        private readonly string _text;
        private readonly List<Gs2Token> _tokens;
        private readonly int _count;
        private readonly int[] _matches;

        // Where the text of the tokens starts in the script (-1 for the expression of a with, which is not at its place), the
        // offset at which the model is asked, and how many with expressions are being read.
        private readonly int _base;
        private readonly int _at;
        private readonly int _depth;
        private readonly ScriptSide _side;

        // How many assignments are being followed, one inside the other.
        private int _followed;

        private ChainReader(IntelligenceContext context, string text, int baseOffset, int at, int depth)
        {
            _context = context;
            _model = context.Model;
            _api = ApiOf(context);
            _text = text;
            _tokens = Gs2Tokenizer.Tokenize(text, new DiagnosticSink(text));
            _count = _tokens.Count - 1; // the last token is the End token
            _matches = MatchBrackets(_tokens, _count);
            _base = baseOffset;
            _at = at;
            _depth = depth;
            _side = _model.SideAt(at);
        }

        // The receiver of the dot (or "::") at the end of a window of the script that starts at "baseOffset".
        public static Receiver? ReadDot(IntelligenceContext context, string window, int baseOffset, int dot, bool isStatic)
        {
            var reader = new ChainReader(context, window, baseOffset, dot, depth: 0);
            int count = reader._count;
            int relative = dot - baseOffset;
            if (isStatic)
            {
                if (count < 2 || !reader.IsOperator(count - 1, ":") || !reader.IsOperator(count - 2, ":")
                    || reader._tokens[count - 2].Start != relative)
                {
                    return null;
                }

                return reader.ReadStatic(count - 3);
            }

            if (count < 1 || !reader.IsOperator(count - 1, ".") || reader._tokens[count - 1].Start != relative)
            {
                return null;
            }

            return reader.ReadChain(count - 2);
        }

        // What the expression of a with block is, read at the brace of the block.
        public static Receiver ReadWith(IntelligenceContext context, ScopeBlock block, int depth)
        {
            string expression = block.Receiver ?? string.Empty;
            if (depth >= MaxWithDepth || expression.Length is 0 or > MaxExpressionLength)
            {
                return Unknown;
            }

            var reader = new ChainReader(context, expression, baseOffset: -1, block.Start, depth + 1);
            int last = reader._count - 1;
            if (last < 0)
            {
                return Unknown;
            }

            // The whole expression must be one chain.
            return reader.ChainStart(last) == 0 ? reader.ReadChain(last) ?? Unknown : Unknown;
        }

        private Receiver? ReadStatic(int last)
        {
            if (last < 0)
            {
                return null;
            }

            if (!IsIdentifier(last) || IsOperator(last - 1, "."))
            {
                return Unknown;
            }

            string name = _tokens[last].Text;
            return name.Length <= MaxNameLength ? Make(ReceiverKind.ClassStatic, name, name) : Unknown;
        }

        private Receiver? ReadChain(int last)
        {
            if (last < 0)
            {
                return null;
            }

            int first = ChainStart(last);
            if (first == NoChain)
            {
                return null;
            }

            if (first == Unfollowable)
            {
                return Unknown;
            }

            Receiver receiver = Evaluate(first, last);
            if (receiver.Kind == ReceiverKind.This)
            {
                return receiver;
            }

            // A chain that classes were joined to where it was written, whether or not its type is known.
            int start = _tokens[first].Start;
            int end = _tokens[last].End;
            if (end - start > MaxReceiverTextLength)
            {
                return receiver;
            }

            int function = _model.FunctionIndexAt(_at);
            string owner = function >= 0 ? "fn:" + function : "script";
            IReadOnlyList<string> joined = JoinsOf(_model, owner, Normalize(_text.AsSpan(start, end - start)));
            return joined.Count > 0 ? new Receiver(ReceiverKind.Joined, receiver.TypeName, receiver.Name, joined) { Scope = receiver.Scope } : receiver;
        }

        // The first token of the chain that ends at "last", or NoChain or Unfollowable.
        private int ChainStart(int last)
        {
            int position = last;
            int first = NoChain;
            bool afterDot = false;
            int steps = 0;
            while (position >= 0)
            {
                if (++steps > MaxChainTokens)
                {
                    return Unfollowable;
                }

                Gs2Token token = _tokens[position];
                switch (token.Kind)
                {
                    case Gs2TokenKind.Identifier:
                        first = position;
                        if (IsOperator(position - 1, "."))
                        {
                            position -= 2;
                            afterDot = true;
                            continue;
                        }

                        return IsKeyword(position - 1, "new") ? position - 1 : first;
                    case Gs2TokenKind.String or Gs2TokenKind.Number:
                        return position;
                    case Gs2TokenKind.Keyword when !afterDot && token.Text is "true" or "false" or "null" or "NULL":
                        return position;
                    case Gs2TokenKind.Operator when token.Text is ")" or "]":
                        int open = Match(position);
                        if (open < 0 || open > position)
                        {
                            return Unfollowable;
                        }

                        first = open;
                        position = open - 1;
                        if (IsOperator(position, "."))
                        {
                            position--;
                            afterDot = true;
                            continue;
                        }

                        afterDot = false;
                        if (IsIdentifier(position) || IsOperator(position, ")") || IsOperator(position, "]"))
                        {
                            continue;
                        }

                        return first;
                    case Gs2TokenKind.Operator when token.Text == "}" && !afterDot:
                        int brace = Match(position);
                        if (brace < 0 || brace > position)
                        {
                            return Unfollowable;
                        }

                        // A list "{...}" after an operator or "return"; a block is not a receiver that can be followed.
                        bool list = brace == 0
                            || (_tokens[brace - 1].Kind == Gs2TokenKind.Operator && _tokens[brace - 1].Text is not (")" or "]" or "}" or ";"))
                            || IsKeyword(brace - 1, "return");
                        return list ? brace : Unfollowable;
                    default:
                        return afterDot ? Unfollowable : first;
                }
            }

            return afterDot ? Unfollowable : first;
        }

        private Receiver Evaluate(int first, int last)
        {
            Receiver current = Primary(first, last, out int position);
            while (position <= last && current.Kind != ReceiverKind.None)
            {
                // "list[...]": an element, when it is known what the list holds.
                if (IsOperator(position, "["))
                {
                    int end = Match(position);
                    if (end < 0 || end > last || current.ElementType.Length == 0)
                    {
                        return Unknown;
                    }

                    current = FromType(current.ElementType, null, null, _api, model: null) ?? Unknown;
                    position = end + 1;
                    continue;
                }

                if (!IsOperator(position, ".") || position + 1 > last || !IsIdentifier(position + 1))
                {
                    return Unknown;
                }

                bool call = position + 2 <= last && IsOperator(position + 2, "(");
                current = TableMember(current, _tokens[position + 1].Text, call, out _);
                if (!call)
                {
                    position += 2;
                    continue;
                }

                int close = Match(position + 2);
                if (close < 0 || close > last)
                {
                    return Unknown;
                }

                position = close + 1;
            }

            return position > last ? current : Unknown;
        }

        private Receiver Primary(int first, int last, out int position)
        {
            Gs2Token token = _tokens[first];
            position = first + 1;
            switch (token.Kind)
            {
                case Gs2TokenKind.String:
                    return Make(ReceiverKind.String, "string", Short(StringValue(token)));
                case Gs2TokenKind.Identifier:
                    return Word(first, last, out position);
                case Gs2TokenKind.Keyword when token.Text == "new" && first + 1 <= last && IsIdentifier(first + 1):
                    position = first + 2;
                    if (position <= last && IsOperator(position, "("))
                    {
                        int close = Match(position);
                        if (close < 0 || close > last)
                        {
                            position = last + 1;
                            return Unknown;
                        }

                        position = close + 1;
                    }

                    return FromTypeName(_tokens[first + 1].Text, _api, _model);
                case Gs2TokenKind.Operator when token.Text is "(" or "{" or "[":
                    int end = Match(first);
                    if (end < 0 || end > last)
                    {
                        position = last + 1;
                        return Unknown;
                    }

                    position = end + 1;
                    if (token.Text != "(")
                    {
                        return Make(ReceiverKind.Array, "array");
                    }

                    // ("literal")
                    return end == first + 2 && _tokens[first + 1].Kind == Gs2TokenKind.String
                        ? Make(ReceiverKind.String, "string", Short(StringValue(_tokens[first + 1])))
                        : Unknown;
                default:
                    return Unknown;
            }
        }

        // A chain that starts with a word: a scope, "scope.name", "scope.(...)", a call, or a parameter.
        private Receiver Word(int first, int last, out int position)
        {
            string written = _tokens[first].Text;
            string word = ScriptModel.FoldName(written);
            position = first + 1;
            if (ScriptModel.IsVariableScope(word))
            {
                if (first + 2 <= last && IsOperator(first + 1, "."))
                {
                    if (IsIdentifier(first + 2))
                    {
                        // "scope.f(...)" calls a function of the object: the steps read it.
                        if (first + 3 <= last && IsOperator(first + 3, "("))
                        {
                            return ScopeReceiver(word);
                        }

                        position = first + 3;
                        return Member(word, _tokens[first + 2].Text, first);
                    }

                    if (IsOperator(first + 2, "("))
                    {
                        int close = Match(first + 2);
                        if (close < 0 || close > last)
                        {
                            position = last + 1;
                            return Unknown;
                        }

                        position = close + 1;

                        // "scope.("f")(...)" is a call.
                        return position <= last && IsOperator(position, "(") ? Unknown : Dynamic(word, first + 3, close);
                    }
                }

                return ScopeReceiver(word);
            }

            if (first + 1 <= last && IsOperator(first + 1, "("))
            {
                int close = Match(first + 1);
                if (close < 0 || close > last)
                {
                    position = last + 1;
                    return Unknown;
                }

                position = close + 1;
                return Finder(word, first + 1, close) ?? Unknown;
            }

            // A parameter hides the global list of the same name ("players", "npcs").
            bool isParameter = _model.FunctionAt(_at)?.Parameters.Contains(written, StringComparer.OrdinalIgnoreCase) == true;
            if (!isParameter && _model.FindVariable(written, _at) is { } variable)
            {
                return OfMember(variable, first);
            }

            string type = isParameter ? _model.TypeOfParameter(written, _at) : ObjectTypes.OfVariable(word);
            return FromType(type, null, null, _api, _model) ?? Unknown;
        }

        private Receiver ScopeReceiver(string word) => word switch
        {
            "player" => Make(ReceiverKind.Player, _side == ScriptSide.Client ? ClientCatalog.OwnPlayerType : PlayerType) with { Scope = word },
            "level" => Make(ReceiverKind.Level, LevelType) with { Scope = word },
            "server" or "serverr" or "serveroptions" => Make(ReceiverKind.Server, string.Empty) with { Scope = word },
            "this" => ThisOf(_context, _at, _depth) with { Scope = word },
            "thiso" => ScriptThis(_model) with { Scope = word },
            _ => Unknown with { Scope = word },
        };

        // "scope.name": what the tables say of the name when the scope's object has it, else the type of the variable.
        private Receiver Member(string scope, string name, int scopeToken)
        {
            Receiver table = TableMember(ScopeReceiver(scope), name, call: false, out bool known);
            if (known)
            {
                return table;
            }

            return _model.FindMember(scope, name, _at) is { } member ? OfMember(member, scopeToken) : Unknown;
        }

        private Receiver OfMember(MemberInfo member, int chainStart) =>
            FromType(member.Type, member.TypeArgument, member.Values, _api, _model) ?? LastFinishedAssignment(member, chainStart) ?? Unknown;

        // "findplayer(...)" and the other functions whose object is known, with the literal they are given; null for another function.
        private Receiver? Finder(string word, int open, int close)
        {
            string argument = string.Empty;
            if (open + 1 < close && _tokens[open + 1].Kind == Gs2TokenKind.String && (open + 2 == close || IsOperator(open + 2, ",")))
            {
                argument = Short(StringValue(_tokens[open + 1]));
            }

            return FromType(ObjectTypes.OfFunction(word), argument, null, _api, model: null);
        }

        // The word ObjectTypes knows the type of an object by.
        private static string TypeWord(Receiver owner) => owner.Kind switch
        {
            ReceiverKind.Player => owner.TypeName == ClientCatalog.OwnPlayerType ? owner.TypeName : "player",
            ReceiverKind.Npc => "npc",
            ReceiverKind.Level => "level",
            ReceiverKind.Weapon => "weapon",
            ReceiverKind.ShowImg => "showimg",
            ReceiverKind.This => "this",
            ReceiverKind.Gui or ReceiverKind.Class => owner.TypeName,
            _ => string.Empty,
        };

        // What a member of an object is, from the tables of its type: "known" when the tables have the member.
        private Receiver TableMember(Receiver owner, string name, bool call, out bool known)
        {
            known = false;
            if (ObjectTypes.OfMember(TypeWord(owner), ScriptModel.FoldName(name), call, _side == ScriptSide.Client) is { Length: > 0 } type)
            {
                known = true;
                return FromType(type, null, null, _api, model: null) ?? Unknown;
            }

            foreach (ServerMember member in ServerMembers(owner, _side))
            {
                if (member.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    known = true;
                    return FromType(member.Returns, null, null, _api, model: null) ?? Unknown;
                }
            }

            return Unknown;
        }

        // "scope.(names)": the variables the names can be; they must all be of one kind for the receiver to be known.
        private Receiver Dynamic(string scope, int start, int end)
        {
            Receiver? found = null;
            bool oneName = true;
            foreach (string name in DynamicNames(start, end))
            {
                if (_model.FindMember(scope, name, _at) is not { } member
                    || FromType(member.Type, member.TypeArgument, member.Values, _api, _model) is not { } typed)
                {
                    continue;
                }

                if (found is null)
                {
                    found = typed;
                }
                else if (found.Kind != typed.Kind || !found.TypeName.Equals(typed.TypeName, StringComparison.OrdinalIgnoreCase))
                {
                    return Unknown;
                }
                else if (!found.Name.Equals(typed.Name, StringComparison.OrdinalIgnoreCase))
                {
                    oneName = false;
                }
            }

            return found is null ? Unknown : oneName ? found : found with { Name = string.Empty };
        }
    }
}
