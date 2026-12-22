namespace RemoteControl.Scripting.Semantics;

// Step 1 of the members: the token view with its bracket partners, the trackers that know which block and function body hold a
// place, and the collector that walks the tokens once and notes what the reasoner needs.
public sealed partial class ScriptModel
{
    // An access to a variable: Head is the scope word; Plain the name token of "scope.name" (-1 for "scope.(...)", whose
    // parentheses are Open and Close); Assigned the first token after "=" or ":=" (-1 without one); ListStart and ListStop the
    // tokens of the list of "for (scope.name : list)" (-1 without one); Where the place of the scope word. A name without a scope
    // has itself as its head.
    private readonly record struct AccessSite(int Head, int Plain, int Open, int Close, int Assigned, int ListStart, int ListStop, Spot Where)
    {
        public bool IsBare => Head == Plain;
    }

    // A call of a function this script declares: the token of its name and the place of that token.
    private readonly record struct CallSite(int Name, Spot Where);

    // The tokens without the End token at the tail, with for every opening bracket the token that closes it (or -1).
    private sealed class TokenView
    {
        private readonly List<Gs2Token> _tokens;
        private readonly int[] _partners;

        public TokenView(string text, List<Gs2Token> tokens)
        {
            Text = text;
            _tokens = tokens;
            Length = tokens.Count - 1;
            _partners = PairBrackets(tokens);
        }

        public string Text { get; }

        public int Length { get; }

        public Gs2Token this[int index] => _tokens[index];

        public bool Has(int index) => (uint)index < (uint)Length;

        public bool IsSymbol(int index, string symbol) =>
            Has(index) && _tokens[index].Kind == Gs2TokenKind.Operator && _tokens[index].Text == symbol;

        public bool IsName(int index) => Has(index) && _tokens[index].Kind == Gs2TokenKind.Identifier;

        public bool IsScopeName(int index) => IsName(index) && IsVariableScope(_tokens[index].Text);

        public int PartnerOf(int index) => Has(index) ? _partners[index] : -1;

        // "for", or "foreach" written as a name in any case.
        public bool IsLoopWord(int index)
        {
            if (!Has(index))
            {
                return false;
            }

            Gs2Token token = _tokens[index];
            return token.Kind switch
            {
                Gs2TokenKind.Keyword => token.Text == "for",
                Gs2TokenKind.Identifier => FoldName(token.Text) == "foreach",
                _ => false,
            };
        }

        // Each kind of bracket keeps its own stack of the openers still waiting. A closer pairs with the newest waiting opener of
        // its kind, and the openers of other kinds that came after that one can never be closed any more, so they are dropped.
        // A closer with no opener of its kind waiting is ignored.
        private static int[] PairBrackets(List<Gs2Token> tokens)
        {
            var partners = new int[tokens.Count];
            Array.Fill(partners, -1);
            Stack<int>[] waiting = [new(), new(), new()];
            for (int index = 0; index < tokens.Count; index++)
            {
                if (tokens[index].Kind != Gs2TokenKind.Operator)
                {
                    continue;
                }

                switch (tokens[index].Text)
                {
                    case "(":
                        waiting[0].Push(index);
                        break;
                    case "[":
                        waiting[1].Push(index);
                        break;
                    case "{":
                        waiting[2].Push(index);
                        break;
                    case ")":
                        Pair(waiting, 0, index, partners);
                        break;
                    case "]":
                        Pair(waiting, 1, index, partners);
                        break;
                    case "}":
                        Pair(waiting, 2, index, partners);
                        break;
                }
            }

            return partners;
        }

        private static void Pair(Stack<int>[] waiting, int kind, int closer, int[] partners)
        {
            if (!waiting[kind].TryPop(out int opener))
            {
                return;
            }

            partners[opener] = closer;
            for (int other = 0; other < waiting.Length; other++)
            {
                while (other != kind && waiting[other].TryPeek(out int later) && later > opener)
                {
                    waiting[other].Pop();
                }
            }
        }
    }

    // The innermost of a family of nested ranges that holds an offset, for offsets asked in increasing order: the ranges that
    // hold the last offset asked are kept on a stack, so the whole walk costs time linear in the ranges and the questions.
    private sealed class InnermostRange(int first, int count, Func<int, int> startOf, Func<int, int, bool> holds)
    {
        private readonly List<int> _around = [];
        private int _unseen = first;

        // The index of the innermost range that holds the offset, or -1.
        public int At(int offset)
        {
            while (_around.Count > 0 && !holds(_around[^1], offset))
            {
                _around.RemoveAt(_around.Count - 1);
            }

            while (_unseen < count && startOf(_unseen) < offset)
            {
                if (holds(_unseen, offset))
                {
                    _around.Add(_unseen);
                }

                _unseen++;
            }

            return _around.Count > 0 ? _around[^1] : -1;
        }
    }

    // The single walk over the tokens: notes each variable access and each call of a function of the script, with its place.
    private sealed class SiteCollector
    {
        private readonly ScriptModel _model;
        private readonly TokenView _view;
        private readonly Pulse _pulse;
        private readonly InnermostRange _blocks;
        private readonly InnermostRange _bodies;

