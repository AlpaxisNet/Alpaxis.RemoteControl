namespace RemoteControl.Scripting.Server;

/// <summary>What kind of member of the game server's script objects an entry is.</summary>
public enum ServerMemberKind
{
    /// <summary>A function that is called: <c>player.addweapon("Bow")</c>.</summary>
    Function,

    /// <summary>A property a script may read and write.</summary>
    Property,

    /// <summary>A property a script may only read.</summary>
    ReadOnlyProperty,

    /// <summary>A variable of the script object that is not an object property (for example <c>T\u0047raalVar.name</c>).</summary>
    Variable,

    /// <summary>An event the server raises, handled by a function of the same name (<c>onPlayerKilled</c>).</summary>
    Event,
}

/// <summary>One member of a script-visible object type of the game server, a global function or variable, or an event.</summary>
/// <param name="Receiver">The type the member belongs to (<c>TServerPlayer</c>, <c>T\u0047raalVar</c>, <c>string</c>, <c>array</c>); empty for a global or an event.</param>
/// <param name="Name">The member's name as the server's help spells it.</param>
/// <param name="Kind">What kind of member it is.</param>
/// <param name="Parameters">The parameters of a function or event, as the help names them; an optional one ends with <c>?</c>. Empty when there are none or the help names none.</param>
/// <param name="Returns">The type a function returns, or the type of a property or variable (<c>string</c>, <c>integer</c>, <c>object</c>...); empty when the help does not say.</param>
/// <param name="Help">A sentence about the member, from the server's help; may be empty.</param>
public sealed record ServerMember(
    string Receiver,
    string Name,
    ServerMemberKind Kind,
    IReadOnlyList<string> Parameters,
    string Returns,
    string Help);

/// <summary>
/// What the game server really has: the members of its script objects, its global functions and variables and its events, taken from the
/// server's own inventory (<c>server/docs/gs2-serverside-objects.md</c> and <c>gs2-serverside.md</c> of Alpaxis.Suite) by
/// <c>tools/ExtractServerTables</c>. Only what the server implements is listed. The data is in <c>ServerCatalog.Data.g.cs</c>.
/// </summary>
public static partial class ServerCatalog
{
    private static readonly Lazy<Index> Built = new(() => Index.Build(CreateData().Concat(AlpaxisData()).Concat(SocketData()).Concat(RequestData()).ToArray()));

    /// <summary>All globals: every member whose <see cref="ServerMember.Receiver"/> is empty, events included.</summary>
    public static IReadOnlyList<ServerMember> Globals => Built.Value.Globals;

    /// <summary>The events the server raises (members of kind <see cref="ServerMemberKind.Event"/>).</summary>
    public static IReadOnlyList<ServerMember> Events => Built.Value.Events;

    /// <summary>The names of the types that have members, in the order the inventory lists them.</summary>
    public static IReadOnlyList<string> Receivers => Built.Value.Receivers;

    /// <summary>The members of a type, found case-insensitively (<c>TServerPlayer</c>, <c>TServerNPC</c>, <c>TServerLevel</c>, <c>T\u0047raalVar</c>, <c>string</c>, <c>array</c>); an empty receiver gives the globals.</summary>
    /// <param name="receiver">The type's name; null or an unknown name gives an empty list.</param>
    public static IReadOnlyList<ServerMember> MembersOf(string receiver)
        => receiver is not null && Built.Value.ByReceiver.TryGetValue(receiver, out var list) ? list : [];

    private static ServerMember M(string receiver, string name, ServerMemberKind kind, string returns, string help, params string[] parameters)
        => new(receiver, name, kind, parameters, returns, help);

    private sealed class Index
    {
        public required IReadOnlyList<ServerMember> Globals { get; init; }

        public required IReadOnlyList<ServerMember> Events { get; init; }

        public required IReadOnlyList<string> Receivers { get; init; }

        public required Dictionary<string, IReadOnlyList<ServerMember>> ByReceiver { get; init; }

        public static Index Build(IEnumerable<ServerMember> data)
        {
            var groups = new Dictionary<string, List<ServerMember>>(StringComparer.OrdinalIgnoreCase);
            var receivers = new List<string>();
            var events = new List<ServerMember>();
            foreach (var member in data)
            {
                if (!groups.TryGetValue(member.Receiver, out var list))
                {
                    groups[member.Receiver] = list = [];
                    if (member.Receiver.Length > 0)
                    {
                        receivers.Add(member.Receiver);
                    }
                }

                list.Add(member);
                if (member.Kind == ServerMemberKind.Event)
                {
                    events.Add(member);
                }
            }

            var byReceiver = new Dictionary<string, IReadOnlyList<ServerMember>>(StringComparer.OrdinalIgnoreCase);
            foreach (var (receiver, list) in groups)
            {
                byReceiver[receiver] = list;
            }

            return new Index
            {
                Globals = byReceiver.TryGetValue("", out var globals) ? globals : [],
                Events = events,
                Receivers = receivers,
                ByReceiver = byReceiver,
            };
        }
    }
}
