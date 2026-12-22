namespace RemoteControl.Scripting.Server;

/// <summary>
/// The members of the client's objects: the players, NPCs, weapons and the level with what is in it, the Gui controls and what they
/// return (the rows of a list, the nodes of a tree, an animation), sockets, web requests, drawing panels, tile maps and particle emitters, as the Alpaxis client registers them. Names compare without case. The data is in
/// <c>ClientCatalog.Data.cs</c>; the members of <c>GuiControlProfile</c> are in <see cref="GuiCatalog"/> and those of a show image in
/// <see cref="ShowImageCatalog"/>.
/// </summary>
public static partial class ClientCatalog
{
    private const string ControlType = "GuiControl";

    /// <summary>The class of the player of this client: what <c>player</c> is. The other players are <c>TServerPlayer</c>.</summary>
    internal const string OwnPlayerType = "TPlayer";

    // The most classes one lookup goes through: a chain of parents and the objects joined to them.
    private const int MaxClasses = 16;

    private static readonly Lazy<Dictionary<string, ClientClass>> Classes =
        new(() => Data().ToDictionary(entry => entry.Name, StringComparer.OrdinalIgnoreCase));

    /// <summary>Whether the table has a class.</summary>
    /// <param name="typeName">The name of the class; null or empty gives false.</param>
    public static bool Has(string typeName) => !string.IsNullOrEmpty(typeName) && Classes.Value.ContainsKey(typeName);

    /// <summary>Whether a class of the table is a Gui control: <c>GuiControl</c> or one derived from it.</summary>
    /// <param name="typeName">The name of the class; null or empty gives false.</param>
    public static bool IsControl(string typeName)
    {
        for (int step = 0; step < MaxClasses && !string.IsNullOrEmpty(typeName); step++)
        {
            if (typeName.Equals(ControlType, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            typeName = Classes.Value.TryGetValue(typeName, out ClientClass? entry) ? entry.Parent : string.Empty;
        }

        return false;
    }

    /// <summary>
    /// The members of a class: its own, those of the object it answers for (a tree view has the functions of its root node, a
    /// popup menu those of its list) and those of the classes it derives from, each name once, the nearest first.
    /// </summary>
    /// <param name="typeName">The name of the class; an unknown one gives an empty list.</param>
    public static IReadOnlyList<ServerMember> MembersOf(string typeName)
    {
        if (!Has(typeName))
        {
            return [];
        }

        var members = new List<ServerMember>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Collect(typeName, members, names, visited);
        return members;
    }

    private static void Collect(string typeName, List<ServerMember> members, HashSet<string> names, HashSet<string> visited)
    {
        if (string.IsNullOrEmpty(typeName) || visited.Count >= MaxClasses || !visited.Add(typeName))
        {
            return;
        }

        if (typeName.Equals(ShowImageCatalog.TypeName, StringComparison.OrdinalIgnoreCase))
        {
            Add(ShowImageCatalog.Members, members, names);
            return;
        }

        if (Classes.Value.TryGetValue(typeName, out ClientClass? entry))
        {
            Add(entry.Members, members, names);
            Collect(entry.Joined, members, names, visited);
            Collect(entry.Parent, members, names, visited);
        }
    }

    private static void Add(IReadOnlyList<ServerMember> from, List<ServerMember> members, HashSet<string> names)
    {
        foreach (ServerMember member in from)
        {
            if (names.Add(member.Name))
            {
                members.Add(member);
            }
        }
    }

    private static ServerMember P(string name, string type, string help = "") => new(string.Empty, name, ServerMemberKind.Property, [], type, help);

    private static ServerMember R(string name, string type, string help = "") => new(string.Empty, name, ServerMemberKind.ReadOnlyProperty, [], type, help);

    private static ServerMember F(string name, string returns = "", string help = "", params string[] parameters) =>
        new(string.Empty, name, ServerMemberKind.Function, parameters, returns, help);

    // A class: its name, the class it derives from and the class of the object joined to it (both empty when there is none), and
    // its own members, which are given the name of the class as their receiver.
    private sealed class ClientClass(string name, string parent, string joined, ServerMember[] members)
    {
        public string Name { get; } = name;

        public string Parent { get; } = parent;

        public string Joined { get; } = joined;

        public IReadOnlyList<ServerMember> Members { get; } = Array.ConvertAll(members, member => member with { Receiver = name });
    }
}
