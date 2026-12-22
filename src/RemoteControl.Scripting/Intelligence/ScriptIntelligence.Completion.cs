using RemoteControl.Scripting.Semantics;
using RemoteControl.Scripting.Server;

namespace RemoteControl.Scripting.Intelligence;

// Completion by context: which context applies at the caret, and what each one offers. The items are made by
// ScriptIntelligence.CompletionItems.cs; the ranking is the Sink's.
public static partial class ScriptIntelligence
{
    // The rank groups inside one score: variables first, then the members of the object, the script's own functions and enums,
    // the functions of its classes, and last the API, the server's globals and the words of the language.
    private const int VariableGroup = 0;
    private const int MemberGroup = 1;
    private const int ScriptGroup = 2;
    private const int ClassGroup = 3;
    private const int ApiGroup = 4;

    private static readonly string[] Keywords =
    [
        "if", "else", "elseif", "for", "while", "do", "switch", "case", "default", "with", "new", "return", "break", "continue",
        "function", "public", "private", "enum", "const", "import", "true", "false", "null", "in",
        "this", "thiso", "temp", "player", "client", "clientr", "server", "serverr", "serveroptions", "level",
    ];

    private sealed class CompletionRequest
    {
        private readonly IntelligenceContext _context;
        private readonly ScriptModel _model;
        private readonly string _text;
        private readonly int _caret;
        private readonly CompletionTrigger _trigger;
        private readonly CancellationToken _cancellationToken;
        private readonly ApiDefinitionSet _api;
        private readonly IClassSource _classes;
        private ClassWalk? _walk;

        public CompletionRequest(IntelligenceContext context, int caret, CompletionTrigger trigger, CancellationToken cancellationToken)
        {
            _context = context;
            _model = context.Model;
            _text = _model.Text;
            _caret = Math.Clamp(caret, 0, _text.Length);
            _trigger = trigger;
            _cancellationToken = cancellationToken;
            _api = context.Api ?? ApiDefinitionSet.BuiltInOnly;
            _classes = context.Classes ?? NoClassSource.Instance;
        }

        // One walk per request: each class is asked of the source once, whatever the contexts look at.
        private ClassWalk Walk => _walk ??= new ClassWalk(_classes, _cancellationToken);

        public CompletionResult? Run()
        {
            Lexical place = LexicalAt(_text, _caret);
            int prefixStart = CompletionEngine.PrefixStart(_text, _caret);
            string typed = _text.Substring(prefixStart, _caret - prefixStart);
            if (place.Kind == LexicalKind.Comment)
            {
                return Nothing(prefixStart, typed);
            }

            if (place.Kind == LexicalKind.String)
            {
                if (DynamicScopeBefore(_text, place.StringStart) is { } scope)
                {
                    return DynamicNames(scope, place.StringStart);
                }

                // Only the first argument of a finder offers names; any other string (a later argument, a plain string) nothing.
                return FinderBefore(_text, place.StringStart) is { } list
                    ? FinderStrings(list, place.StringStart)
                    : Nothing(prefixStart, typed);
            }

            if (typed.Length > MaxName || (_trigger == CompletionTrigger.Interactive && typed.Length < 2))
            {
                return Nothing(prefixStart, typed);
            }

            if (AfterKeyword(_text, prefixStart, "function"))
            {
                return Events(prefixStart, typed);
            }

            if (AfterKeyword(_text, prefixStart, "new"))
            {
                return Constructible(prefixStart, typed);
            }

            if (prefixStart > 0 && _text[prefixStart - 1] == '.')
            {
                return Members(prefixStart - 1, prefixStart, typed);
            }

            if (prefixStart > 1 && _text[prefixStart - 1] == ':' && _text[prefixStart - 2] == ':')
            {
                return Static(prefixStart - 1, prefixStart, typed);
            }

            return General(prefixStart, typed);
        }

        private static CompletionResult Nothing(int prefixStart, string typed) => new(typed, prefixStart, typed.Length, []);

