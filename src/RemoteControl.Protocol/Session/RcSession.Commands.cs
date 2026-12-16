using System.Globalization;
using RemoteControl.Protocol.Net;
using RemoteControl.Protocol.Text;
using RemoteControl.Protocol.Wire;

namespace RemoteControl.Protocol.Session;

public sealed partial class RcSession
{
    /// <summary>A text for a field that ends at the packet's newline: line breaks would end the packet early, so they become spaces.</summary>
    internal static string OneLine(string? text) =>
        (text ?? string.Empty).Replace("\r\n", " ", StringComparison.Ordinal).Replace('\n', ' ').Replace('\r', ' ');

    private static string Tokenized(params string[] lines) => CommaText.Tokenize(string.Join('\n', lines));

    private static void WriteNpcId(PacketWriter writer, int id) =>
        writer.WriteByte(unchecked((byte)(((id >> 14) & 0xFF) + 32))).WriteByte((byte)(((id >> 7) & 0x7F) + 32)).WriteByte((byte)((id & 0x7F) + 32));

    /// <summary>
    /// Writes a class script or NPC flags, the last field of their packet (<see cref="LineListText"/>): one GString per line while every
    /// line fits in one (at most 223 bytes), as every Alpaxis server reads them; a list with a longer line, or every list with
    /// <see cref="NcLineListFormat.CommaText"/>, as comma text that the server cannot take for GStrings.
    /// </summary>
    private void WriteLineList(PacketWriter writer, string? text)
    {
        string cleaned = (text ?? string.Empty).Replace("\r", string.Empty, StringComparison.Ordinal);
        List<string> lines = SplitParts(cleaned);
        if (_options.NcLineListFormat == NcLineListFormat.CommaText || lines.Any(line => RcText.ByteCount(line) > GEncoding.MaxGStringLength))
        {
            writer.WriteText(LineListText.CommaText(cleaned));
            return;
        }

        foreach (string line in lines) writer.WriteGString(line);
    }

    private Task<bool> SendListerTextNow(string command, string? value, ClientPacketId packet)
    {
        string text = value is { Length: > 0 } ? Tokenized("\u0047raalEngine", "lister", command, value) : Tokenized("\u0047raalEngine", "lister", command);
        return SendRcNow(packet, writer => writer.WriteText(text));
    }

    /// <summary>
    /// Opens the server's "client RC" once per connection: the <c>clientrc</c> request (<c>requesttext("clientrc", 1)</c>) the in-game RC
    /// sends. An Alpaxis game server from before 2026-11-19 answers the texts of the ban window and of the player menu
    /// (<c>getban</c>, <c>getbanbyid</c>, <c>setban</c>, <c>getbanhistory</c>, <c>getstaffactivity</c>, <c>bantypes</c>) only on a
    /// connection that opened it, and drops them without a word otherwise, which left Ban History, Staff Activity and Edit Access
    /// doing nothing; it checks the same staff list, address and rights as the RC login, and tells the other staff "New RC: … (in the
    /// client)", which is why this is sent right before the first of those texts and not at login. A newer Alpaxis server answers
    /// the texts to an RC program whose login is complete in any case and announces nothing, so there the request only costs its
    /// answer; it is kept for the servers that were not updated. A server without the request ignores it. On the context.
    /// </summary>
    /// <returns>Whether it was sent (true when it was sent before).</returns>
    private Task<bool> OpenClientRcNow()
    {
        if (_clientRcRequested) return Task.FromResult(true);
        _clientRcRequested = true;
        return SendRcNow(ClientPacketId.RequestText, writer => writer.WriteText(Tokenized("\u0047raalEngine", "clientrc", "1")));
    }

    /// <summary>Sends a ban text after <see cref="OpenClientRcNow"/>, both queued in order. On the context.</summary>
    private async Task<bool> SendBanTextNow(Func<Task<bool>> send)
    {
        Task<bool> open = OpenClientRcNow();
        Task<bool> sent = send();
        return await open.ConfigureAwait(false) & await sent.ConfigureAwait(false);
    }

