using System.Collections.ObjectModel;

using RemoteControl.Scripting.Server;

namespace RemoteControl.Scripting.Semantics;

// Step 2 of the members: the ledger of members found so far and the reasoner that fills it. Every guess looks at one token (and
// the call or the access that token starts); a guess that cannot be made is "nothing known", never an error.
public sealed partial class ScriptModel
{
    // What a value is believed to be: a type, the literal argument of the finder that made it, and the strings it may hold.
    private readonly record struct Guess(string Type, string Argument, ReadOnlyCollection<string> Values)
    {
        public static Guess Nothing { get; } = new(string.Empty, string.Empty, EmptyValues);

        public static Guess Of(string type) => new(type, string.Empty, EmptyValues);
    }

    // One member while the reasoner works on it.
    private sealed class MemberEntry(string scope, string name, MemberGroup group, string owner, ScriptSide side, int function, bool dynamic)
    {
        public string Scope { get; } = scope;

        public string Name { get; } = name;

        public MemberGroup Group { get; } = group;

        public string Owner { get; } = owner;

        public ScriptSide Side { get; } = side;

        public int Function { get; } = function;

        public bool Dynamic { get; set; } = dynamic;

        public string Type { get; private set; } = string.Empty;

        public string Argument { get; private set; } = string.Empty;

        public ReadOnlyCollection<string> Values { get; private set; } = EmptyValues;

        public void Take(Guess guess)
        {
            Type = guess.Type;
            Argument = guess.Argument;
            Values = guess.Values;
        }
    }

    // The members in the order first written, and where each one is by group and folded name.
    private sealed class MemberLedger(ScriptModel model)
    {
        public List<MemberEntry> Entries { get; } = [];

        public Dictionary<(MemberGroup Group, string Name), int> Slots { get; } = [];

        // The member of a scope and name at a place, made on first sight. A plain access makes a dynamic member plain. Null when
        // the ledger is full.
        public MemberEntry? Enter(string foldedScope, string name, bool dynamic, Spot spot) =>
            Enter(model.GroupFor(foldedScope, spot), foldedScope, name, dynamic, spot);

        // The variables a name without a scope is written to: the one of temp or of the object when there is one, else the one of
        // the function and the one of the side.
        public IEnumerable<MemberEntry> EnterBare(string name, Spot spot)
        {
            if (FindScoped(name, spot) is { } scoped)
            {
                return [scoped];
            }

            MemberEntry? own = Enter(BareGroup(spot.Function, spot.Side), NoScope, name, dynamic: false, spot);
            MemberEntry? shared = spot.Function < 0 ? null : Enter(BareGroup(-1, spot.Side), NoScope, name, dynamic: false, spot);
            return new[] { own, shared }.OfType<MemberEntry>();
        }

        // The variable a name without a scope is read from.
        public MemberEntry? FindBare(string name, Spot spot) =>
            FindScoped(name, spot) ?? At(BareGroup(spot.Function, spot.Side), name) ?? At(BareGroup(-1, spot.Side), name);

        private MemberEntry? FindScoped(string name, Spot spot) => Find("temp", name, spot) ?? Find("this", name, spot) ?? Find("thiso", name, spot);

        private MemberEntry? At(MemberGroup group, string name) => Slots.TryGetValue((group, FoldName(name)), out int slot) ? Entries[slot] : null;

        private MemberEntry? Enter(MemberGroup group, string foldedScope, string name, bool dynamic, Spot spot)
        {
            var slot = (group, FoldName(name));
            if (Slots.TryGetValue(slot, out int known))
            {
                MemberEntry existing = Entries[known];
                existing.Dynamic &= dynamic;
                return existing;
            }

            if (Entries.Count >= MaxMembers)
            {
                return null;
            }

            string owner = foldedScope switch
            {
                "thiso" => ScriptKey,
                "this" => model._scopes[spot.ObjectBlock].Key,
                _ => string.Empty,
            };
            var entry = new MemberEntry(foldedScope, name, group, owner, spot.Side, foldedScope is "temp" or NoScope ? group.Function : -1, dynamic);
            Slots.Add(slot, Entries.Count);
            Entries.Add(entry);
            return entry;
        }