        private CompletionResult Result(Sink sink, int prefixStart, string typed) => new(typed, prefixStart, typed.Length, sink.Items());

        // After "function": the events of the side, from the server's tables and the API.
        private CompletionResult Events(int prefixStart, string typed)
        {
            var sink = new Sink(typed, _cancellationToken, _context.Usage);
            ScriptSide side = _model.SideAt(_caret);
            if (side == ScriptSide.Server)
            {
                foreach (ServerMember member in ServerCatalog.Events)
                {
                    sink.Add(member.Name, ScriptGroup, () => ServerMemberItem(member));
                }
            }

            foreach (ApiDefinition definition in _api.Definitions)
            {
                if (IsEventDefinition(definition) && IsAvailable(definition, side))
                {
                    sink.Add(definition.Name, ApiGroup, () => ApiItem(definition, member: false));
                }
            }

            return Result(sink, prefixStart, typed);
        }

        // After "new": the constructors the script's imports bring (the imported class's public function of the type's name, which
        // the server calls), the Gui controls, then the classes of the API. Any other class of the server is not offered: "new"
        // makes no object of a class it has not imported.
        private CompletionResult Constructible(int prefixStart, string typed)
        {
            var sink = new Sink(typed, _cancellationToken, _context.Usage);
            ScriptSide side = _model.SideAt(_caret);

            foreach (ImportedType imported in _model.ImportedTypes.Take(MaxImportedConstructors))
            {
                if (FindConstructor(Walk, _classes, imported, imported.TypeName, side) is { } found)
                {
                    sink.Add(found.Function.Name, ClassGroup, () => FunctionItem(found.Function, found.ClassName, CompletionItemKind.Function));
                }
            }

            foreach (string name in GuiCatalog.ControlTypeNames.Append("GuiControlProfile"))
            {
                ApiDefinition definition = _api.Find(name) ?? new ApiDefinition(name, "class", ["name"]);
                sink.Add(name, MemberGroup, () => ApiItem(definition, member: false));
            }

            foreach (ApiDefinition definition in _api.Definitions)
            {
                if (definition.Type.Equals("class", StringComparison.OrdinalIgnoreCase) && !definition.Name.Contains('.', StringComparison.Ordinal)
                    && IsAvailable(definition, side))
                {
                    sink.Add(definition.Name, ApiGroup, () => ApiItem(definition, member: false));
                }
            }

            return Result(sink, prefixStart, typed);
        }

        // Inside the string of "scope.(": the names known in that scope; everything typed in the string is the word.
        private CompletionResult DynamicNames(string scope, int quote)
        {
            int start = quote + 1;
            string typed = _text.Substring(start, _caret - start);
            if (typed.Length > MaxName || typed.AsSpan().IndexOfAny('\n', '\r') >= 0
                || (_trigger == CompletionTrigger.Interactive && typed.Length < 2))
            {
                return Nothing(start, typed);
            }

            char quoteCharacter = _text[quote];
            var sink = new Sink(typed, _cancellationToken, _context.Usage);
            foreach (MemberInfo member in _model.MembersVisibleAt(scope, _caret))
            {
                if (member.Name.Length is > 0 and <= MaxName && !member.Name.Equals(typed, StringComparison.OrdinalIgnoreCase))
                {
                    sink.Add(member.Name, VariableGroup, () => VariableItem(member, Escape(member.Name, quoteCharacter)));
                }
            }

            return new CompletionResult(typed, start, typed.Length, sink.Items());
        }