    private Task<bool> SendWithPending<T>(PendingRequests<T> pending, T item, Func<Task<bool>> send) => Run(async () =>
    {
        object entry = pending.Add(item);
        bool sent = await send().ConfigureAwait(false);
        // A request that did not go out gets no answer: left waiting, it would be given the answer of the next one.
        if (!sent) await OnContextAsync(() => pending.Remove(entry)).ConfigureAwait(false);
        return sent;
    }, false);

    // ---- Chat and messages -------------------------------------------------------------------------------------------------

    /// <inheritdoc />
    public Task<bool> SendRcChatAsync(string text, bool alsoOnNc = false) => Run(async () =>
    {
        List<string> lines = SplitParts((text ?? string.Empty).Replace("\r", string.Empty, StringComparison.Ordinal));
        if (lines.Count == 0) lines.Add(string.Empty);
        var packets = lines.Select(line => Frames.Packet((int)ClientPacketId.RcChat, RcText.GetBytes(line))).ToArray();
        Task<bool> rc = SendRcNow(packets);
        Task<bool> nc = alsoOnNc && _ncAuthenticated ? SendNcLinesNow(lines) : Task.FromResult(true);
        return await rc.ConfigureAwait(false) & await nc.ConfigureAwait(false);
    }, false);

    private Task<bool> SendNcLinesNow(List<string> lines)
    {
        var connection = _nc;
        if (connection is null || !_ncAuthenticated) return FalseTask;
        return Complete(connection.SendAsync(lines.Select(line => Frames.Packet((int)ClientPacketId.RcChat, RcText.GetBytes(line))).ToArray()));
    }

    /// <inheritdoc />
    public Task<bool> SendNcChatAsync(string text) => Run(() =>
    {
        List<string> lines = SplitParts((text ?? string.Empty).Replace("\r", string.Empty, StringComparison.Ordinal));
        if (lines.Count == 0) lines.Add(string.Empty);
        return SendNcLinesNow(lines);
    }, false);

    /// <inheritdoc />
    public Task<bool> SendToAllAsync(string message) => SendRc(ClientPacketId.ToAll, writer => writer.WriteGString(OneLine(message)));

    /// <inheritdoc />
    public Task<bool> SendPrivateMessageAsync(int playerId, string message) =>
        SendRc(ClientPacketId.PrivateMessage, writer => writer.WriteGShort(1).WriteGShort(playerId).WriteText(CommaText.Tokenize(message)));

    /// <inheritdoc />
    public Task<bool> SendMassPrivateMessageAsync(IReadOnlyList<int> playerIds, string message) => SendRc(ClientPacketId.PrivateMessage, writer =>
    {
        if (playerIds is null || playerIds.Count == 0) throw new PacketTooLongException("A mass message needs at least one recipient.");
        if (playerIds.Count > GEncoding.MaxGShort) throw new PacketTooLongException($"A mass message can go to at most {GEncoding.MaxGShort} players.");
        writer.WriteGShort(playerIds.Count);
        foreach (int id in playerIds) writer.WriteGShort(id);
        writer.WriteText(CommaText.Tokenize(message));
    });

    private static string AdminText(string? message) =>
        (message ?? string.Empty).Replace("\r", string.Empty, StringComparison.Ordinal).Replace('\n', '§');

    /// <inheritdoc />
    public Task<bool> SendAdminMessageAsync(int playerId, string message) =>
        SendRc(ClientPacketId.PrivateAdminMessage, writer => writer.WriteGShort(playerId).WriteText(AdminText(message)));

    /// <inheritdoc />
    public Task<bool> SendAdminMessageToAllAsync(string message) => SendRc(ClientPacketId.AdminMessage, writer => writer.WriteText(AdminText(message)));

    /// <inheritdoc />
    public Task<bool> SetNicknameAsync(string nickname) =>
        SendRc(ClientPacketId.PlayerProps, writer => writer.WriteGByte((int)PlayerPropertyId.Nickname).WriteGString(OneLine(nickname)));

    // ---- Players -----------------------------------------------------------------------------------------------------------

    /// <inheritdoc />
    public Task<bool> WarpPlayerAsync(int playerId, string level, double x, double y) => SendRc(ClientPacketId.WarpPlayer, writer =>
        writer.WriteGShort(playerId).WriteGByte((int)Math.Floor(x * 2)).WriteGByte((int)Math.Floor(y * 2)).WriteText(OneLine(level)));

