namespace RemoteControl.Scripting.Semantics;

// The structure of a script: functions, enums, blocks, imports and joins, read in one pass over the tokens with an explicit
// stack of open braces, so that neither deep nesting nor unfinished code can make it recurse, throw or take more than linear time.
public sealed partial class ScriptModel
{
    /// <summary>The longest <c>with</c> expression, enum value or receiver text that is kept.</summary>
    internal const int MaxExpressionLength = 512;

    /// <summary>The longest receiver of a <c>join</c>: a longer one is not kept, so that a class never appears where it was not joined.</summary>
    internal const int MaxReceiverLength = 256;

    private const int MaxParameters = 256;
    private const int MaxEnumMembers = 4096;
    private const int MaxReceiverTokens = 64;
    private const int TokensPerCancelCheck = 4096;

    // Words that may stand between a JSDoc comment and the "function" keyword it documents.
    private static readonly string[] DeclarationWords = ["public", "private", "protected", "static", "final", "override"];

    private static bool IsDeclarationWord(string word) =>
        Array.Exists(DeclarationWords, candidate => candidate.Equals(word, StringComparison.OrdinalIgnoreCase));

    private void ReadStructure(List<Gs2Token> tokens, CancellationToken cancellationToken)
    {
        var reader = new StructureReader(Text, tokens, cancellationToken);
        reader.Read();

        var functions = new FunctionInfo[reader.Functions.Count];
        var bodies = new List<int>();
        var bodyParents = new List<int>();
        var bodyClosed = new List<bool>();
        for (int i = 0; i < functions.Length; i++)
        {
            FunctionDraft draft = reader.Functions[i];
            int end = draft.BodyStart >= 0 ? draft.BodyEnd : draft.HeaderEnd;
            functions[i] = new FunctionInfo(
                draft.Name, draft.Parameters, draft.Start, draft.NameStart, end, draft.BodyStart, draft.BodyEnd,
                draft.Visibility, SideAt(draft.NameStart), draft.Doc);
            if (draft.BodyStart >= 0)
            {
                draft.BodyIndex = bodies.Count;
                bodies.Add(i);
                bodyParents.Add(draft.ParentFunction >= 0 ? reader.Functions[draft.ParentFunction].BodyIndex : -1);
                bodyClosed.Add(draft.Closed);
            }
        }

        var scopes = new ScopeBlock[reader.Scopes.Count + 1];
        var scopeParents = new int[scopes.Length];
        var scopeClosed = new bool[scopes.Length];
        scopes[0] = _script;
        scopeParents[0] = -1;
        scopeClosed[0] = true;
        for (int i = 0; i < reader.Scopes.Count; i++)
        {
            ScopeDraft draft = reader.Scopes[i];
            scopes[i + 1] = new ScopeBlock(draft.Kind, draft.Start, draft.End, draft.Key, draft.Receiver, draft.TypeName);
            scopeParents[i + 1] = draft.Parent;
            scopeClosed[i + 1] = draft.Closed;
        }

        _functions = functions.AsReadOnly();
        _enums = reader.Enums.Select(enumeration => enumeration with { Side = SideAt(enumeration.NameStart) }).ToList().AsReadOnly();
        _constants = reader.Constants.Select(constant => constant with { Side = SideAt(constant.NameStart) }).ToList().AsReadOnly();
        _joins = reader.Joins.AsReadOnly();
        _scopes = scopes.AsReadOnly();
        _scopeParents = scopeParents;
        _scopeClosed = scopeClosed;
        _bodies = [.. bodies];
        _bodyParents = [.. bodyParents];
        _bodyClosed = [.. bodyClosed];
    }

    private sealed class FunctionDraft
    {
        public required string Name { get; init; }
        public required IReadOnlyList<string> Parameters { get; init; }
        public required int Start { get; init; }
        public required int NameStart { get; init; }
        public required int HeaderEnd { get; init; }
        public required FunctionVisibility Visibility { get; init; }
        public required JsDoc Doc { get; init; }
        public int BodyStart { get; set; } = -1;
        public int BodyEnd { get; set; } = -1;
        public bool Closed { get; set; }
        public int ParentFunction { get; set; } = -1;
        public int BodyIndex { get; set; } = -1;
    }

