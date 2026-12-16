using System.Collections.Concurrent;
using RemoteControl.Protocol.Session;
using RemoteControl.Protocol.Testing;
using RemoteControl.Protocol.Text;
using RemoteControl.Protocol.Wire;
using static RemoteControl.Protocol.Tests.TestHelpers;

namespace RemoteControl.Protocol.Tests;

/// <summary>
/// Flags of more than 223 bytes: the classic packets give each flag one length byte, so the session reads and saves them through the
/// client RC's texts when the server opened it, and keeps the classic packets for a server that did not.
/// </summary>
public sealed class WholeFlagsTests
{
    private static readonly string LongValue = new('x', 300);

    /// <summary>
    /// The session also sends the text <c>\u0047raalEngine,getmyrights</c> once its login is complete (see <c>MyRightsTests</c>), so the
    /// save is looked for among the texts sent rather than taken as the first one.
    /// </summary>
    private static bool IsFlagsText(ReceivedPacket packet) => !packet.Text.StartsWith("\u0047raalEngine,getmyrights", StringComparison.Ordinal);

    [Fact]
    public async Task Server_flags_come_whole_from_a_server_that_answers_the_text_and_are_raised_once()
    {
        await using var server = new FakeGameServer();
        (RcSession session, FakeConnection client) = await ConnectAsync(server);
        using (session)
        {
            var raised = new ConcurrentQueue<string>();
            session.ServerFlagsReceived += (_, args) => raised.Enqueue(args.Text);

            Assert.True(await session.RequestServerFlagsAsync().Within());
            Assert.Equal("\u0047raalEngine,clientrc,1", (await client.WaitForPacketAsync(ClientPacketId.RequestText)).Text);
            Assert.Equal("\u0047raalEngine,serverflags,1", (await client.WaitForPacketAsync(ClientPacketId.RequestText)).Text);
            await client.WaitForPacketAsync(ClientPacketId.ServerFlagsGet);

            string whole = "serverr.skills=" + LongValue;
            await FakeGameServer.SendServerTextAsync(client, "\u0047raalEngine", "clientrc", "1");
            await FakeGameServer.SendServerTextAsync(client, "\u0047raalEngine", "serverflags", "1", "a=1", whole);
            await client.SendAsync(ServerPacketId.ServerFlags, new PacketWriter().WriteGShort(2).WriteGString("a=1").WriteGString(whole[..GEncoding.MaxGStringLength]).WrittenSpan.ToArray());
            // A packet behind the classic list, so that the list has been handled when its event arrives.
            Task<TextEventArgs> chat = Next<TextEventArgs>(h => session.RcChatReceived += h, h => session.RcChatReceived -= h);
            await FakeGameServer.SendRcChatAsync(client, "marker");
            await chat;

            Assert.Equal(new[] { "a=1\n" + whole + "\n" }, raised.ToArray());
            Assert.Equal("a=1\n" + whole + "\n", session.ServerFlags);
        }
    }

    [Fact]
    public async Task Server_flags_come_from_the_classic_list_when_the_server_does_not_answer_the_text()
    {
        await using var server = new FakeGameServer();
        (RcSession session, FakeConnection client) = await ConnectAsync(server);
        using (session)
        {
            Assert.True(await session.RequestServerFlagsAsync().Within());
            await client.WaitForPacketAsync(ClientPacketId.ServerFlagsGet);
            Task<TextEventArgs> flags = Next<TextEventArgs>(h => session.ServerFlagsReceived += h, h => session.ServerFlagsReceived -= h);
            await client.SendAsync(ServerPacketId.ServerFlags, new PacketWriter().WriteGShort(1).WriteGString("a=1").WrittenSpan.ToArray());
            Assert.Equal("a=1\n", (await flags).Text);
        }
    }