        // Inside the first string of a finder (findweapon("..."), findplayer("...")): the names of its list. Everything typed after
        // the quote is the word, because a name may hold spaces, dots and slashes. Unlike the other contexts this one also answers
        // an interactive request with fewer than two characters: the names are what the user is writing the string for.
        private CompletionResult FinderStrings(FinderList list, int quote)
        {
            int start = quote + 1;
            string typed = _text.Substring(start, _caret - start);
            if (typed.Length > MaxName || typed.AsSpan().IndexOfAny('\n', '\r') >= 0)
            {
                return Nothing(start, typed);
            }

            char quoteCharacter = _text[quote];
            // Names of the game (accounts among them) are not ranked or counted by use: they never reach the counts file.
            var sink = new Sink(typed, _cancellationToken) { Keyed = false };
            IGameNames? names = _context.Names;
            if (names is not null && list == FinderList.Players)
            {
                AddPlayers(sink, names.Players, quoteCharacter);
            }
            else if (names is not null)
            {
                string label = FinderNames.Label(list);
                int count = 0;
                foreach (string name in FinderNames.NamesOf(list, names))
                {
                    if (++count > FinderNames.MaxNames)
                    {
                        break;
                    }

                    if (IsWritableName(name))
                    {
                        sink.Add(name, VariableGroup, () => GameNameItem(name, label, Escape(name, quoteCharacter)));
                    }
                }
            }

            return new CompletionResult(typed, start, typed.Length, sink.Items());
        }

        // The account, nick and community name of every player online, the account being what is written for any of them.
        private static void AddPlayers(Sink sink, IReadOnlyList<OnlinePlayer> players, char quote)
        {
            int count = 0;
            foreach (OnlinePlayer player in players ?? [])
            {
                if (player is null)
                {
                    continue;
                }

                if (++count > FinderNames.MaxNames)
                {
                    break;
                }

                string account = player.Account ?? string.Empty;
                foreach ((string alias, string kind) in new[] { (account, "ACCOUNT"), (player.Nick ?? string.Empty, "NICK"), (player.CommunityName ?? string.Empty, "COMMUNITY") })
                {
                    string written = account.Length > 0 ? account : alias;
                    if (IsWritableName(alias) && IsWritableName(written))
                    {
                        sink.Add(alias, VariableGroup, () => PlayerItem(alias, kind, account) with { InsertText = Escape(written, quote) });
                    }
                }
            }
        }

        // After a dot: the members of the object before it.
        private CompletionResult? Members(int dot, int prefixStart, string typed)
        {
            Receiver? receiver = ReceiverResolver.Resolve(_context, dot);
            _cancellationToken.ThrowIfCancellationRequested();
            if (receiver is null)
            {
                return null;
            }

            ScriptSide side = _model.SideAt(dot);
            var sink = new Sink(typed, _cancellationToken, _context.Usage);
            sink.Receiver = UsageReceiver(receiver);
            if (receiver.Scope.Length > 0)
            {
                AddVariables(sink, _model.MembersVisibleAt(receiver.Scope, dot), typed);
            }

            if (receiver.Kind == ReceiverKind.None)
            {
                // A name the resolver does not know may be an enum: its members come after the dot.
                string word = WordBefore(_text, dot, out bool afterDot);
                if (receiver.Scope.Length == 0 && word.Length > 0 && !afterDot && FindEnum(word) is { } enumeration)
                {
                    sink.Receiver = word.ToLowerInvariant();
                    AddEnumMembers(sink, enumeration);
                }

                return sink.Count == 0 ? null : Result(sink, prefixStart, typed);
            }

            AddObject(sink, receiver, side, general: false);

            // The script's own object has members in the tables on the server side only (on the client it may be an NPC, a weapon or a level).
            // When nothing else was found either, this layer knows nothing there: the old completion answers.
            if (sink.Count == 0 && IsEmptyOnlyBySide(receiver, side))
            {
                return null;
            }

            return Result(sink, prefixStart, typed);
        }

        // The receiver part of a use key: what kind of object the members belong to, so that "account" of a player and of a class differ.
        private static string UsageReceiver(Receiver receiver)
        {
            string name = receiver.Scope.Length > 0 ? receiver.Scope
                : receiver.Kind is ReceiverKind.Class or ReceiverKind.ClassStatic && receiver.Name.Length > 0 ? receiver.Name
                : receiver.Kind is ReceiverKind.Gui or ReceiverKind.GuiProfile or ReceiverKind.Joined or ReceiverKind.Class && receiver.TypeName.Length > 0 ? receiver.TypeName
                : receiver.Kind.ToString();
            return name.ToLowerInvariant();
        }

