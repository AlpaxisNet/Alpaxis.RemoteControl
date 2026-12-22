namespace RemoteControl.Scripting.Server;

/// <summary>
/// Which object a function, a variable or a member gives, where the help only says "object" or nothing: <c>level.players</c> is a
/// list of players, <c>putnpc2(...)</c> an NPC, <c>findimg(...).emitter</c> a particle emitter. The script model and the receiver
/// resolver both type by it, so that a value is the same thing directly and through a variable.
/// </summary>
/// <remarks>
/// A type is a word: <c>player</c>, <c>npc</c>, <c>weapon</c>, <c>level</c>, <c>showimg</c> or the name of a class (<c>TPlayer</c> for
/// the client's own player); a list of them ends with <c>[]</c>. An empty text means that nothing is known. Every name given to these functions is in lower case, but the
/// owner of <see cref="OfMember"/> may be a class name in any case.
/// </remarks>
internal static class ObjectTypes
{
    /// <summary>What ends the type of a list.</summary>
    public const string ListSuffix = "[]";

    /// <summary>What a global function returns.</summary>
    /// <param name="name">The function's name in lower case.</param>
    public static string OfFunction(string name) => name switch
    {
        "findplayer" or "findplayer2" or "findplayerbycommunityname" or "findplayerbyid" or "findnearestplayer" or "findrc" => "player",
        "findplayersbyguild" or "findnearestplayers" or "findareaplayers" => "player[]",
        "findnpc" or "findnpcbyid" or "findnpcbyname" or "putnpc2" => "npc",
        "findareanpcs" => "npc[]",
        "findweapon" => "weapon",
        "findlevel" => "level",
        "requesturl" or "requesthttp" or "requesturlasgamefile" or "gethttprequest" or "gethttprequestforurl" => "THTTPRequest",
        "gethttprequests" => "THTTPRequest[]",
        "requestcurl" => "TCURLRequest",
        "requestsql" or "requestsql2" => "TSQLRequest",
        _ when ShowImageCatalog.IsReturnedBy(name) => "showimg",
        _ => string.Empty,
    };

    /// <summary>What a global list variable holds.</summary>
    /// <param name="name">The variable's name in lower case.</param>
    public static string OfVariable(string name) => name switch
    {
        "allplayers" or "players" => "player[]",
        "npcs" => "npc[]",
        "weapons" => "weapon[]",
        _ => string.Empty,
    };

    /// <summary>What a member of an object gives.</summary>
    /// <param name="owner">The type of the object; <c>this</c> for the script's own.</param>
    /// <param name="name">The member's name in lower case.</param>
    /// <param name="call">Whether the member is called.</param>
    /// <param name="client">Whether the script runs on the client.</param>
    public static string OfMember(string owner, string name, bool call, bool client) => (owner, name, call) switch
    {
        ("player" or "npc", "level", false) => "level",
        ("player", "weapons", false) => "weapon[]",
        ("player", "findweapon", true) => "weapon",
        ("level", "players", false) => "player[]",
        ("level", "npcs", false) => "npc[]",
        ("level", "findareaplayers" or "findnearestplayers", true) => "player[]",
        ("level", "findareanpcs", true) => "npc[]",
        ("level", "putnpc2", true) => "npc",
        ("this" or "npc", _, true) when ShowImageCatalog.IsReturnedBy(name) => "showimg",
        ("showimg", _, _) => FromTable(ShowImageCatalog.Members, name, call),
        ("" or "this", _, _) => string.Empty,
        ("player" or "npc" or "level" or "weapon", _, _) => client ? FromTable(ClientCatalog.MembersOf(ClientClassOf(owner)), name, call) : string.Empty,
        _ => FromTable(MembersOfClass(owner, client), name, call),
    };

    /// <summary>The class of the client a type word names: <c>player</c> is <c>TServerPlayer</c>; a class name is given back.</summary>
    /// <param name="type">The type.</param>
    public static string ClientClassOf(string type) => type switch
    {
        "player" => "TServerPlayer",
        "npc" => "TServerNPC",
        "level" => "TServerLevel",
        "weapon" => "TServerWeapon",
        _ => type,
    };

    // The table of a class: the one of the script's side, else the other side's.
    private static IReadOnlyList<ServerMember> MembersOfClass(string type, bool client)
    {
        IReadOnlyList<ServerMember> own = client ? ClientCatalog.MembersOf(type) : ServerCatalog.MembersOf(type);
        return own.Count > 0 ? own : client ? ServerCatalog.MembersOf(type) : ClientCatalog.MembersOf(type);
    }

    /// <summary>The type of the elements of a list; empty for a type that is not a list.</summary>
    /// <param name="type">The type.</param>
    public static string ElementOf(string type) =>
        type.EndsWith(ListSuffix, StringComparison.Ordinal) ? type[..^ListSuffix.Length] : string.Empty;

    // The type a table gives a member, when it is that of an object with members (not "string" or "object").
    private static string FromTable(IReadOnlyList<ServerMember> members, string name, bool call)
    {
        foreach (ServerMember member in members)
        {
            if (member.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return (member.Kind == ServerMemberKind.Function) == call && IsObject(member.Returns) ? member.Returns : string.Empty;
            }
        }

        return string.Empty;
    }

    private static bool IsObject(string type) =>
        type is "player" or "npc" or "weapon" or "level" or ShowImageCatalog.TypeName or "GuiControlProfile"
        || type.EndsWith(ListSuffix, StringComparison.Ordinal)
        || ClientCatalog.Has(type)
        || (type is not ("" or "string" or "array") && ServerCatalog.MembersOf(type).Count > 0);
}
