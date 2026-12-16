using RemoteControl.Scripting.Semantics;

namespace RemoteControl.Scripting.Intelligence;

/// <summary>
/// Everything the editor's language features know at one moment: the model of the open script, the API definitions, where the
/// scripts of the server are found, and the names of the game (players, weapons, NPCs, levels). It is a snapshot: a new one is made
/// when any part changes.
/// </summary>
/// <param name="Model">The model of the open script.</param>
/// <param name="Api">The API definitions.</param>
/// <param name="Classes">Where the classes, weapons and NPCs of the server are found; <see cref="NoClassSource.Instance"/> without a session.</param>
/// <param name="Names">The names of the game; <see cref="NoGameNames.Instance"/> without a session.</param>
/// <param name="Usage">How often the user picked each completion, to order proposals that match equally well; null leaves the order by match and group.</param>
public sealed record IntelligenceContext(ScriptModel Model, ApiDefinitionSet Api, IClassSource Classes, IGameNames Names, CompletionUsage? Usage = null);

/// <summary>The names of the game the editor can offer: the players online and the weapons, NPCs and levels of the server.</summary>
/// <remarks>An implementation answers at once from what it holds and never throws; a list it does not know is empty.</remarks>
public interface IGameNames
{
    /// <summary>The players online.</summary>
    IReadOnlyList<OnlinePlayer> Players { get; }

    /// <summary>The names of the weapons.</summary>
    IReadOnlyList<string> Weapons { get; }

    /// <summary>The names of the database NPCs.</summary>
    IReadOnlyList<string> Npcs { get; }

    /// <summary>The names of the levels.</summary>
    IReadOnlyList<string> Levels { get; }
}

/// <summary>The names used without a session: every list is empty.</summary>
public sealed class NoGameNames : IGameNames
{
    private NoGameNames()
    {
    }

    /// <summary>The one instance.</summary>
    public static NoGameNames Instance { get; } = new();

    /// <summary>Always empty.</summary>
    public IReadOnlyList<OnlinePlayer> Players => [];

    /// <summary>Always empty.</summary>
    public IReadOnlyList<string> Weapons => [];

    /// <summary>Always empty.</summary>
    public IReadOnlyList<string> Npcs => [];

    /// <summary>Always empty.</summary>
    public IReadOnlyList<string> Levels => [];
}