    /// <inheritdoc />
    public Task<bool> DisconnectPlayerAsync(int playerId, string reason) =>
        SendRc(ClientPacketId.DisconnectPlayer, writer => writer.WriteGShort(playerId).WriteText(OneLine(reason)));

    /// <inheritdoc />
    public Task<bool> RequestPlayerRightsAsync(string account) => SendRc(ClientPacketId.PlayerRightsGet, writer => writer.WriteGString(account));

    /// <inheritdoc />
    public Task<bool> SetPlayerRightsAsync(string account, PlayerRights rights) => SendRc(ClientPacketId.PlayerRightsSet, writer =>
        writer.WriteGString(account).WriteGInt5((uint)rights.Rights).WriteGString(rights.IpRange).WriteGShortString(CommaText.Tokenize(rights.Folders)));

    /// <inheritdoc />
    public Task<bool> RequestPlayerAttributesAsync(string account) => Run(async () =>
    {
        await RequestWholePlayerFlagsNow(account).ConfigureAwait(false);
        return await SendRcNow(ClientPacketId.PlayerPropsGetByAccount, writer => writer.WriteGString(account).WriteGByte(0)).ConfigureAwait(false);
    }, false);

    /// <inheritdoc />
    public Task<bool> RequestPlayerAttributesAsync(int playerId) => Run(async () =>
    {
        if (_players.FirstOrDefault(player => player.Id == playerId) is { } known) await RequestWholePlayerFlagsNow(known.Account).ConfigureAwait(false);
        return await SendRcNow(ClientPacketId.PlayerPropsGetById, writer => writer.WriteGShort(Math.Min(playerId, GEncoding.MaxGShort))).ConfigureAwait(false);
    }, false);

    /// <inheritdoc />
    public Task<bool> SetPlayerAttributesAsync(string account, PlayerAttributes attributes) => Run(async () =>
    {
        if (!_clientRcOpen)
            return await SendRcNow(ClientPacketId.PlayerPropsSetByAccount, writer => writer.WriteBytes(attributes.EncodeForUpload(account))).ConfigureAwait(false);

        // The attributes packet gives each flag one length byte: long flags go in it cut (the server keeps a flag whose cut comes back
        // unchanged), and the client RC's text right behind it sets every flag whole.
        bool set = await SendRcNow(ClientPacketId.PlayerPropsSetByAccount, writer => writer.WriteBytes(attributes.EncodeForUpload(account, cutLongFlags: true))).ConfigureAwait(false);
        bool flags = set && await SendRcNow(ClientPacketId.SendText, writer => writer.WriteText(Tokenized(["\u0047raalEngine", "playerflags", account, .. attributes.Flags]))).ConfigureAwait(false);
        return set && flags;
    }, false);