        public MemberEntry? Find(string scope, string name, Spot spot) => At(model.GroupFor(FoldName(scope), spot), name);
    }

    // Settles what the accesses and calls collected in step 1 say. Split in two files: this one types values and parameters,
    // ScriptModel.MemberNames.cs makes the names of "scope.(...)" and reads string tokens.
    private sealed partial class TypeReasoner
    {
        private readonly ScriptModel _model;
        private readonly TokenView _view;
        private readonly Pulse _pulse;
        private readonly Dictionary<string, List<int>> _functionsByName;

        public TypeReasoner(ScriptModel model, TokenView view, Pulse pulse, Dictionary<string, List<int>> functionsByName)
        {
            _model = model;
            _view = view;
            _pulse = pulse;
            _functionsByName = functionsByName;
            Ledger = new MemberLedger(model);
            ParameterTypes = new Dictionary<string, string>?[model._functions.Count];
        }

        public MemberLedger Ledger { get; }

        // Per function of the script, its parameters (folded) with the first type a call gave them.
        public Dictionary<string, string>?[] ParameterTypes { get; }

        // Goes over the accesses in text order. Each assignment overwrites what the member was believed to hold, also with
        // "nothing known"; a for loop over a member with strings makes the loop variable a string with those values, and one over
        // a list of known elements one of them.
        public void Settle(List<AccessSite> accesses)
        {
            foreach (AccessSite access in accesses)
            {
                _pulse.Beat();
                IReadOnlyList<string> names = access.Plain >= 0 ? [_view[access.Plain].Text] : Compose(access.Open + 1, access.Close, access.Where);
                if (names.Count == 0)
                {
                    continue;
                }

                Guess assigned = access.Assigned >= 0 ? GuessAt(access.Assigned, access.Where) : Guess.Nothing;
                MemberEntry? looped = null;
                if (access.ListStart >= 0 && MemberAt(access.ListStart, access.Where, out int listEnd) is { } list && listEnd == access.ListStop - 1)
                {
                    looped = list;
                }

                string element = access.ListStart >= 0 ? ObjectTypes.ElementOf(GuessAt(access.ListStart, access.Where).Type) : string.Empty;
                string scope = FoldName(_view[access.Head].Text);
                IEnumerable<MemberEntry> entries = access.IsBare
                    ? Ledger.EnterBare(names[0], access.Where)
                    : names.Select(name => Ledger.Enter(scope, name, dynamic: access.Plain < 0, access.Where)).OfType<MemberEntry>();
                foreach (MemberEntry entry in entries)
                {
                    if (access.Assigned >= 0)
                    {
                        entry.Take(assigned);
                    }

                    if (looped is { Values.Count: > 0 })
                    {
                        entry.Take(new Guess("string", string.Empty, looped.Values));
                    }
                    else if (element.Length > 0)
                    {
                        entry.Take(Guess.Of(element));
                    }
                }
            }
        }

        // A call gives each parameter of the function it calls the type of its argument, unless an earlier call already did.
        // Among functions of the same name, the one of the caller's side is called (else the first one written).
        public void TypeParameters(List<CallSite> calls)
        {
            foreach (CallSite call in calls)
            {
                _pulse.Beat();
                List<int> sameName = _functionsByName[FoldName(_view[call.Name].Text)];
                int ownSide = sameName.FindIndex(candidate => _model._functions[candidate].Side == call.Where.Side);
                int callee = sameName[Math.Max(ownSide, 0)];
                IReadOnlyList<string> parameters = _model._functions[callee].Parameters;
                int open = call.Name + 1;
                foreach ((int slot, int first, bool empty) in Arguments(open, _view.PartnerOf(open), parameters.Count))
                {
                    if (!empty && GuessAt(first, call.Where) is { Type.Length: > 0 } guess)
                    {
                        (ParameterTypes[callee] ??= new Dictionary<string, string>(StringComparer.Ordinal))
                            .TryAdd(FoldName(parameters[slot]), guess.Type);
                    }
                }
            }
        }