    private sealed class ScopeDraft
    {
        public required ScopeKind Kind { get; init; }
        public required int Start { get; init; }
        public required string Key { get; init; }
        public required string Receiver { get; init; }
        public required string TypeName { get; init; }
        public required int Parent { get; init; }
        public required int End { get; set; }
        public bool Closed { get; set; }
    }

    // An open brace: the block (index in Scopes, 0 for the script) and the function (-1 for none) that hold what follows it,
    // and whether this brace opened them.
    private readonly record struct OpenBrace(int Scope, int Function, bool OpensScope, bool OpensFunction);

    // What the brace at a token will open: set by the header of a function, a with or a new Gui.
    private readonly record struct PendingBlock(int Token, ScopeKind Kind, int Function, string Receiver, string TypeName);

    private sealed partial class StructureReader(string text, List<Gs2Token> tokens, CancellationToken cancellationToken)
    {
        private readonly int _count = tokens.Count - 1; // the last token is the End token
        private readonly int[] _closingParentheses = MatchParentheses(tokens);
        private readonly Stack<OpenBrace> _open = new();
        private PendingBlock _pending = new(-1, ScopeKind.Script, -1, string.Empty, string.Empty);

        public List<FunctionDraft> Functions { get; } = [];
        public List<EnumInfo> Enums { get; } = [];

        // Without the script block: its index in Scopes is the index here plus one.
        public List<ScopeDraft> Scopes { get; } = [];

        public List<JoinInfo> Joins { get; } = [];

        private int CurrentScope => _open.Count > 0 ? _open.Peek().Scope : 0;

        // The block that owns a bare join, "this.join" or an import: the innermost with or Gui block, which is an object of
        // its own; a function body is not, so there (and at script level) it is the script (index 0).
        private int ThisOwner => CurrentScope > 0 && Scopes[CurrentScope - 1].Kind is ScopeKind.With or ScopeKind.Gui ? CurrentScope : 0;

        private int CurrentFunction => _open.Count > 0 ? _open.Peek().Function : -1;