        // Whether the tables give a receiver nothing on this side but members on the other one.
        private static bool IsEmptyOnlyBySide(Receiver receiver, ScriptSide side)
        {
            ScriptSide other = side == ScriptSide.Server ? ScriptSide.Client : ScriptSide.Server;
            return ReceiverResolver.ServerMembers(receiver, side).Count == 0 && ReceiverResolver.ServerMembers(receiver, other).Count > 0;
        }

        // After "Class::": the public functions of the class, with what it imports; nothing from a class that cannot be read.
        private CompletionResult? Static(int colon, int prefixStart, string typed)
        {
            Receiver? receiver = ReceiverResolver.Resolve(_context, colon);
            if (receiver is not { Kind: ReceiverKind.ClassStatic, Name.Length: > 0 })
            {
                return null;
            }

            var sink = new Sink(typed, _cancellationToken, _context.Usage);
            sink.Receiver = receiver.Name.ToLowerInvariant();
            AddWalked(sink, [(receiver.Name, false)], _model.SideAt(colon));
            return Result(sink, prefixStart, typed);
        }

        // Anywhere else: what the script has at the caret, its classes, then the API and the words of the language.
        private CompletionResult General(int prefixStart, string typed)
        {
            ScriptSide side = _model.SideAt(_caret);
            var sink = new Sink(typed, _cancellationToken, _context.Usage);
            if (_model.FunctionAt(_caret) is { } function)
            {
                foreach (string parameter in function.Parameters)
                {
                    if (IsPlainName(parameter) && !parameter.Equals(typed, StringComparison.OrdinalIgnoreCase))
                    {
                        sink.Add(parameter, VariableGroup, () => ParameterItem(parameter, function));
                    }
                }
            }

            AddVariables(sink, _model.MembersVisibleAt("temp", _caret), typed);
            AddVariables(sink, _model.MembersVisibleAt("this", _caret), typed);

            // The constants of this part of the script declared before the caret, ranked with the variables. Those of a class the
            // script joins or imports are never offered: the server puts a constant's value in when it compiles the script that
            // declares it, so another script's constants are unknown names here.
            foreach (ConstantInfo constant in _model.ConstantsKnownAt(_caret))
            {
                // The item shows the value the server puts there: that of the last declaration of the name.
                sink.Add(constant.Name, VariableGroup, () => ConstantItem(_model.FindConstant(constant.Name, _caret) ?? constant));
            }

            // Inside "with (expression)" and a Gui block, what that object has is written without "this.".
            Receiver? self = ReceiverResolver.ThisAt(_context, _caret);
            _cancellationToken.ThrowIfCancellationRequested();
            if (self is { Kind: not (ReceiverKind.This or ReceiverKind.None) })
            {
                AddObject(sink, self, side, general: true);
            }

            AddScriptFunctions(sink, side);
            AddEnums(sink, OnSide(_model.Enums, side), "SCRIPT", ScriptGroup);
            List<(string Name, bool Joined)> roots = ScriptRoots(self);
            AddWalked(sink, roots, side);
            AddEnums(sink, OnSide(Walk.Enums(roots.Select(root => root.Name)), side), "CLASS", ClassGroup);

            foreach (ApiDefinition definition in _api.Definitions)
            {
                if (!definition.Name.Contains('.', StringComparison.Ordinal) && IsAvailable(definition, side))
                {
                    sink.Add(definition.Name, ApiGroup, () => ApiItem(definition, member: false));
                }
            }

            if (side == ScriptSide.Server)
            {
                foreach (ServerMember global in ServerCatalog.Globals)
                {
                    if (global.Kind != ServerMemberKind.Event)
                    {
                        sink.Add(global.Name, ApiGroup, () => ServerMemberItem(global));
                    }
                }
            }

            foreach (string keyword in Keywords)
            {
                sink.Add(keyword, ApiGroup, () => KeywordItem(keyword));
            }

            return Result(sink, prefixStart, typed);
        }