    [Fact]
    public async Task Server_flags_are_saved_whole_through_an_open_client_rc()
    {
        await using var server = new FakeGameServer();
        (RcSession session, FakeConnection client) = await ConnectAsync(server);
        using (session)
        {
            Assert.True(await session.RequestServerFlagsAsync().Within());
            await client.WaitForPacketAsync(ClientPacketId.ServerFlagsGet);
            // The texts are handled in order: once the flags' event is raised, the client RC is known to be open.
            Task<TextEventArgs> answered = Next<TextEventArgs>(h => session.ServerFlagsReceived += h, h => session.ServerFlagsReceived -= h);
            await FakeGameServer.SendServerTextAsync(client, "\u0047raalEngine", "clientrc", "1");
            await FakeGameServer.SendServerTextAsync(client, "\u0047raalEngine", "serverflags", "1");
            await answered;

            string whole = "serverr.skills=" + LongValue;
            Assert.True(await session.UploadServerFlagsAsync("a=1\n" + whole + "\n").Within());
            ReceivedPacket saved = await client.WaitForPacketAsync(ClientPacketId.SendText, IsFlagsText);
            Assert.Equal(new[] { "\u0047raalEngine", "serverflags", "1", "a=1", whole }, saved.CommaText.Split('\n'));
        }
    }

    [Fact]
    public async Task A_players_flags_come_whole_and_are_saved_whole_through_an_open_client_rc()
    {
        await using var server = new FakeGameServer();
        (RcSession session, FakeConnection client) = await ConnectAsync(server);
        using (session)
        {
            string whole = "clientr.skills=" + LongValue;

            // The attributes packet the server would send: the flag cut to 223 bytes (built with the session's own encoder).
            var shown = new PlayerAttributes { World = "main", Level = "a.nw", Nickname = "Bob" };
            shown.Flags.Add(whole[..GEncoding.MaxGStringLength]);
            Assert.True(await session.SetPlayerAttributesAsync("Bob", shown).Within());
            byte[] packet = (await client.WaitForPacketAsync(ClientPacketId.PlayerPropsSetByAccount)).Payload;

            Assert.True(await session.RequestPlayerAttributesAsync("Bob").Within());
            Assert.Equal("\u0047raalEngine,clientrc,1", (await client.WaitForPacketAsync(ClientPacketId.RequestText)).Text);
            Assert.Equal("\u0047raalEngine,playerflags,Bob", (await client.WaitForPacketAsync(ClientPacketId.RequestText)).Text);
            await client.WaitForPacketAsync(ClientPacketId.PlayerPropsGetByAccount);

            Task<PlayerAttributesEventArgs> reply = Next<PlayerAttributesEventArgs>(h => session.PlayerAttributesReceived += h, h => session.PlayerAttributesReceived -= h);
            await FakeGameServer.SendServerTextAsync(client, "\u0047raalEngine", "clientrc", "1");
            await FakeGameServer.SendServerTextAsync(client, "\u0047raalEngine", "playerflags", "Bob", whole);
            await client.SendAsync(ServerPacketId.PlayerAttributes, new PacketWriter().WriteGShort(3).WriteBytes(packet).WrittenSpan.ToArray());
            PlayerAttributes received = (await reply).Attributes;
            Assert.Equal(new[] { whole }, received.Flags);

            Assert.True(await session.SetPlayerAttributesAsync("Bob", received).Within());
            PacketReader set = (await client.WaitForPacketAsync(ClientPacketId.PlayerPropsSetByAccount)).Reader();
            Assert.Equal("Bob", set.ReadGStringOrEmpty());
            ReceivedPacket flags = await client.WaitForPacketAsync(ClientPacketId.SendText, IsFlagsText);
            Assert.Equal(new[] { "\u0047raalEngine", "playerflags", "Bob", whole }, flags.CommaText.Split('\n'));
        }
    }

    [Fact]
    public void A_packet_of_more_than_200_KB_goes_as_plain_zlib_and_one_past_the_servers_limit_is_refused()
    {
        // The NC's frames are all plain zlib: until 2026-12-14 the program refused one of more than 204,800 bytes.
        PreparedFrame frame = Frames.PreparePlainZlib(new byte[1_000_000]);
        Assert.True(frame.Data.Length > 0);
        Assert.Throws<PacketTooLongException>(() => Frames.PreparePlainZlib(new byte[Frames.MaxClientPlaintext + 1]));
    }
}
