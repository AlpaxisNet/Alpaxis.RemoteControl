using System.Collections.ObjectModel;

namespace RemoteControl.Scripting.Semantics;

/// <summary>
/// A variable of a script: a member of <c>temp</c>, <c>this</c>, <c>thiso</c>, <c>player</c>, <c>client</c>, <c>clientr</c>,
/// <c>server</c>, <c>serverr</c>, <c>serveroptions</c> or <c>level</c>, with what its assignments show about it.
/// </summary>
/// <param name="Scope">The scope word in lower case, as first written (<c>this</c> or <c>thiso</c> for the members of an object).</param>
/// <param name="Name">The name as first written.</param>
/// <param name="Dynamic">True when the member is only known through <c>scope.("...")</c>, never by its plain name.</param>
/// <param name="Type">
/// What the last assignment in the text gave (or a <c>for</c> loop over a list with values): an empty text when nothing is known
/// or the last assignment cannot be typed, <c>string</c>, <c>number</c>,
/// <c>bool</c>, <c>array</c>, <c>nil</c>, <c>player</c>, <c>npc</c>, <c>weapon</c>, <c>level</c>, <c>showimg</c>, the class or Gui type written
/// after <c>new</c>, or the class of what an object returns; a list whose elements are known is their type with <c>[]</c>
/// (<c>player[]</c>).
/// </param>
/// <param name="TypeArgument">The string given to <c>findnpc</c>, <c>findweapon</c> or <c>findlevel</c> when it is a literal; otherwise an empty text.</param>
/// <param name="Values">The literal strings the member is known to hold (at most 128, each at most 512 characters).</param>
/// <param name="OwnerKey">
/// For <c>this</c> and <c>thiso</c>, the <see cref="ScopeBlock.Key"/> of the object: the innermost <c>with</c> or Gui block, else
/// <c>script</c> (always <c>script</c> for <c>thiso</c>). An empty text for the other scopes.
/// </param>
/// <param name="Side">The part of the script the member was first written in.</param>
/// <param name="FunctionIndex">For <c>temp</c>, the index in <see cref="ScriptModel.Functions"/> of its function, or -1 at script level; -1 for the other scopes.</param>
public sealed record MemberInfo(
    string Scope,
    string Name,
    bool Dynamic,
    string Type,
    string TypeArgument,
    IReadOnlyList<string> Values,
    string OwnerKey,
    ScriptSide Side,
    int FunctionIndex);

// The variables of a script. Building them takes three steps over the tokens the structure was read from:
//  1. one walk that notes every "scope.name" / "scope.(...)" access and every call of a function of this script, together with
//     the function and object that surround it (ScriptModel.MemberSites.cs);
//  2. a reasoner that settles the accesses in text order, types the parameters from the calls, then settles the accesses once
//     more so that a member assigned from a parameter gets the parameter's type (ScriptModel.MemberTypes.cs);
//  3. the freezing of the result into the lists and tables below.
// The reasoner only looks at the first token of what is assigned and the steps after it; there is no flow analysis, and every loop is bounded.
public sealed partial class ScriptModel
{
    /// <summary>The most members kept.</summary>
    internal const int MaxMembers = 65_536;

    /// <summary>The most literal values kept for one member.</summary>
    internal const int MaxValues = 128;

    /// <summary>The longest literal value or dynamic name kept.</summary>
    internal const int MaxValueLength = 512;

    /// <summary>The most names one <c>scope.(...)</c> can make.</summary>
    internal const int MaxDynamicNames = 128;

    private static readonly string[] ScopeWords =
    [
        "temp", "this", "thiso", "player", "client", "clientr", "server", "serverr", "serveroptions", "level",
    ];

    private static readonly FrozenWords ScopeWordSet = new(ScopeWords);

    private static readonly ReadOnlyCollection<string> EmptyValues = new([]);
    private static readonly ReadOnlyCollection<MemberInfo> EmptyMembers = new([]);

    // The scope of the variables written without one.
    private const string NoScope = "";

    // Every member, those without a scope included; Members leaves these out.
    private IReadOnlyList<MemberInfo> _allMembers = EmptyMembers;
    private IReadOnlyList<MemberInfo> _members = EmptyMembers;
    private Dictionary<(MemberGroup Group, string Name), int> _memberSlots = [];
    private Dictionary<MemberGroup, ReadOnlyCollection<MemberInfo>> _membersByGroup = [];
    private Dictionary<string, string>?[] _parameterTypes = [];

    // Per block (index in Scopes): the block whose object "this" names there. A with or Gui block is an object of its own;
    // every other block borrows the object of the block around it, and the script is the object at the top.
    private int[] _objectBlocks = [0];