    /// <summary>
    /// Asks for a player's whole flags right before the attributes packet that gives them cut: the client RC's <c>playerflags</c>
    /// text (the client RC is opened first, once per connection). A server that answers it sends the text first, and
    /// <see cref="HandlePlayerAttributes"/> takes the flags from it; one that does not leaves the attributes as they come. On the
    /// context.
    /// </summary>
    private async Task RequestWholePlayerFlagsNow(string account)
    {
        if (account.Length == 0) return;
        await OpenClientRcNow().ConfigureAwait(false);
        await SendRcNow(ClientPacketId.RequestText, writer => writer.WriteText(Tokenized("\u0047raalEngine", "playerflags", account))).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<bool> ResetPlayerAsync(string account) => SendRc(ClientPacketId.PlayerPropsReset, writer => writer.WriteText(OneLine(account)));

    /// <inheritdoc />
    public Task<bool> RequestAccountAsync(string account) => SendRc(ClientPacketId.AccountGet, writer => writer.WriteText(OneLine(account)));

    private Task<bool> SendAccount(ClientPacketId packet, string? account, AccountData data) => SendRc(packet, writer =>
    {
        string name = data.Account.Length > 0 ? data.Account : account ?? string.Empty;
        if (name.Length == 0) throw new PacketTooLongException("The account has no name.");
        int adminLevel = Math.Clamp(data.AdminLevel, 0, GEncoding.MaxGStringLength);
        string banReason = CommaText.Tokenize(data.BanReason);
        if (RcText.ByteCount(banReason) > GEncoding.MaxGStringLength)
            throw new PacketTooLongException("The ban reason is longer than the 223 bytes the server's field carries.");
        writer.WriteGString(name).WriteGString(data.Password).WriteGString(data.Email).WriteGByte(data.Banned ? 1 : 0).WriteGByte(data.Guest ? 1 : 0)
            .WriteGByte(adminLevel).WriteGString(data.AdminWorlds.Length == 0 ? "all" : data.AdminWorlds).WriteGString(banReason);
    });

    /// <inheritdoc />
    public Task<bool> SetAccountAsync(string account, AccountData data) => SendAccount(ClientPacketId.AccountSet, account, data);

    /// <inheritdoc />
    public Task<bool> AddAccountAsync(AccountData data) => SendAccount(ClientPacketId.AccountAdd, null, data);

    /// <inheritdoc />
    public Task<bool> RequestAccountListAsync(string accountFilter, string conditions) => SendRc(ClientPacketId.AccountListGet, writer =>
        writer.WriteGString(TextHelpers.Trim(accountFilter)).WriteGString(TextHelpers.Trim(conditions)));

    /// <inheritdoc />
    public Task<bool> RequestPlayerCommentsAsync(string account) => SendRc(ClientPacketId.PlayerCommentsGet, writer => writer.WriteGString(account));

    /// <inheritdoc />
    public Task<bool> SetPlayerCommentsAsync(string account, string comments) =>
        SendRc(ClientPacketId.PlayerCommentsSet, writer => writer.WriteGString(account).WriteText(CommaText.Tokenize(comments)));

    /// <inheritdoc />
    public Task<bool> RequestProfileAsync(string account) => SendRc(ClientPacketId.ProfileGet, writer => writer.WriteText(OneLine(account)));

    /// <inheritdoc />
    public Task<bool> SetProfileAsync(string account, IReadOnlyList<string> fields) => SendRc(ClientPacketId.ProfileSet, writer =>
    {
        writer.WriteGString(account);
        for (int index = 0; index < 10; index++) writer.WriteGString(OneLine(fields is not null && index < fields.Count ? fields[index] : string.Empty));
    });

    // ---- Bans --------------------------------------------------------------------------------------------------------------

    /// <inheritdoc />
    public Task<bool> RequestPlayerBanAsync(string account, int playerId = -1) =>
        UseNewBanProtocol ? RequestNewPlayerBanAsync(account, playerId) : RequestLegacyPlayerBanAsync(account);

    /// <inheritdoc />
    public Task<bool> RequestNewPlayerBanAsync(string account, int playerId = -1) =>
        SendWithPending(_pendingBanAccounts, account ?? string.Empty, () => SendBanTextNow(() => playerId >= 0
            ? SendListerTextNow("getbanbyid", playerId.ToString(CultureInfo.InvariantCulture), ClientPacketId.SendText)
            : SendListerTextNow("getban", account, ClientPacketId.SendText)));

    /// <inheritdoc />
    public Task<bool> RequestLegacyPlayerBanAsync(string account) =>
        SendWithPending(_pendingBanAccounts, account ?? string.Empty, () => SendRcNow(ClientPacketId.PlayerBanGet, writer => writer.WriteGString(account)));

    /// <inheritdoc />
    public Task<bool> RequestPlayerBanByAccountAsync(string account) => RequestNewPlayerBanAsync(account, -1);

    /// <inheritdoc />
    public Task<bool> RequestBanTypesAsync() => Run(() => SendBanTextNow(() => SendListerTextNow("bantypes", null, ClientPacketId.RequestText)), false);

    /// <summary>Sends <c>\u0047raalEngine,getmyrights,""</c> as a <c>sendtext</c> (the server reads it only there). On the context.</summary>
    private Task<bool> SendMyRightsRequestNow() =>
        SendRcNow(ClientPacketId.SendText, writer => writer.WriteText(Tokenized("\u0047raalEngine", "getmyrights", string.Empty)));

    /// <inheritdoc />
    public Task<bool> RequestMyRightsAsync() => Run(SendMyRightsRequestNow, false);

    /// <inheritdoc />
    public Task<bool> RequestMissingFilesAsync() => Run(() =>
    {
        ResetMissingFiles();
        return SendRcNow(ClientPacketId.RequestText, writer => writer.WriteText(Tokenized("\u0047raalEngine", "missingfiles")));
    }, false);

    /// <inheritdoc />
    public Task<bool> RequestBanHistoryAsync(string account) => Run(() => SendBanTextNow(() => SendListerTextNow("getbanhistory", account, ClientPacketId.SendText)), false);

    /// <inheritdoc />
    public Task<bool> RequestStaffActivityAsync(string account) => Run(() => SendBanTextNow(() => SendListerTextNow("getstaffactivity", account, ClientPacketId.SendText)), false);

    /// <inheritdoc />
    public Task<bool> SetBanAsync(string target, string world, bool banned, string banType, string releaseTime, string reason) =>
        Run(() => SendBanTextNow(() => SendRcNow(ClientPacketId.SendText, writer => writer.WriteText(CommaText.Tokenize(BanText.SetBanFields(target, world, banned, banType, releaseTime, reason))))), false);

    /// <inheritdoc />
    public Task<bool> SetLegacyPlayerBanAsync(string account, bool banned, string reason) => SendRc(ClientPacketId.PlayerBanSet, writer =>
    {
        string text = CommaText.Tokenize(reason);
        if (RcText.ByteCount(text) > GEncoding.MaxGShort) throw new PacketTooLongException("The ban reason is too long.");
        writer.WriteGString(account).WriteGByte(banned ? 1 : 0).WriteText(text);
    });

    // ---- Server settings ---------------------------------------------------------------------------------------------------

    /// <inheritdoc />
    public Task<bool> RequestServerOptionsAsync() => SendRc(ClientPacketId.ServerOptionsGet);

    /// <inheritdoc />
    public Task<bool> UploadServerOptionsAsync(string content) => SendRc(ClientPacketId.ServerOptionsSet, writer => writer.WriteText(CommaText.Tokenize(content)));

    /// <inheritdoc />
    /// <remarks>
    /// The classic list gives each flag one length byte, so a flag of more than 223 bytes comes cut. The whole flags are asked for
    /// first, with the client RC's <c>serverflags</c> text (the client RC is opened first, once per connection): a server that answers
    /// it sends the whole text first, which is raised, and the cut list behind it is dropped; one that does not sends only the list.
    /// </remarks>
    public Task<bool> RequestServerFlagsAsync() => Run(async () =>
    {
        await OpenClientRcNow().ConfigureAwait(false);
        await SendRcNow(ClientPacketId.RequestText, writer => writer.WriteText(Tokenized("\u0047raalEngine", "serverflags", "1"))).ConfigureAwait(false);
        return await SendRcNow(ClientPacketId.ServerFlagsGet).ConfigureAwait(false);
    }, false);

    /// <inheritdoc />
    /// <remarks>Through the client RC's <c>serverflags</c> text when the server opened it (flags of any length), else the classic list.</remarks>
    public Task<bool> UploadServerFlagsAsync(string content)
    {
        List<string> flags = SplitParts((content ?? string.Empty).Replace("\r", string.Empty, StringComparison.Ordinal))
            .Where(line => line.Trim().Length > 0).ToList();
        return Run(() =>
        {
            if (_clientRcOpen) return SendRcNow(ClientPacketId.SendText, writer => writer.WriteText(Tokenized(["\u0047raalEngine", "serverflags", "1", .. flags])));
            return SendRcNow(ClientPacketId.ServerFlagsSet, writer =>
            {
                if (flags.Count > GEncoding.MaxGShort) throw new PacketTooLongException("Too many server flags.");
                writer.WriteGShort(flags.Count);
                foreach (string flag in flags) writer.WriteGString(flag);
            });
        }, false);
    }

    /// <inheritdoc />
    public Task<bool> RequestFolderConfigAsync() => SendRc(ClientPacketId.FolderConfigGet);

    /// <inheritdoc />
    public Task<bool> UploadFolderConfigAsync(string content) => SendRc(ClientPacketId.FolderConfigSet, writer => writer.WriteText(CommaText.Tokenize(content)));

    /// <inheritdoc />
    public Task<bool> UpdateLevelAsync(string level) => UpdateLevelsAsync(new[] { level });

    /// <inheritdoc />
    public Task<bool> UpdateLevelsAsync(IReadOnlyList<string> levels) => SendRc(ClientPacketId.UpdateLevels, writer =>
    {
        if (levels.Count > GEncoding.MaxGShort) throw new PacketTooLongException("Too many levels.");
        writer.WriteGShort(levels.Count);
        foreach (string level in levels) writer.WriteGString(level ?? string.Empty);
    });

    /// <inheritdoc />
    public Task<bool> UploadLevelAsync(string levelPath, ReadOnlyMemory<byte> content) => _browser.UploadAsync(levelPath, content);

    /// <inheritdoc />
    public Task<byte[]?> DownloadLevelAsync(string levelPath, CancellationToken cancellationToken = default) => _browser.DownloadAsync(levelPath, cancellationToken);

    // ---- PM servers, IRC, server list --------------------------------------------------------------------------------------

    /// <inheritdoc />
    public Task<bool> RequestServerListAsync() =>
        SendRc(ClientPacketId.RequestText, writer => writer.WriteText(Tokenized("\u0047raalEngine", "lister", "simplelist")));

    /// <inheritdoc />
    public Task<bool> RequestPmServerListAsync() =>
        SendRc(ClientPacketId.RequestText, writer => writer.WriteText(CommaText.Tokenize("\u0047raalEngine\npmservers\nall\n")));

    /// <inheritdoc />
    public Task<bool> RequestPmGuildListAsync() =>
        SendRc(ClientPacketId.RequestText, writer => writer.WriteText(CommaText.Tokenize("\u0047raalEngine\npmguilds\n\n")));

    /// <inheritdoc />
    public Task<bool> RequestPmServerPlayersAsync(string server) =>
        SendRc(ClientPacketId.RequestText, writer => writer.WriteText(CommaText.Tokenize("\u0047raalEngine\npmserverplayers\n" + OneLine(server) + "\n")));

    /// <inheritdoc />
    public Task<bool> UnmapPmServerAsync(string server) =>
        SendRc(ClientPacketId.RequestText, writer => writer.WriteText(CommaText.Tokenize("\u0047raalEngine\npmunmapserver\n" + OneLine(server) + "\n")));

    /// <inheritdoc />
    public Task<bool> SendIrcTextAsync(string command, params string[] parameters) => SendRc(ClientPacketId.SendText, writer =>
    {
        var lines = new List<string> { "\u0047raalEngine", "irc", OneLine(command) };
        if (parameters is not null) lines.AddRange(parameters.Take(3).Select(OneLine));
        writer.WriteText(CommaText.Tokenize(string.Join('\n', lines)));
    });

    /// <inheritdoc />
    public Task<bool> IrcLoginAsync() => SendIrcTextAsync("login", "-");

    /// <inheritdoc />
    public Task<bool> IrcJoinAsync(string channel) => SendIrcTextAsync("join", channel);

    /// <inheritdoc />
    public Task<bool> IrcPartAsync(string channel) => SendIrcTextAsync("part", channel);

    // ---- NC ----------------------------------------------------------------------------------------------------------------

    /// <inheritdoc />
    public Task<bool> RequestWeaponListAsync() => SendNc(ClientPacketId.NcWeaponListGet);

    /// <inheritdoc />
    public Task<bool> RequestWeaponScriptAsync(string name) => SendNc(ClientPacketId.NcWeaponGet, writer => writer.WriteText(OneLine(name)));

    /// <inheritdoc />
    public Task<bool> AddWeaponAsync(string name, string image, string script) => SendNc(ClientPacketId.NcWeaponAdd, writer =>
        writer.WriteGString(name).WriteGString(image).WriteText(AdminText(script)));

    /// <inheritdoc />
    public Task<bool> UpdateWeaponAsync(string name, string image, string script) => AddWeaponAsync(name, image, script);

    /// <inheritdoc />
    public Task<bool> DeleteWeaponAsync(string name) => SendNc(ClientPacketId.NcWeaponDelete, writer => writer.WriteText(OneLine(name)));

    /// <inheritdoc />
    public Task<bool> RequestClassScriptAsync(string name) => SendNc(ClientPacketId.NcClassEdit, writer => writer.WriteText(OneLine(name)));

    /// <inheritdoc />
    public Task<bool> AddClassAsync(string name, string script) => SendNc(ClientPacketId.NcClassAdd, writer =>
    {
        writer.WriteGString(name);
        WriteLineList(writer, script);
    });

    /// <inheritdoc />
    public Task<bool> UpdateClassAsync(string name, string script) => AddClassAsync(name, script);

    /// <inheritdoc />
    public Task<bool> DeleteClassAsync(string name) => SendNc(ClientPacketId.NcClassDelete, writer => writer.WriteText(OneLine(name)));

    /// <inheritdoc />
    public Task<bool> RequestNpcScriptAsync(int npcId) => SendNc(ClientPacketId.NcNpcScriptGet, writer => WriteNpcId(writer, npcId));

    /// <inheritdoc />
    public Task<bool> UpdateNpcScriptAsync(int npcId, string script) =>
        SendNc(ClientPacketId.NcNpcScriptSet, writer => writer.WriteGInt3(npcId).WriteText(CommaText.Tokenize(script)));

    /// <inheritdoc />
    public Task<bool> RequestNpcAttributesAsync(int npcId) =>
        SendWithPending(_pendingNpcAttributes, npcId, () => SendNcNow(ClientPacketId.NcNpcGet, writer => WriteNpcId(writer, npcId)));

    /// <inheritdoc />
    public Task<bool> RequestNpcFlagsAsync(int npcId) => SendNc(ClientPacketId.NcNpcFlagsGet, writer => WriteNpcId(writer, npcId));

    /// <inheritdoc />
    public Task<bool> SetNpcFlagsAsync(int npcId, string flags) => SendNc(ClientPacketId.NcNpcFlagsSet, writer =>
    {
        WriteNpcId(writer, npcId);
        WriteLineList(writer, flags);
    });

    /// <inheritdoc />
    public Task<bool> ResetNpcAsync(int npcId) => SendNc(ClientPacketId.NcNpcReset, writer => WriteNpcId(writer, npcId));

    /// <inheritdoc />
    public Task<bool> WarpNpcAsync(int npcId, double x, double y, string level) => SendNc(ClientPacketId.NcNpcWarp, writer =>
    {
        WriteNpcId(writer, npcId);
        writer.WriteGByte((int)Math.Floor(x * 2)).WriteGByte((int)Math.Floor(y * 2)).WriteText(OneLine(level));
    });

    /// <inheritdoc />
    public Task<bool> DeleteNpcAsync(int npcId) => SendNc(ClientPacketId.NcNpcDelete, writer => writer.WriteGInt3(npcId));

    /// <inheritdoc />
    public Task<bool> CreateNpcAsync(string name, int npcId, string type, string scripter, string level, string x, string y) =>
        SendNc(ClientPacketId.NcNpcAdd, writer => writer.WriteText(Tokenized(OneLine(name), npcId.ToString(CultureInfo.InvariantCulture), OneLine(type),
            OneLine(scripter), OneLine(level), OneLine(x), OneLine(y))));

    /// <inheritdoc />
    public Task<bool> RequestLocalNpcsAsync(string level) =>
        SendWithPending(_pendingLocalNpcs, level ?? string.Empty, () => SendNcNow(ClientPacketId.NcLocalNpcsGet, writer => writer.WriteText(OneLine(level))));

    /// <inheritdoc />
    public Task<bool> RequestLevelListAsync() => Run(() =>
    {
        _levelListRequests++;
        return SendNcNow(ClientPacketId.NcLevelListGet);
    }, false);

    // ---- Raw ---------------------------------------------------------------------------------------------------------------

    /// <inheritdoc />
    public Task<bool> SendRawPacketAsync(int packetId, ReadOnlyMemory<byte> payload)
    {
        byte[] bytes = payload.ToArray();
        return Run(() => SendRcNow(new[] { Frames.Packet(packetId, bytes) }), false);
    }

    /// <inheritdoc />
    public Task<bool> SendNcPacketAsync(int packetId, ReadOnlyMemory<byte> payload)
    {
        byte[] bytes = payload.ToArray();
        return Run(() =>
        {
            FramedConnection? connection = _nc;
            if (connection is null || !_ncAuthenticated) return FalseTask;
            if (packetId == (int)ClientPacketId.NcLevelListGet) _levelListRequests++;
            return Complete(connection.SendAsync(new[] { Frames.Packet(packetId, bytes) }));
        }, false);
    }
}
