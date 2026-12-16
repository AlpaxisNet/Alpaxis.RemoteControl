using RemoteControl.Scripting.Semantics;
using RemoteControl.Scripting.Server;

namespace RemoteControl.Scripting.Intelligence;

// The ranking of completion candidates and the items they become.
public static partial class ScriptIntelligence
{
    // The most candidates one request collects before it stops taking more.
    private const int MaxCandidates = 100_000;

    // The most members of an enum its item lists.
    private const int MaxEnumMembersShown = 20;

    // The longest value of a constant shown.
    private const int MaxConstantValueShown = 120;

    /// <summary>
    /// The candidates of one request. A name is taken once (without case), the first time it is added, so what is added first
    /// wins: the callers add the nearest things first. A candidate that does not match what was typed is dropped. The kept ones
    /// are ordered by <see cref="CompletionRanking"/> score, then by rank group, then by name; only the first
    /// <see cref="MaximumProposals"/> are made into items.
    /// </summary>
    private sealed class Sink(string typed, CancellationToken cancellationToken, CompletionUsage? usage = null)
    {
        private readonly string _needle = typed.ToLowerInvariant();
        private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<Candidate> _candidates = [];
        private int _offered;

        public int Count => _candidates.Count;

        /// <summary>The kind of object whose members are being added (lower case), part of the use key; empty when there is none.</summary>
        public string Receiver { get; set; } = string.Empty;

        /// <summary>Whether the items get a use key (false for names of the game: players, weapons, NPCs, levels).</summary>
        public bool Keyed { get; init; } = true;

        public void Add(string name, int group, Func<CompletionItem> make)
        {
            if ((++_offered & 1023) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (string.IsNullOrEmpty(name) || name.Length > MaxName || _candidates.Count >= MaxCandidates)
            {
                return;
            }

            string key = name.ToLowerInvariant();
            int score = CompletionRanking.ScoreLower(key, _needle);
            if (score >= 0 && _names.Add(name))
            {
                string receiver = Receiver;
                double use = usage is null ? 0 : usage.Score(CompletionUsage.KeyFor(receiver, key));
                _candidates.Add(new Candidate(score, group, use, key, receiver, _candidates.Count, make));
            }
        }

        public IReadOnlyList<CompletionItem> Items()
        {
            cancellationToken.ThrowIfCancellationRequested();
            _candidates.Sort(Candidate.Compare);
            int count = Math.Min(_candidates.Count, MaximumProposals);
            var items = new CompletionItem[count];
            for (int index = 0; index < count; index++)
            {
                Candidate candidate = _candidates[index];
                CompletionItem item = candidate.Make();
                items[index] = Keyed ? item with { UsageKey = CompletionUsage.KeyFor(candidate.Receiver, candidate.Key) } : item;
            }

            return items;
        }
    }

    private readonly record struct Candidate(int Score, int Group, double Use, string Key, string Receiver, int Order, Func<CompletionItem> Make)
    {
        public static int Compare(Candidate left, Candidate right)
        {
            int order = left.Score.CompareTo(right.Score);
            if (order == 0)
            {
                order = left.Group.CompareTo(right.Group);
            }

            // Use only breaks a tie of match and group; a candidate never changes group or beats a better match.
            if (order == 0)
            {
                order = right.Use.CompareTo(left.Use);
            }

            if (order == 0)
            {
                order = string.CompareOrdinal(left.Key, right.Key);
            }

            return order != 0 ? order : left.Order.CompareTo(right.Order);
        }
    }

    // A function of the script, of a class, of a weapon or of an NPC; "origin" is the scope column (SCRIPT or the class).
    private static CompletionItem FunctionItem(FunctionInfo function, string origin, CompletionItemKind kind)
    {
        JsDoc doc = function.Doc ?? JsDoc.Empty;
        ApiDefinition definition = FunctionDefinition(function);
        string info = definition.CompletionInfo;
        if (function.Visibility != FunctionVisibility.Implicit)
        {
            info += "\n" + (function.Visibility == FunctionVisibility.Public ? "Public" : "Private");
        }

        info += origin == "SCRIPT" ? "\nIn this script" : "\nFrom " + origin;
        string documentation = doc.ToText();
        if (documentation.Length > 0)
        {
            info += "\n" + documentation;
        }

        return new CompletionItem(definition.CompletionLabel, function.Name, kind, kind == CompletionItemKind.Class ? "Class" : "Function",
            origin, info, definition.CompletionSummary, definition);
    }