        // What an object offers: the members of its type in the API (as the hover, which has more to say about them), those the
        // tables give it, and the functions of
        // the classes it was made from or joined to, or of its weapon or NPC script. In the general context the script's own
        // functions are added by the caller.
        private void AddObject(Sink sink, Receiver receiver, ScriptSide side, bool general)
        {
            if (receiver.Kind is (ReceiverKind.Gui or ReceiverKind.GuiProfile or ReceiverKind.Joined or ReceiverKind.Class) && receiver.TypeName.Length > 0)
            {
                foreach (ApiDefinition definition in _api.MembersOf(receiver.TypeName))
                {
                    if (IsAvailable(definition, side))
                    {
                        sink.Add(definition.Name, MemberGroup, () => ApiItem(definition, member: true));
                    }
                }
            }

            foreach (ServerMember member in ReceiverResolver.ServerMembers(receiver, side))
            {
                sink.Add(member.Name, MemberGroup, () => ServerMemberItem(member));
            }

            switch (receiver.Kind)
            {
                case ReceiverKind.This:
                    if (!general)
                    {
                        AddScriptFunctions(sink, side);
                    }

                    AddWalked(sink, ScriptRoots(receiver), side);
                    break;
                case ReceiverKind.Joined:
                    AddWalked(sink, receiver.JoinedClasses.Select(name => (name, true)), side);
                    break;
                case ReceiverKind.Class when receiver.Name.Length > 0:
                    AddWalked(sink, [(receiver.Name, false)], side);
                    break;
                // Server side only: findweapon and findnpc cannot be called from a client side script.
                case ReceiverKind.Npc or ReceiverKind.Weapon when side == ScriptSide.Server && ClassNames.IsSafeScriptName(receiver.Name):
                    ClassLookup lookup = receiver.Kind == ReceiverKind.Npc ? _classes.FindNpc(receiver.Name) : _classes.FindWeapon(receiver.Name);
                    _cancellationToken.ThrowIfCancellationRequested();
                    if (lookup.State == ClassState.Readable && lookup.Summary is { } summary)
                    {
                        string origin = string.IsNullOrEmpty(lookup.ExactName) ? receiver.Name : lookup.ExactName;
                        foreach (FunctionInfo function in summary.Functions)
                        {
                            if (function.Side == side && function.Visibility == FunctionVisibility.Public)
                            {
                                sink.Add(function.Name, ClassGroup, () => FunctionItem(function, origin, CompletionItemKind.Function));
                            }
                        }
                    }

                    break;
            }
        }

        private List<(string Name, bool Joined)> ScriptRoots(Receiver? self) => ScriptIntelligence.ScriptRoots(_model, self);

        private void AddWalked(Sink sink, IEnumerable<(string Name, bool Joined)> roots, ScriptSide side)
        {
            foreach (WalkedFunction walked in Walk.Functions(roots, side))
            {
                sink.Add(walked.Function.Name, ClassGroup, () => FunctionItem(walked.Function, walked.ClassName, CompletionItemKind.Function));
            }
        }

        private void AddScriptFunctions(Sink sink, ScriptSide side)
        {
            foreach (FunctionInfo function in _model.Functions)
            {
                if (function.Side == side)
                {
                    sink.Add(function.Name, ScriptGroup, () => FunctionItem(function, "SCRIPT", CompletionItemKind.Function));
                }
            }
        }

        // The variables of a scope that can be written after a dot or alone; the word being typed is not offered as itself.
        private static void AddVariables(Sink sink, IReadOnlyList<MemberInfo> members, string typed)
        {
            foreach (MemberInfo member in members)
            {
                if (IsPlainName(member.Name) && !member.Name.Equals(typed, StringComparison.OrdinalIgnoreCase))
                {
                    sink.Add(member.Name, VariableGroup, () => VariableItem(member, member.Name));
                }
            }
        }

