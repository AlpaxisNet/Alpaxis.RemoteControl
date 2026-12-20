using RemoteControl.Protocol.Session;
using RemoteControl.Protocol.Testing;
using RemoteControl.Protocol.Text;
using RemoteControl.Protocol.Wire;
using static RemoteControl.Protocol.Tests.TestHelpers;

namespace RemoteControl.Protocol.Tests;

/// <summary>Server flags are read and saved through the classic packets, and a player's attributes through one packet each way.</summary>
public sealed class WholeFlagsTests
{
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
    public async Task A_players_attributes_are_loaded_and_saved_without_the_client_rc_or_a_flags_text()
    {
        await using var server = new FakeGameServer();
        (RcSession session, FakeConnection client) = await ConnectAsync(server);
        using (session)
        {
            var attributes = new PlayerAttributes { World = "main", Level = "a.nw", Nickname = "Bob" };
            attributes.Flags.Add("clientr.a=1");
            Assert.True(await session.RequestPlayerAttributesAsync("Bob").Within());
            await client.WaitForPacketAsync(ClientPacketId.PlayerPropsGetByAccount);
            Assert.True(await session.SetPlayerAttributesAsync("Bob", attributes).Within());
            await client.WaitForPacketAsync(ClientPacketId.PlayerPropsSetByAccount);
            Assert.DoesNotContain(client.Received, packet => packet.Text.Contains("clientrc", StringComparison.Ordinal) || packet.Text.Contains("playerflags", StringComparison.Ordinal));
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