    // The definition a function of a script stands for: its name, parameters and side, with the return type and summary of its JSDoc.
    private static ApiDefinition FunctionDefinition(FunctionInfo function)
    {
        JsDoc doc = function.Doc ?? JsDoc.Empty;
        return new ApiDefinition(function.Name, "Function", function.Parameters, doc.ReturnType,
            function.Side == ScriptSide.Client ? "client" : "server", doc.Summary);
    }

    // A member, global or event from the server's tables or the Gui tables.
    private static CompletionItem ServerMemberItem(ServerMember member)
    {
        string type = member.Kind switch
        {
            ServerMemberKind.Function => "function",
            ServerMemberKind.Event => "event",
            ServerMemberKind.ReadOnlyProperty => "read-only property",
            ServerMemberKind.Variable => "variable",
            _ => "property",
        };
        string scope = member.Receiver.Length == 0 ? "SERVERSIDE" : member.Receiver;
        var definition = new ApiDefinition(member.Name, type, member.Parameters, member.Returns, string.Empty, member.Help);
        if (member.Kind is ServerMemberKind.Function or ServerMemberKind.Event)
        {
            // The definition's info starts with the type; the receiver goes beside it, and the help after it.
            string functionInfo = type + "  " + scope + definition.CompletionInfo[type.Length..]
                + (member.Help.Length > 0 ? "\n" + member.Help : string.Empty);
            return new CompletionItem(definition.CompletionLabel, member.Name, CompletionItemKind.Function, Capitalized(type), scope,
                functionInfo, definition.CompletionSummary, definition);
        }

        string summary = member.Name + (member.Returns.Length > 0 ? "  →  " + member.Returns : string.Empty)
            + (member.Help.Length > 0 ? "\n" + member.Help : string.Empty);
        string info = type + "  " + scope + (member.Returns.Length > 0 ? "\nType: " + member.Returns : string.Empty)
            + (member.Help.Length > 0 ? "\n" + member.Help : string.Empty);
        return new CompletionItem(member.Name, member.Name, CompletionItemKind.Member, Capitalized(type), scope, info, summary, definition);
    }

    // An entry of the API; "member" for the members of a type (GuiWindowCtrl.canClose), whose properties are members.
    private static CompletionItem ApiItem(ApiDefinition definition, bool member)
    {
        string type = definition.Type.ToLowerInvariant();
        CompletionItemKind kind = type switch
        {
            "class" => CompletionItemKind.Class,
            "property" or "variable" => member ? CompletionItemKind.Member : CompletionItemKind.Property,
            _ => CompletionItemKind.Function,
        };
        return new CompletionItem(definition.CompletionLabel, definition.Name, kind, definition.Type.Length == 0 ? "Function" : definition.Type,
            definition.ScopeLabel, definition.CompletionInfo, definition.CompletionSummary, definition);
    }

    // A variable of the script; "insert" is what is written (escaped inside a string).
    private static CompletionItem VariableItem(MemberInfo member, string insert)
    {
        string written = member.Scope + "." + member.Name;
        string type = member.Type.Length == 0 ? string.Empty : member.Type + (member.TypeArgument.Length > 0 ? " \"" + member.TypeArgument + "\"" : string.Empty);
        string info = member.Scope + (member.Dynamic ? " dynamic variable" : " variable") + (type.Length > 0 ? "\nType: " + type : string.Empty)
            + (member.Values.Count == 1 ? "\nValue: \"" + member.Values[0] + "\"" : string.Empty);
        string summary = written + (type.Length > 0 ? "  →  " + type : string.Empty);
        return new CompletionItem(member.Name, insert, CompletionItemKind.Variable, "Variable", member.Scope.ToUpperInvariant(), info, summary, null);
    }

