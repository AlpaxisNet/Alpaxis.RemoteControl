using RemoteControl.Protocol.Session;
using RemoteControl.Scripting;
using RemoteControl.Scripting.Intelligence;
using RemoteControl.Ui.Common;

namespace RemoteControl.Ui.Scripts.Intelligence;

/// <summary>
/// The names of the game the editor offers, read from the session's lists: the players online (channels left out), the weapons, the
/// database NPCs and the levels. Every list is read when asked and never throws (a failure gives an empty list).
/// </summary>
/// <remarks>
/// The session's lists change on the UI thread, so this object is read there only. For an analysis on another thread, take a
/// <see cref="Snapshot"/> on the UI thread first: it is a frozen copy.
/// </remarks>
internal sealed class SessionGameNames(Func<IRcSession> session) : IGameNames
{
    /// <inheritdoc />
    public IReadOnlyList<OnlinePlayer> Players =>
        Read(s => s.Players.Where(player => !player.IsChannel).Select(player => new OnlinePlayer(player.Account, player.Nickname, player.Community)).ToArray());

    /// <inheritdoc />
    public IReadOnlyList<string> Weapons => Read(s => s.Weapons.Select(weapon => weapon.Name).ToArray());

    /// <inheritdoc />
    public IReadOnlyList<string> Npcs => Read(s => s.Npcs.Select(npc => npc.Name).Where(name => name.Length > 0).ToArray());

    /// <inheritdoc />
    public IReadOnlyList<string> Levels => Read(s => s.Levels.Select(level => level.Name).ToArray());

    /// <summary>A frozen copy of every list, safe to read from any thread. Taken on the UI thread.</summary>
    /// <returns>The copy.</returns>
    public IGameNames Snapshot() => new FrozenGameNames(Players, Weapons, Npcs, Levels);

    private IReadOnlyList<T> Read<T>(Func<IRcSession, T[]> read)
    {
        try
        {
            return read(session());
        }
        catch (Exception exception)
        {
            UiSafe.Log.Warn("The names of the game could not be read.", exception);
            return [];
        }
    }

    private sealed record FrozenGameNames(IReadOnlyList<OnlinePlayer> Players, IReadOnlyList<string> Weapons, IReadOnlyList<string> Npcs, IReadOnlyList<string> Levels)
        : IGameNames;
}