        public SiteCollector(ScriptModel model, TokenView view, Pulse pulse)
        {
            _model = model;
            _view = view;
            _pulse = pulse;
            _blocks = new InnermostRange(
                1, model._scopes.Count, block => model._scopes[block].Start,
                (block, offset) => Holds(model._scopes[block].Start, model._scopes[block].End, model._scopeClosed[block], offset));
            _bodies = new InnermostRange(
                0, model._bodies.Length, body => model._functions[model._bodies[body]].BodyStart,
                (body, offset) =>
                {
                    FunctionInfo function = model._functions[model._bodies[body]];
                    return Holds(function.BodyStart, function.BodyEnd, model._bodyClosed[body], offset);
                });

            for (int index = 0; index < model._functions.Count; index++)
            {
                string folded = FoldName(model._functions[index].Name);
                if (!FunctionsByName.TryGetValue(folded, out List<int>? same))
                {
                    FunctionsByName.Add(folded, same = []);
                }

                same.Add(index);
            }
        }

        // The functions of the script by their folded name, each list in the order written.
        public Dictionary<string, List<int>> FunctionsByName { get; } = new(StringComparer.Ordinal);

        public List<AccessSite> Accesses { get; } = [];

        public List<CallSite> Calls { get; } = [];

        public void Collect()
        {
            for (int index = 0; index < _view.Length; index++)
            {
                _pulse.Beat();

                // A name after a dot belongs to what is before the dot: "a.temp.x" is no access of temp.
                if (!_view.IsName(index) || _view.IsSymbol(index - 1, "."))
                {
                    continue;
                }

                if (_view.IsScopeName(index) && _view.IsSymbol(index + 1, "."))
                {
                    if (Access(index) is { } access)
                    {
                        Accesses.Add(access);
                    }
                }
                else if (CallsOwnFunction(index))
                {
                    Calls.Add(new CallSite(index, SpotAt(_view[index].Start)));
                }
                else if (BareAccess(index) is { } bare)
                {
                    Accesses.Add(bare);
                }
            }
        }

        private Spot SpotAt(int offset)
        {
            int block = _blocks.At(offset);
            int body = _bodies.At(offset);
            int objectBlock = _model._objectBlocks[block < 0 ? 0 : block];
            return new Spot(body < 0 ? -1 : _model._bodies[body], objectBlock, _model.SideAt(offset));
        }

        private bool CallsOwnFunction(int index) =>
            _view.IsSymbol(index + 1, "(")
            && _view.PartnerOf(index + 1) > index + 1
            && !(index > 0 && _view[index - 1] is { Kind: Gs2TokenKind.Keyword, Text: "function" })
            && FunctionsByName.ContainsKey(FoldName(_view[index].Text));

        // "scope.name" or "scope.(...)" at a scope word, unless it is called ("this.join(...)", "this.("f")(...)").
        private AccessSite? Access(int head)
        {
            int plain = -1;
            int open = -1;
            int close = -1;
            int last;
            if (_view.IsName(head + 2))
            {
                plain = head + 2;
                last = plain;
            }
            else if (_view.IsSymbol(head + 2, "(") && _view.PartnerOf(head + 2) > head + 2)
            {
                open = head + 2;
                close = _view.PartnerOf(open);
                last = close;
            }
            else
            {
                return null;
            }

            if (_view.IsSymbol(last + 1, "("))
            {
                return null;
            }

            return Site(head, plain, open, close, last);
        }

        // A name without a scope that is given a value: "name = ...;" or "for (name : list)". Not a parameter, the default value of
        // one ("f(a = 1)") or a property that a "new GuiControl() { ... }" sets.
        private AccessSite? BareAccess(int index)
        {
            bool loop = _view.IsSymbol(index + 1, ":") && _view.IsSymbol(index - 1, "(") && _view.IsLoopWord(index - 2);
            bool assignment = (_view.IsSymbol(index + 1, "=") || _view.IsSymbol(index + 1, ":="))
                && !_view.IsSymbol(index - 1, "(") && !_view.IsSymbol(index - 1, ",");
            if ((!loop && !assignment) || _view.IsScopeName(index))
            {
                return null;
            }

            AccessSite site = Site(index, index, -1, -1, index);
            return _model.IsParameter(_view[index].Text, site.Where.Function) || _model._scopes[site.Where.ObjectBlock].Kind == ScopeKind.Gui
                ? null
                : site;
        }

        // The access from "head" to "last", with the value or the list it is given.
        private AccessSite Site(int head, int plain, int open, int close, int last)
        {
            int assigned = _view.IsSymbol(last + 1, "=") || _view.IsSymbol(last + 1, ":=") ? last + 2 : -1;

            // "for (scope.name : list)" or "foreach": the list runs from after the colon up to the parenthesis of the loop.
            int listStart = -1;
            int listStop = -1;
            int loopParen = head - 1;
            if (_view.IsSymbol(last + 1, ":") && _view.IsSymbol(loopParen, "(") && _view.IsLoopWord(head - 2)
                && _view.PartnerOf(loopParen) > last + 1)
            {
                listStart = last + 2;
                listStop = _view.PartnerOf(loopParen);
            }

            return new AccessSite(head, plain, open, close, assigned, listStart, listStop, SpotAt(_view[head].Start));
        }
    }
}
