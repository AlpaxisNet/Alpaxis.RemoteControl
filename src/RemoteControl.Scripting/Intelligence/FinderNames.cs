namespace RemoteControl.Scripting.Intelligence;

/// <summary>Which list of the game a name written in a script comes from.</summary>
internal enum FinderList
{
    /// <summary>The players online: account, nick or community name.</summary>
    Players,

    /// <summary>The weapons of the server.</summary>
    Weapons,

    /// <summary>The database NPCs.</summary>
    Npcs,

    /// <summary>The levels.</summary>
    Levels,
}

/// <summary>
/// The functions whose first argument is a name of the game (a weapon, a player, an NPC or a level), and which list that name comes from.
/// The table follows the function inventory of the game server (<c>docs/SERVER-TABLES.md</c> lists the survey).
/// </summary>
internal static class FinderNames
{
    // The most names of one list a request looks at.
    public const int MaxNames = 50_000;

    // Function name (without case) -> the list of its first argument, and whether a call on an object (x.name("...")) means it too.
    // The finders are globals: "obj.findplayer(...)" is a function of another object. The three members of the player are the
    // exception: "player.addweapon(...)" is the function of the server whose global form acts on the player running the script.
    private static readonly Dictionary<string, (FinderList List, bool IsMember)> Table = new(StringComparer.OrdinalIgnoreCase)
    {
        ["findplayer"] = (FinderList.Players, false),
        ["findplayer2"] = (FinderList.Players, false),
        ["findplayerbycommunityname"] = (FinderList.Players, false),
        ["findweapon"] = (FinderList.Weapons, false),
        ["findweaponnpc"] = (FinderList.Weapons, false),
        ["addweapon"] = (FinderList.Weapons, true),
        ["removeweapon"] = (FinderList.Weapons, true),
        ["findnpc"] = (FinderList.Npcs, false),
        ["findnpcbyname"] = (FinderList.Npcs, false),
        ["findlevel"] = (FinderList.Levels, false),
        ["levelexists"] = (FinderList.Levels, false),
        ["savelevel"] = (FinderList.Levels, false),
        ["copylevel"] = (FinderList.Levels, false),
        ["setlevel2"] = (FinderList.Levels, true),
    };

    /// <summary>The names of the functions in the table, in no particular order.</summary>
    public static IEnumerable<string> Functions => Table.Keys;

    /// <summary>The list the first argument of a function comes from, or null when the function does not take such a name.</summary>
    /// <param name="functionName">The name of the function, in any case.</param>
    /// <param name="isMemberCall">Whether the call is on an object (<c>x.name(...)</c>) and not a plain call.</param>
    public static FinderList? ListFor(string functionName, bool isMemberCall) =>
        functionName is { Length: > 0 } && Table.TryGetValue(functionName, out (FinderList List, bool IsMember) entry) && (!isMemberCall || entry.IsMember)
            ? entry.List
            : null;

    /// <summary>The kind the items of a list show.</summary>
    public static string Label(FinderList list) => list switch
    {
        FinderList.Players => "Player",
        FinderList.Weapons => "Weapon",
        FinderList.Npcs => "NPC",
        _ => "Level",
    };

    /// <summary>The names a session holds for a list that is only names; nothing for the players, which have three names each.</summary>
    public static IReadOnlyList<string> NamesOf(FinderList list, IGameNames names) => list switch
    {
        FinderList.Weapons => names.Weapons ?? [],
        FinderList.Npcs => names.Npcs ?? [],
        FinderList.Levels => names.Levels ?? [],
        _ => [],
    };
}