    /// <summary>The members of every scope, in the order first written; at most 65 536.</summary>
    public IReadOnlyList<MemberInfo> Members => _members;

    /// <summary>
    /// Whether a word is a scope that holds variables: <c>temp</c>, <c>this</c>, <c>thiso</c>, <c>player</c>, <c>client</c>,
    /// <c>clientr</c>, <c>server</c>, <c>serverr</c>, <c>serveroptions</c> or <c>level</c>, in any case.
    /// </summary>
    /// <param name="word">The word.</param>
    /// <returns>True for a scope word.</returns>
    public static bool IsVariableScope(string word) => word is not null && ScopeWordSet.Contains(FoldName(word));

    /// <summary>
    /// The members of a scope that can be reached at an offset, in the order first written: for <c>temp</c>, those of the
    /// function at the offset (or of the script level outside every function); for <c>this</c>, those of the object at the
    /// offset; for <c>thiso</c>, those of the script; for the other scopes, all of the side of the offset.
    /// </summary>
    /// <param name="scope">The scope word, in any case.</param>
    /// <param name="offset">An offset in the text.</param>
    /// <returns>The members; empty for a word that is not a scope.</returns>
    public IReadOnlyList<MemberInfo> MembersVisibleAt(string scope, int offset) =>
        GroupAt(scope, offset) is { } group && _membersByGroup.TryGetValue(group, out ReadOnlyCollection<MemberInfo>? list)
            ? list
            : EmptyMembers;

    /// <summary>The member of a scope with a name, as seen from an offset (see <see cref="MembersVisibleAt"/>); names compare without case.</summary>
    /// <param name="scope">The scope word, in any case.</param>
    /// <param name="name">The member name.</param>
    /// <param name="offset">An offset in the text.</param>
    /// <returns>The member, or null.</returns>
    public MemberInfo? FindMember(string scope, string name, int offset)
    {
        if (name is null || GroupAt(scope, offset) is not { } group)
        {
            return null;
        }

        return _memberSlots.TryGetValue((group, FoldName(name)), out int slot) ? _allMembers[slot] : null;
    }

    /// <summary>
    /// The variable that a name without a scope means at an offset. As in the game, the name is looked for in <c>temp</c>, then in the
    /// object at the offset and in the script's own; else it is a variable that was given a value without a scope, first in the
    /// function at the offset, then anywhere on its side.
    /// </summary>
    /// <param name="name">The name; names compare without case.</param>
    /// <param name="offset">An offset in the text.</param>
    /// <returns>The variable, or null when there is none or the name is a parameter there.</returns>
    internal MemberInfo? FindVariable(string name, int offset)
    {
        int function = FunctionIndexAt(offset);
        if (IsParameter(name, function))
        {
            return null;
        }

        string folded = FoldName(name);
        ScriptSide side = SideAt(offset);
        return FindMember("temp", name, offset) ?? FindMember("this", name, offset) ?? FindMember("thiso", name, offset)
            ?? (_memberSlots.TryGetValue((BareGroup(function, side), folded), out int own)
                || _memberSlots.TryGetValue((BareGroup(-1, side), folded), out own) ? _allMembers[own] : null);
    }

    private bool IsParameter(string name, int function) =>
        function >= 0 && _functions[function].Parameters.Any(parameter => FoldName(parameter) == FoldName(name));

    // Variables without a scope: one space per function, and one per side (function -1) with what any function gave them last. The
    // same name often is something else in another function (the variable of a loop).
    private static MemberGroup BareGroup(int function, ScriptSide side) => new(NoScope, function, string.Empty, side);

    /// <summary>
    /// The type of a parameter of the function whose body holds an offset, from the first call in this script that gives that
    /// argument a known type.
    /// </summary>
    /// <param name="name">The parameter name; names compare without case.</param>
    /// <param name="offset">An offset in the text.</param>
    /// <returns>The type, or an empty text when it is not known or the name is not a parameter there.</returns>
    public string TypeOfParameter(string name, int offset)
    {
        if (name is null)
        {
            return string.Empty;
        }

        int function = FunctionIndexAt(offset);
        Dictionary<string, string>? known = function >= 0 && function < _parameterTypes.Length ? _parameterTypes[function] : null;
        return known is not null && known.TryGetValue(FoldName(name), out string? type) ? type : string.Empty;
    }