    private static CompletionItem ParameterItem(string name, FunctionInfo function)
    {
        string text = function.Doc?.Params.FirstOrDefault(parameter => parameter.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } documented
            ? (documented.Type.Length > 0 ? " (" + documented.Type + ")" : string.Empty) + (documented.Text.Length > 0 ? ": " + documented.Text : string.Empty)
            : string.Empty;
        string info = "Parameter of " + function.Name + text;
        return new CompletionItem(name, name, CompletionItemKind.Variable, "Parameter", "PARAMETER", info, info, null);
    }

    private static CompletionItem EnumItem(EnumInfo enumeration, string origin)
    {
        string members = string.Join(", ", enumeration.Members.Take(MaxEnumMembersShown).Select(member => member.Name))
            + (enumeration.Members.Count > MaxEnumMembersShown ? ", ..." : string.Empty);
        string summary = "enum " + enumeration.Name + " { " + members + " }";
        return new CompletionItem(enumeration.Name, enumeration.Name, CompletionItemKind.Enum, "Enum", origin, summary, summary, null);
    }

    private static CompletionItem EnumMemberItem(EnumMember member, EnumInfo enumeration)
    {
        string owner = enumeration.Name.Length == 0 ? "enum" : "enum " + enumeration.Name;
        string summary = member.Name + (member.Value is { Length: > 0 } value ? " = " + value : string.Empty) + "\nMember of " + owner;
        return new CompletionItem(member.Name, member.Name, CompletionItemKind.Enum, "Enum member", owner.ToUpperInvariant(), summary, summary, null);
    }

    // A constant of the script: its declaration as the signature, its type and value, then its comment.
    private static CompletionItem ConstantItem(ConstantInfo constant)
    {
        string info = "Constant  SCRIPT" + (constant.Type.Length > 0 ? "\nType: " + constant.Type : string.Empty)
            + "\nValue: " + ConstantValue(constant) + (constant.Doc.Length > 0 ? "\n" + constant.Doc : string.Empty);
        string summary = ConstantSignature(constant) + (constant.Doc.Length > 0 ? "\n" + constant.Doc : string.Empty);
        return new CompletionItem(constant.Name, constant.Name, CompletionItemKind.Constant, "Constant", "SCRIPT", info, summary, null);
    }

    // "const NAME = value" on one line, the value cut to a length a list or a hover can show.
    private static string ConstantSignature(ConstantInfo constant) => "const " + constant.Name + " = " + ConstantValue(constant);

    private static string ConstantValue(ConstantInfo constant) =>
        Clip(string.Join(' ', constant.Value.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)), MaxConstantValueShown);

    private static CompletionItem KeywordItem(string keyword)
    {
        string info = ScriptModel.IsVariableScope(keyword) ? "Scope of variables" : "Word of the language";
        return new CompletionItem(keyword, keyword, CompletionItemKind.Keyword, "Keyword", string.Empty, info, keyword + "\n" + info, null);
    }

    // An online player by one of its names (the C++ list's "alias  [KIND]"); the account is what is written.
    private static CompletionItem PlayerItem(string alias, string kind, string account)
    {
        string detail = "Online player" + (account.Length == 0 ? string.Empty : " — " + account);
        return new CompletionItem(alias + "  [" + kind + "]", account.Length == 0 ? alias : account, CompletionItemKind.Player, "Player",
            string.Empty, detail, detail, null);
    }

    // A weapon, NPC or level of the game inside the string of a finder; "insert" is the name as it is written in that string.
    private static CompletionItem GameNameItem(string name, string kind, string insert)
    {
        string detail = kind + " of the server";
        return new CompletionItem(name, insert, CompletionItemKind.Identifier, kind, kind.ToUpperInvariant(), detail, detail + " — " + name, null);
    }

    private static string Capitalized(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