        // The arguments between a call's parentheses, at most "limit": for each its position, its first token and whether it is
        // empty. Brackets inside an argument are skipped whole. Lazy, so that each argument is typed before the next is read.
        private IEnumerable<(int Slot, int First, bool Empty)> Arguments(int open, int close, int limit)
        {
            int first = open + 1;
            int slot = 0;
            int at = first;
            while (at <= close && slot < limit)
            {
                _pulse.Beat();
                if (at == close || _view.IsSymbol(at, ","))
                {
                    yield return (slot, first, at == first);
                    slot++;
                    first = at + 1;
                    at++;
                    continue;
                }

                at = Skip(at);
            }
        }

        // The token after a bracket group that opens at a token, else the next token.
        private int Skip(int at)
        {
            int partner = _view.PartnerOf(at);
            return partner > at ? partner + 1 : at + 1;
        }

        // The member that "scope.name", or a "scope.(...)" that makes exactly one name, at a token is; "end" is its last token.
        private MemberEntry? MemberAt(int head, Spot spot, out int end)
        {
            end = -1;
            if (!_view.IsScopeName(head) || !_view.IsSymbol(head + 1, "."))
            {
                return null;
            }

            string scope = _view[head].Text;
            if (_view.IsName(head + 2))
            {
                end = head + 2;
                return Ledger.Find(scope, _view[end].Text, spot);
            }

            int close = _view.IsSymbol(head + 2, "(") ? _view.PartnerOf(head + 2) : -1;
            if (close < 0)
            {
                return null;
            }

            end = close;
            IReadOnlyList<string> made = Compose(head + 3, close, spot);
            return made.Count == 1 ? Ledger.Find(scope, made[0], spot) : null;
        }

        // What the expression starting at a token is believed to be, from that token (and the call or access it starts).
        private Guess GuessAt(int index, Spot spot)
        {
            if (!_view.Has(index))
            {
                return Guess.Nothing;
            }

            Gs2Token token = _view[index];
            if (token.Kind == Gs2TokenKind.String)
            {
                return Unquote(token) is { } text ? new Guess("string", string.Empty, Array.AsReadOnly([text])) : Guess.Of("string");
            }

            if (token.Kind == Gs2TokenKind.Number)
            {
                return Guess.Of("number");
            }

            if (token.Kind == Gs2TokenKind.Keyword)
            {
                if (token.Text is "true" or "false")
                {
                    return Guess.Of("bool");
                }

                if (token.Text is "null" or "NULL")
                {
                    return Guess.Of("nil");
                }

                return token.Text == "new" && _view.IsName(index + 1) ? Guess.Of(_view[index + 1].Text) : Guess.Nothing;
            }

            if (token.Kind == Gs2TokenKind.Operator)
            {
                return token.Text is "{" or "[" ? new Guess("array", string.Empty, ArrayStrings(index)) : Guess.Nothing;
            }

            return token.Kind == Gs2TokenKind.Identifier ? GuessName(index, spot) : Guess.Nothing;
        }

        private Guess GuessName(int index, Spot spot)
        {
            string word = FoldName(_view[index].Text);
            if (word is "true" or "false")
            {
                return Guess.Of("bool");
            }

            if (word is "nil" or "null")
            {
                return Guess.Of("nil");
            }

            // The first part: a finder, "scope.name", a parameter, a scope that is an object, or a global list.
            Guess guess;
            int next = index + 1;
            bool certain = true;
            bool client = spot.Side == ScriptSide.Client;
            if (_view.IsSymbol(next, "("))
            {
                guess = FinderGuess(word, next);
                certain = false;
                next = _view.PartnerOf(next) + 1;
                if (next == 0)
                {
                    return guess;
                }
            }
            else if (IsVariableScope(word) && _view.IsSymbol(next, "."))
            {
                bool call = _view.IsName(index + 2) && _view.IsSymbol(index + 3, "(");
                string type = _view.IsName(index + 2) ? ObjectTypes.OfMember(ScopeObject(word), FoldName(_view[index + 2].Text), call, client) : string.Empty;
                if (type.Length > 0)
                {
                    guess = Guess.Of(type);
                    next = call ? _view.PartnerOf(index + 3) + 1 : index + 3;
                    certain = false;
                }
                else if (MemberAt(index, spot, out int end) is { } copied && !_view.IsSymbol(end + 1, "("))
                {
                    guess = new Guess(copied.Type, copied.Argument, copied.Values);
                    next = end + 1;
                }
                else
                {
                    return Guess.Nothing;
                }
            }
            else if (_model.IsParameter(word, spot.Function))
            {
                guess = ParameterTypes[spot.Function] is { } typed && typed.TryGetValue(word, out string? known) ? Guess.Of(known) : Guess.Nothing;
            }
            else if (!IsVariableScope(word) && Ledger.FindBare(word, spot) is { } variable)
            {
                guess = new Guess(variable.Type, variable.Argument, variable.Values);
                certain = false;
            }
            else
            {
                guess = Guess.Of(word == "player" && client ? ClientCatalog.OwnPlayerType : word is "player" or "level" ? word : ObjectTypes.OfVariable(word));
                certain = false;
            }

            return Follow(guess, next, certain, client);
        }