    /// <summary>A name with the ASCII letters in lower case: the way the language compares names (<c>A</c> is <c>a</c>, <c>Σ</c> is not <c>ς</c>).</summary>
    internal static string FoldName(string name)
    {
        int firstUpper = name.AsSpan().IndexOfAnyInRange('A', 'Z');
        if (firstUpper < 0)
        {
            return name;
        }

        char[] folded = name.ToCharArray();
        for (int i = firstUpper; i < folded.Length; i++)
        {
            if (folded[i] is >= 'A' and <= 'Z')
            {
                folded[i] = (char)(folded[i] | 0x20);
            }
        }

        return new string(folded);
    }

    // The group of members a scope word names at an offset; null for a word that is not a scope.
    private MemberGroup? GroupAt(string scope, int offset)
    {
        if (!IsVariableScope(scope))
        {
            return null;
        }

        int block = ScopeIndexAt(offset);
        int objectBlock = block < _objectBlocks.Length ? _objectBlocks[block] : 0;
        return GroupFor(FoldName(scope), new Spot(FunctionIndexAt(offset), objectBlock, SideAt(offset)));
    }

    // Which members share a name space: temp is per function body (and side), this per object (and side), thiso is the this of
    // the script, and every other scope is one space per side.
    private MemberGroup GroupFor(string foldedScope, Spot spot) => foldedScope switch
    {
        "temp" => new MemberGroup("temp", spot.Function, string.Empty, spot.Side),
        "this" => new MemberGroup("this", -1, _scopes[spot.ObjectBlock].Key, spot.Side),
        "thiso" => new MemberGroup("this", -1, ScriptKey, spot.Side),
        _ => new MemberGroup(foldedScope, -1, string.Empty, spot.Side),
    };

    private void ReadMembers(List<Gs2Token> tokens, CancellationToken cancellationToken)
    {
        _objectBlocks = ObjectBlocks();

        var pulse = new Pulse(cancellationToken);
        var view = new TokenView(Text, tokens);
        var sites = new SiteCollector(this, view, pulse);
        sites.Collect();

        var reasoner = new TypeReasoner(this, view, pulse, sites.FunctionsByName);
        reasoner.Settle(sites.Accesses);
        reasoner.TypeParameters(sites.Calls);
        reasoner.Settle(sites.Accesses);

        Freeze(reasoner.Ledger);
        _parameterTypes = reasoner.ParameterTypes;
    }

    private int[] ObjectBlocks()
    {
        var objects = new int[_scopes.Count];
        for (int block = 1; block < objects.Length; block++)
        {
            bool isObject = _scopes[block].Kind is ScopeKind.With or ScopeKind.Gui;
            int around = _scopeParents[block] < 0 ? 0 : _scopeParents[block];
            objects[block] = isObject ? block : objects[around];
        }

        return objects;
    }

    private void Freeze(MemberLedger ledger)
    {
        var members = new List<MemberInfo>(ledger.Entries.Count);
        var grouped = new Dictionary<MemberGroup, List<MemberInfo>>();
        foreach (MemberEntry entry in ledger.Entries)
        {
            var member = new MemberInfo(
                entry.Scope, entry.Name, entry.Dynamic, entry.Type, entry.Argument, entry.Values, entry.Owner, entry.Side, entry.Function);
            members.Add(member);
            if (!grouped.TryGetValue(entry.Group, out List<MemberInfo>? list))
            {
                grouped.Add(entry.Group, list = []);
            }

            list.Add(member);
        }

        _allMembers = members;
        _members = members.Where(member => member.Scope != NoScope).ToList().AsReadOnly();
        _memberSlots = ledger.Slots;
        _membersByGroup = grouped.ToDictionary(pair => pair.Key, pair => pair.Value.AsReadOnly());
    }

    // What names a space of members (see GroupFor); unused parts are -1 or empty.
    private readonly record struct MemberGroup(string Scope, int Function, string Owner, ScriptSide Side);

    // Where a token sits: the function body around it (-1 outside every body), the block whose object "this" names, and the side.
    private readonly record struct Spot(int Function, int ObjectBlock, ScriptSide Side);

    // A small set of lower-case words, looked up by length first.
    private sealed class FrozenWords(string[] words)
    {
        private readonly HashSet<string> _words = new(words, StringComparer.Ordinal);

        public bool Contains(string folded) => folded.Length is >= 4 and <= 13 && _words.Contains(folded);
    }

    // Throws when the build is cancelled, looking at the token only every 4096 beats.
    private sealed class Pulse(CancellationToken token)
    {
        private const int Mask = 4096 - 1;
        private int _beats;

        public void Beat()
        {
            _beats++;
            if ((_beats & Mask) == 0)
            {
                token.ThrowIfCancellationRequested();
            }
        }
    }
}