        public void Read()
        {
            for (int i = 0; i < _count; i++)
            {
                if (i % TokensPerCancelCheck == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                Gs2Token token = tokens[i];
                switch (token.Kind)
                {
                    case Gs2TokenKind.Keyword when token.Text == "function":
                        i = ReadFunction(i);
                        break;
                    case Gs2TokenKind.Keyword when token.Text == "with":
                        ReadWith(i);
                        break;
                    case Gs2TokenKind.Keyword when token.Text == "new":
                        ReadNew(i);
                        break;
                    case Gs2TokenKind.Keyword when token.Text == "enum":
                        i = ReadEnum(i);
                        break;
                    case Gs2TokenKind.Keyword when token.Text == "const":
                        ReadConst(i);
                        break;
                    case Gs2TokenKind.Operator when token.Text == "{":
                        Open(i);
                        break;
                    case Gs2TokenKind.Operator when token.Text == "}":
                        Close(token);
                        break;
                    case Gs2TokenKind.Identifier when token.Text.Equals("import", StringComparison.OrdinalIgnoreCase):
                        i = ReadImport(i);
                        break;
                    case Gs2TokenKind.Identifier when IsJoinName(token.Text):
                        ReadJoin(i);
                        break;
                }
            }
        }

        // For every "(" the index of its ")", else -1. A brace or a semicolon ends every open parenthesis, so that the header
        // of a function or a with that is still being typed does not take the code after it.
        private static int[] MatchParentheses(List<Gs2Token> tokens)
        {
            var matches = new int[tokens.Count];
            var open = new Stack<int>();
            for (int i = 0; i < tokens.Count; i++)
            {
                matches[i] = -1;
                Gs2Token token = tokens[i];
                if (token.Kind != Gs2TokenKind.Operator)
                {
                    continue;
                }

                switch (token.Text)
                {
                    case "(":
                        open.Push(i);
                        break;
                    case ")" when open.Count > 0:
                        matches[open.Pop()] = i;
                        break;
                    case "{" or "}" or ";":
                        open.Clear();
                        break;
                }
            }

            return matches;
        }

        private bool IsOperator(int index, string text) =>
            index >= 0 && index < _count && tokens[index].Kind == Gs2TokenKind.Operator && tokens[index].Text == text;

        private bool IsIdentifier(int index) => index >= 0 && index < _count && tokens[index].Kind == Gs2TokenKind.Identifier;

        private static bool IsQualified(string word) => word.Contains("::", StringComparison.Ordinal);

        private static bool IsJoinName(string word) =>
            word.Equals("join", StringComparison.OrdinalIgnoreCase) || word.EndsWith("::join", StringComparison.OrdinalIgnoreCase);

        private int ClosingParenthesis(int open) => open >= 0 && open < _count ? _closingParentheses[open] : -1;

        private string Bounded(int start, int end, int limit) =>
            end <= start ? string.Empty : text.Substring(start, Math.Min(end - start, limit)).Trim();

        private void Open(int index)
        {
            int scope = CurrentScope;
            int function = CurrentFunction;
            bool opensScope = false;
            bool opensFunction = false;
            if (_pending.Token == index)
            {
                int start = tokens[index].Start;
                if (_pending.Kind == ScopeKind.Function)
                {
                    FunctionDraft draft = Functions[_pending.Function];
                    draft.BodyStart = start;
                    draft.BodyEnd = text.Length;
                    draft.ParentFunction = function;
                    function = _pending.Function;
                    opensFunction = true;
                }

                if (Scopes.Count + 1 < MaxScopes)
                {
                    string key = _pending.Kind switch
                    {
                        ScopeKind.Function => "fn:" + _pending.Function,
                        ScopeKind.With => "with:" + start,
                        _ => "gui:" + start,
                    };
                    Scopes.Add(new ScopeDraft
                    {
                        Kind = _pending.Kind,
                        Start = start,
                        End = text.Length,
                        Key = key,
                        Receiver = _pending.Receiver,
                        TypeName = _pending.TypeName,
                        Parent = scope,
                    });
                    scope = Scopes.Count;
                    opensScope = true;
                }

                _pending = _pending with { Token = -1 };
            }

            _open.Push(new OpenBrace(scope, function, opensScope, opensFunction));
        }

        private void Close(Gs2Token token)
        {
            if (!_open.TryPop(out OpenBrace brace))
            {
                return;
            }

            if (brace.OpensScope)
            {
                ScopeDraft scope = Scopes[brace.Scope - 1];
                scope.End = token.End;
                scope.Closed = true;
            }

            if (brace.OpensFunction)
            {
                FunctionDraft function = Functions[brace.Function];
                function.BodyEnd = token.End;
                function.Closed = true;
            }
        }

        // "function name(parameters)" and the body that may follow. Returns the last token of the header.
        private int ReadFunction(int index)
        {
            int name = index + 1;
            if (!IsIdentifier(name) || IsQualified(tokens[name].Text) || !IsOperator(name + 1, "(") || Functions.Count >= MaxFunctions)
            {
                return index;
            }

            int open = name + 1;
            int close = ClosingParenthesis(open);
            var parameters = new List<string>();
            int depth = 0;
            int last = open;
            for (int i = open + 1; close >= 0 ? i < close : i < _count; i++)
            {
                Gs2Token token = tokens[i];
                if (close < 0 && (token.Kind == Gs2TokenKind.Keyword || (token.Kind == Gs2TokenKind.Operator && token.Text is "{" or "}" or ";")))
                {
                    break;
                }

                last = i;
                if (token.Kind == Gs2TokenKind.Operator)
                {
                    depth += token.Text is "(" or "[" ? 1 : token.Text is ")" or "]" ? -1 : 0;
                }
                else if (token.Kind == Gs2TokenKind.Identifier && depth == 0 && (i == open + 1 || IsOperator(i - 1, ","))
                    && parameters.Count < MaxParameters)
                {
                    parameters.Add(ParameterName(i, close >= 0 ? close : _count));
                }
            }

            if (close >= 0)
            {
                last = close;
            }

            string before = index > 0 && tokens[index - 1].Kind is Gs2TokenKind.Identifier or Gs2TokenKind.Keyword ? tokens[index - 1].Text : string.Empty;
            FunctionVisibility visibility =
                before.Equals("public", StringComparison.OrdinalIgnoreCase) ? FunctionVisibility.Public
                : before.Equals("private", StringComparison.OrdinalIgnoreCase) ? FunctionVisibility.Private
                : FunctionVisibility.Implicit;

            Functions.Add(new FunctionDraft
            {
                Name = tokens[name].Text,
                Parameters = parameters.AsReadOnly(),
                Start = tokens[index].Start,
                NameStart = tokens[name].Start,
                HeaderEnd = tokens[last].End,
                Visibility = visibility,
                Doc = DocBefore(index),
            });

            if (close >= 0 && IsOperator(close + 1, "{"))
            {
                _pending = new PendingBlock(close + 1, ScopeKind.Function, Functions.Count - 1, string.Empty, string.Empty);
            }

            return last;
        }

        // A parameter as declared: a name, or a name with a prefix such as "temp.pl" (the names joined by their dots), before "stop".
        private string ParameterName(int first, int stop)
        {
            int last = first;
            while (last + 2 < stop && IsOperator(last + 1, ".") && IsIdentifier(last + 2) && last - first < 2 * 8)
            {
                last += 2;
            }

            if (last == first)
            {
                return tokens[first].Text;
            }

            var parts = new List<string>();
            for (int part = first; part <= last; part += 2)
            {
                parts.Add(tokens[part].Text);
            }

            return string.Join('.', parts);
        }

        // The /** */ comment that is the last thing before the declaration and its modifiers; an ordinary comment after it hides it.
        private JsDoc DocBefore(int index)
        {
            int first = index;
            for (int steps = 0; steps < 8 && first > 0 && tokens[first - 1].Kind is Gs2TokenKind.Identifier or Gs2TokenKind.Keyword
                && IsDeclarationWord(tokens[first - 1].Text); steps++)
            {
                first--;
            }

            int gapStart = first > 0 ? tokens[first - 1].End : 0;
            int gapEnd = tokens[first].Start;
            int docStart = -1;
            int docEnd = -1;
            int position = gapStart;
            while (position < gapEnd)
            {
                char character = text[position];
                char next = position + 1 < gapEnd ? text[position + 1] : '\0';
                if (char.IsWhiteSpace(character))
                {
                    position++;
                }
                else if (character == '/' && next == '/')
                {
                    int lineEnd = text.IndexOf('\n', position, gapEnd - position);
                    position = lineEnd < 0 ? gapEnd : lineEnd;
                    docStart = -1;
                }
                else if (character == '/' && next == '*')
                {
                    int close = position + 2 < gapEnd ? text.IndexOf("*/", position + 2, gapEnd - position - 2, StringComparison.Ordinal) : -1;
                    int end = close < 0 ? gapEnd : close + 2;
                    // "/**/" is an empty ordinary comment, not documentation.
                    docStart = end - position >= 5 && text[position + 2] == '*' ? position : -1;
                    docEnd = end;
                    position = end;
                }
                else
                {
                    docStart = -1;
                    position++;
                }
            }

            return docStart < 0 ? JsDoc.Empty : JsDocParser.Parse(text.Substring(docStart, docEnd - docStart));
        }

        // "with (expression) {": the brace opens a with block.
        private void ReadWith(int index)
        {
            int close = ClosingParenthesis(index + 1);
            if (!IsOperator(index + 1, "(") || close < 0 || !IsOperator(close + 1, "{"))
            {
                return;
            }

            string receiver = Bounded(tokens[index + 1].End, tokens[close].Start, MaxExpressionLength);
            _pending = new PendingBlock(close + 1, ScopeKind.With, -1, receiver, string.Empty);
        }

        // "new GuiSomething(...) {": the brace opens a Gui block.
        private void ReadNew(int index)
        {
            int type = index + 1;
            if (!IsIdentifier(type) || !tokens[type].Text.StartsWith("gui", StringComparison.OrdinalIgnoreCase) || IsQualified(tokens[type].Text))
            {
                return;
            }

            int close = ClosingParenthesis(type + 1);
            if (IsOperator(type + 1, "(") && close >= 0 && IsOperator(close + 1, "{"))
            {
                _pending = new PendingBlock(close + 1, ScopeKind.Gui, -1, string.Empty, tokens[type].Text);
            }
        }

        // "enum [Name] { A, B = value }". Returns the last token read; its braces are not a block.
        private int ReadEnum(int index)
        {
            int position = index + 1;
            string name = string.Empty;
            int nameStart = tokens[index].Start;
            if (IsIdentifier(position))
            {
                name = tokens[position].Text;
                nameStart = tokens[position].Start;
                position++;
            }

            if (!IsOperator(position, "{"))
            {
                return index;
            }

            position++;
            var members = new List<EnumMember>();
            while (position < _count)
            {
                Gs2Token token = tokens[position];
                if (IsOperator(position, "}"))
                {
                    break;
                }

                if (IsEnumStop(token))
                {
                    position--;
                    break;
                }

                if (token.Kind != Gs2TokenKind.Identifier)
                {
                    position++;
                    continue;
                }

                string member = token.Text;
                position++;
                string? value = null;
                if (IsOperator(position, "="))
                {
                    position++;
                    int valueStart = position;
                    int depth = 0;
                    while (position < _count && !IsEnumStop(tokens[position]))
                    {
                        string operatorText = tokens[position].Kind == Gs2TokenKind.Operator ? tokens[position].Text : string.Empty;
                        if (depth == 0 && operatorText is "," or "}")
                        {
                            break;
                        }

                        depth += operatorText is "(" or "[" or "{" ? 1 : operatorText is ")" or "]" or "}" ? -1 : 0;
                        position++;
                    }

                    if (position > valueStart)
                    {
                        value = Bounded(tokens[valueStart].Start, tokens[position - 1].End, MaxExpressionLength);
                    }
                }

                if (members.Count < MaxEnumMembers)
                {
                    members.Add(new EnumMember(member, value));
                }

                if (IsOperator(position, ","))
                {
                    position++;
                }
            }

            if (members.Count > 0)
            {
                Enums.Add(new EnumInfo(name, nameStart, members.AsReadOnly()));
            }

            return Math.Min(position, _count - 1);
        }

        private static bool IsEnumStop(Gs2Token token) =>
            token.Kind == Gs2TokenKind.End || (token.Kind == Gs2TokenKind.Keyword && token.Text == "function")
            || (token.Kind == Gs2TokenKind.Operator && token.Text == ";");

        // "import a.b;" or "import "name";" at the start of a statement. Returns the last token read.
        private int ReadImport(int index)
        {
            if (index > 0 && !IsOperator(index - 1, ";") && !IsOperator(index - 1, "{") && !IsOperator(index - 1, "}"))
            {
                return index;
            }

            int position = index + 1;
            if (position < _count && tokens[position].Kind == Gs2TokenKind.String)
            {
                AddJoin(position, isImport: true, ThisOwner, receiver: string.Empty);
                return position;
            }

            if (!IsIdentifier(position))
            {
                return index;
            }

            var parts = new List<string> { tokens[position].Text };
            int last = position;
            while (IsOperator(last + 1, ".") && IsIdentifier(last + 2) && parts.Count < 64)
            {
                last += 2;
                parts.Add(tokens[last].Text);
            }

            int start = tokens[position].Start;
            Joins.Add(new JoinInfo(string.Join('.', parts), true, OwnerKey(ThisOwner), string.Empty, start, tokens[last].End - start));
            return last;
        }

        // "join("X")", "receiver.join("X")" or "Class::join("X")".
        private void ReadJoin(int index)
        {
            if (!IsOperator(index + 1, "(") || index + 2 >= _count || tokens[index + 2].Kind != Gs2TokenKind.String)
            {
                return;
            }

            string receiver = string.Empty;
            if (!IsQualified(tokens[index].Text) && IsOperator(index - 1, "."))
            {
                int first = ReceiverStart(index - 2);
                if (first == int.MinValue)
                {
                    return;
                }

                if (first >= 0)
                {
                    int start = tokens[first].Start;
                    int end = tokens[index - 1].Start;
                    if (end - start > MaxReceiverLength)
                    {
                        return;
                    }

                    receiver = text.Substring(start, end - start).Trim();
                }
            }

            if (receiver.Equals("this", StringComparison.OrdinalIgnoreCase))
            {
                AddJoin(index + 2, isImport: false, ThisOwner, string.Empty);
            }
            else if (receiver.Equals("thiso", StringComparison.OrdinalIgnoreCase))
            {
                AddJoin(index + 2, isImport: false, 0, string.Empty);
            }
            else if (receiver.Length == 0)
            {
                AddJoin(index + 2, isImport: false, ThisOwner, string.Empty);
            }
            else
            {
                int function = CurrentFunction;
                string owner = function >= 0 ? "fn:" + function : ScriptKey;
                AddJoin(index + 2, isImport: false, owner, receiver);
            }
        }

        // The first token of the chain that ends at "last" (names, ".", calls and indexes), -1 when there is none, or
        // int.MinValue when it is longer than can be kept or its brackets do not match.
        private int ReceiverStart(int last)
        {
            int position = last;
            int first = -1;
            int steps = 0;
            while (position >= 0 && steps++ < MaxReceiverTokens)
            {
                Gs2Token token = tokens[position];
                if (token.Kind is Gs2TokenKind.Identifier or Gs2TokenKind.Keyword)
                {
                    first = position;
                    if (!IsOperator(position - 1, "."))
                    {
                        return first;
                    }

                    position -= 2;
                }
                else if (token.Kind == Gs2TokenKind.Operator && token.Text is ")" or "]")
                {
                    string opener = token.Text == ")" ? "(" : "[";
                    int depth = 0;
                    int open = position;
                    for (; open >= 0 && steps++ < MaxReceiverTokens; open--)
                    {
                        if (IsOperator(open, token.Text))
                        {
                            depth++;
                        }
                        else if (IsOperator(open, opener) && --depth == 0)
                        {
                            break;
                        }
                    }

                    if (open < 0 || depth != 0)
                    {
                        // Too long, or a bracket that does not open here: nothing that can be named.
                        return int.MinValue;
                    }

                    first = open;
                    position = open - 1;
                    if (!IsIdentifier(position) && !IsOperator(position, ")") && !IsOperator(position, "]"))
                    {
                        return first;
                    }
                }
                else if (token.Kind is Gs2TokenKind.String or Gs2TokenKind.Number && first < 0)
                {
                    return position;
                }
                else
                {
                    return first;
                }
            }

            return position < 0 ? first : int.MinValue;
        }

        private void AddJoin(int stringToken, bool isImport, int scope, string receiver) =>
            AddJoin(stringToken, isImport, OwnerKey(scope), receiver);

        // A class named by a string only when the string is the whole name: "join("base_" @ kind)" builds the name at run time,
        // so it is not recorded (as "join(variable)" is not). The string may end the text, unfinished.
        private bool IsWholeString(int stringToken)
        {
            int next = stringToken + 1;
            if (next >= _count || tokens[next].Kind != Gs2TokenKind.Operator)
            {
                return true;
            }

            return tokens[next].Text is ")" or ";" or "}";
        }

        private void AddJoin(int stringToken, bool isImport, string owner, string receiver)
        {
            if (!IsWholeString(stringToken))
            {
                return;
            }

            Gs2Token token = tokens[stringToken];
            char quote = text[token.Start];
            int start = token.Start + 1;
            int end = token.End > start && text[token.End - 1] == quote ? token.End - 1 : token.End;
            if (end <= start)
            {
                return;
            }

            string name = text.Substring(start, end - start);
            Joins.Add(new JoinInfo(name, isImport, owner, receiver, start, end - start));
        }

        private string OwnerKey(int scope) => scope == 0 ? ScriptKey : Scopes[scope - 1].Key;
    }
}