        // What the steps after a value (".name", ".name(...)", "[...]") lead to. A value reached through steps, or that is not
        // "certain", counts only when nothing is done with it ("level.players[0] == player" is no player).
        private Guess Follow(Guess guess, int next, bool certain, bool client)
        {
            while (next > 0 && guess.Type.Length > 0)
            {
                _pulse.Beat();
                if (_view.IsSymbol(next, "["))
                {
                    guess = Guess.Of(ObjectTypes.ElementOf(guess.Type));
                    next = _view.PartnerOf(next) + 1;
                }
                else if (_view.IsSymbol(next, ".") && _view.IsName(next + 1))
                {
                    bool call = _view.IsSymbol(next + 2, "(");
                    guess = Guess.Of(ObjectTypes.OfMember(guess.Type, FoldName(_view[next + 1].Text), call, client));
                    next = call ? _view.PartnerOf(next + 2) + 1 : next + 2;
                }
                else
                {
                    bool done = !_view.Has(next) || _view[next].Kind != Gs2TokenKind.Operator || _view[next].Text is ";" or "," or ")" or "]" or "}";
                    return certain || done ? guess : Guess.Nothing;
                }

                certain = false;
            }

            return Guess.Nothing;
        }

        // The object a scope word is, as ObjectTypes names it; empty for one that only holds variables.
        private static string ScopeObject(string scope) => scope switch
        {
            "player" or "level" => scope,
            "this" or "thiso" => "this",
            _ => string.Empty,
        };

        // The functions whose object is known, with the literal name given to those that find one object by it.
        private Guess FinderGuess(string word, int open)
        {
            string type = ObjectTypes.OfFunction(word);
            return type is "weapon" or "level" || (type == "npc" && word != "putnpc2")
                ? new Guess(type, OnlyStringArgument(open), EmptyValues)
                : Guess.Of(type);
        }

        // The text of the first argument of a call when that argument is one string and nothing more.
        private string OnlyStringArgument(int open)
        {
            int argument = open + 1;
            if (argument >= _view.Length || _view[argument].Kind != Gs2TokenKind.String)
            {
                return string.Empty;
            }

            bool alone = argument + 1 >= _view.Length || _view.IsSymbol(argument + 1, ")") || _view.IsSymbol(argument + 1, ",");
            return alone ? Unquote(_view[argument]) ?? string.Empty : string.Empty;
        }

        // The strings of an array literal that stand alone as elements, each once, at most MaxValues.
        private ReadOnlyCollection<string> ArrayStrings(int open)
        {
            int close = _view.PartnerOf(open);
            if (close < 0)
            {
                return EmptyValues;
            }

            var strings = new List<string>();
            var taken = new HashSet<string>(StringComparer.Ordinal);
            bool atElementStart = true;
            for (int at = open + 1; at < close && strings.Count < MaxValues;)
            {
                _pulse.Beat();
                if (_view.IsSymbol(at, ","))
                {
                    at++;
                    atElementStart = true;
                    continue;
                }

                bool wholeElement = atElementStart && _view[at].Kind == Gs2TokenKind.String && (at + 1 == close || _view.IsSymbol(at + 1, ","));
                if (wholeElement && Unquote(_view[at]) is { } text && taken.Add(text))
                {
                    strings.Add(text);
                }

                atElementStart = false;
                at = Skip(at);
            }

            return strings.Count == 0 ? EmptyValues : strings.AsReadOnly();
        }
    }
}