        // A named enum is offered by its name (its members come after "Name."); the members of an enum without a name alone.
        private static void AddEnums(Sink sink, IReadOnlyList<EnumInfo> enums, string origin, int group)
        {
            foreach (EnumInfo enumeration in enums)
            {
                if (enumeration.Name.Length > 0)
                {
                    sink.Add(enumeration.Name, group, () => EnumItem(enumeration, origin));
                    continue;
                }

                foreach (EnumMember member in enumeration.Members)
                {
                    sink.Add(member.Name, group, () => EnumMemberItem(member, enumeration));
                }
            }
        }

        private static void AddEnumMembers(Sink sink, EnumInfo enumeration)
        {
            foreach (EnumMember member in enumeration.Members)
            {
                sink.Add(member.Name, VariableGroup, () => EnumMemberItem(member, enumeration));
            }
        }

        // The enum of a name on the side of the caret: the script's, else one of the classes it joins or imports.
        private EnumInfo? FindEnum(string name)
        {
            ScriptSide side = _model.SideAt(_caret);
            foreach (EnumInfo enumeration in OnSide(_model.Enums, side))
            {
                if (enumeration.Members.Count > 0 && enumeration.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    return enumeration;
                }
            }

            foreach (EnumInfo enumeration in OnSide(Walk.Enums(ScriptRoots(ReceiverResolver.ThisAt(_context, _caret)).Select(root => root.Name)), side))
            {
                if (enumeration.Members.Count > 0 && enumeration.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    return enumeration;
                }
            }

            return null;
        }
    }

    // The classes whose functions the script reaches without a receiver: the classes the script joins and those the object at
    // an offset ("self", what "this" is there) joins (all their functions), then the classes it imports (their public functions).
    private static List<(string Name, bool Joined)> ScriptRoots(ScriptModel model, Receiver? self)
    {
        var roots = new List<(string Name, bool Joined)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (JoinInfo join in model.Joins)
        {
            if (!join.IsImport && join.OwnerKey == "script" && join.Receiver.Length == 0 && seen.Add(join.ClassName))
            {
                roots.Add((join.ClassName, true));
            }
        }

        foreach (string name in self?.JoinedClasses ?? [])
        {
            if (seen.Add(name))
            {
                roots.Add((name, true));
            }
        }

        var imported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (JoinInfo import in model.Joins)
        {
            if (import.IsImport && imported.Add(import.ClassName))
            {
                roots.Add((import.ClassName, false));
            }
        }

        return roots;
    }

    // The enums declared on a side. The server compiles the part before //#CLIENTSIDE and the part after it as two scripts, so an
    // enum is known only in its own part.
    private static List<EnumInfo> OnSide(IReadOnlyList<EnumInfo> enums, ScriptSide side) =>
        enums.Where(enumeration => enumeration.Side == side).ToList();

    // Whether the API marks a definition as an event: a name "on" + capital, typed as an event or a function.
    private static bool IsEventDefinition(ApiDefinition definition)
    {
        string name = definition.Name;
        if (name.Length < 3 || !name.StartsWith("on", StringComparison.OrdinalIgnoreCase) || name.Contains('.', StringComparison.Ordinal))
        {
            return false;
        }

        string type = definition.Type.ToLowerInvariant();
        return type == "event" || (type is "function" or "" && char.IsUpper(name[2]));
    }

    // Whether a definition of the API exists on a side: one scoped to the client or the server only on that side.
    private static bool IsAvailable(ApiDefinition definition, ScriptSide side) => definition.Scope.ToLowerInvariant() switch
    {
        "client" or "clientside" => side == ScriptSide.Client,
        "server" or "serverside" => side == ScriptSide.Server,
        _ => true,
    };
}
