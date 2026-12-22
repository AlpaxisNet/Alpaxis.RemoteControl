using RemoteControl.Protocol.Session;
using RemoteControl.Protocol.Testing;
using RemoteControl.Protocol.Wire;
using static RemoteControl.Protocol.Tests.TestHelpers;

namespace RemoteControl.Protocol.Tests;

/// <summary>
/// <c>\u0047raalEngine,getmyrights</c>: the RC program asks for its own rights once its login is complete, and reads the answer
/// <c>\u0047raalEngine,myrights,"",key=value...,folder rows...</c> (Suite <c>server/docs/game-servers.md</c>, "An RC program asks for its own rights").
/// </summary>
public sealed class MyRightsTests
{
    private static readonly string[] Keys =
    [
        "warptoxy", "warptoplayer", "warpplayers", "updatelevel", "disconnectplayers", "viewattributes", "setattributes", "setownattributes",
        "resetattributes", "adminmessage", "changerights", "banplayers", "changecomments", "changestaffaccounts", "setserverflags",
        "changeoptions", "changefolderconfig", "changefolderrights", "NPC-Control",
    ];

    private static string[] Answer(params string[] lines) => ["\u0047raalEngine", "myrights", "", .. lines];

    private static bool IsRequest(ReceivedPacket packet) => packet.Text.StartsWith("\u0047raalEngine,getmyrights", StringComparison.Ordinal);

    /// <summary>The answers of one connection are handled in order: a server text no handler knows comes back as an event after them.</summary>
    private static async Task BarrierAsync(RcSession session, FakeConnection client, string marker)
    {
        Task<TextEventArgs> seen = Next<TextEventArgs>(h => session.ServerTextReceived += h, h => session.ServerTextReceived -= h, e => e.Text.Contains(marker, StringComparison.Ordinal));
        await FakeGameServer.SendServerTextAsync(client, "\u0047raalEngine", "barrier", marker);
        await seen;
    }

    private static Task<MyRightsEventArgs> NextRights(RcSession session) =>
        Next<MyRightsEventArgs>(h => session.MyRightsReceived += h, h => session.MyRightsReceived -= h);

    [Fact]
    public async Task The_request_is_sent_once_after_the_login_as_the_sendtext_getmyrights()
    {
        await using var server = new FakeGameServer();
        (RcSession session, FakeConnection client) = await ConnectAsync(server);
        using (session)
        {
            ReceivedPacket request = await client.WaitForPacketAsync(ClientPacketId.SendText, IsRequest);
            Assert.Equal("\u0047raalEngine,getmyrights,", request.Text);
            Assert.Equal(new[] { "\u0047raalEngine", "getmyrights" }, CommaText.Split(request.Text));
            await BarrierAsync(session, client, "after");
            Assert.Single(client.Received, packet => packet.Id == (int)ClientPacketId.SendText && IsRequest(packet));
            Assert.Single(client.Received, packet => packet.Id == (int)ClientPacketId.SendText && packet.Text == "GameEngine,getmyrights,");
            Assert.DoesNotContain(client.Received, packet => packet.Id == (int)ClientPacketId.RequestText && packet.Text.Contains("myrights", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Texts_under_the_name_GameEngine_are_handled_and_are_no_server_text()
    {
        await using var server = new FakeGameServer();
        (RcSession session, FakeConnection client) = await ConnectAsync(server);
        using (session)
        {
            var texts = new List<string>();
            session.ServerTextReceived += (_, e) => { lock (texts) texts.Add(e.Text); };
            Task<MyRightsEventArgs> received = NextRights(session);
            await FakeGameServer.SendServerTextAsync(client, "GameEngine", "myrights", "", "NPC-Control=1", "rw world/*");
            Assert.True((await received).Rights.NpcControl);
            await FakeGameServer.SendServerTextAsync(client, "GameEngine", "pmservers", "Login");
            await FakeGameServer.SendServerTextAsync(client, "GameEngine", "irc", "privmsg", "someone", "#help", "hello");
            await BarrierAsync(session, client, "end");
            lock (texts) Assert.DoesNotContain(texts, text => text.StartsWith("GameEngine", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Nothing_is_asked_before_the_login_is_complete()
    {
        await using var server = new FakeGameServer { AcceptLogin = false };
        using var session = new RcSession(Options(loginTimeout: TimeSpan.FromSeconds(1)));
        Task<ConnectResult> connecting = session.ConnectAsync(server.Host, server.Port);
        FakeConnection client = await server.WaitForConnectionAsync().Within();
        await Eventually(() => server.Logins.Count == 1);
        await Task.Delay(300);
        Assert.DoesNotContain(client.Received, packet => packet.Id == (int)ClientPacketId.SendText);
        Assert.False((await connecting.Within()).Success);
        Assert.DoesNotContain(client.Received, packet => packet.Id == (int)ClientPacketId.SendText);
        Assert.Null(session.MyRights);
    }

    [Fact]
    public async Task The_answer_gives_every_right_and_the_folder_rows_and_the_rights_are_null_before_it()
    {
        await using var server = new FakeGameServer();
        (RcSession session, FakeConnection client) = await ConnectAsync(server);
        using (session)
        {
            Assert.Null(session.MyRights);
            await client.WaitForPacketAsync(ClientPacketId.SendText, IsRequest);
            string[] lines = Keys.Select((key, index) => $"{key}={(index % 2 == 0 ? 1 : 0)}").Concat(["rw world/*", "r accounts/*", "rw levels/my folder/*"]).ToArray();
            Task<MyRightsEventArgs> received = NextRights(session);
            await FakeGameServer.SendServerTextAsync(client, Answer(lines));
            MyRightsEventArgs e = await received;

            RcMyRights rights = Assert.IsType<RcMyRights>(session.MyRights);
            Assert.Same(rights, e.Rights);
            for (int index = 0; index < Keys.Length; index++)
            {
                Assert.True(rights.Has(Keys[index]), Keys[index]);
                Assert.Equal(index % 2 == 0, rights.Get(Keys[index]));
            }

            Assert.Equal(19, rights.Rights.Count);
            Assert.True(rights.NpcControl);
            Assert.Equal(new[] { "rw world/*", "r accounts/*", "rw levels/my folder/*" }, rights.FolderRights);
        }
    }

    [Fact]
    public async Task The_example_of_the_server_document_parses()
    {
        await using var server = new FakeGameServer();
        (RcSession session, FakeConnection client) = await ConnectAsync(server);
        using (session)
        {
            Task<MyRightsEventArgs> received = NextRights(session);
            await FakeGameServer.SendServerTextAsync(client, Answer("warptoxy=1", "warptoplayer=0", "NPC-Control=1", "rw world/*", "r accounts/*"));
            RcMyRights rights = (await received).Rights;
            Assert.True(rights.Get("warptoxy"));
            Assert.False(rights.Get("warptoplayer"));
            Assert.True(rights.NpcControl);
            Assert.Null(rights.Get("banplayers"));
            Assert.Equal(new[] { "rw world/*", "r accounts/*" }, rights.FolderRights);
        }
    }

    [Fact]
    public async Task A_push_replaces_the_rights_and_raises_the_event_again_and_is_no_server_text()
    {
        await using var server = new FakeGameServer();
        (RcSession session, FakeConnection client) = await ConnectAsync(server);
        using (session)
        {
            var texts = new List<string>();
            session.ServerTextReceived += (_, e) => { lock (texts) texts.Add(e.Text); };
            var events = new List<RcMyRights>();
            session.MyRightsReceived += (_, e) => { lock (events) events.Add(e.Rights); };

            await FakeGameServer.SendServerTextAsync(client, Answer("NPC-Control=0", "r world/*"));
            await FakeGameServer.SendServerTextAsync(client, Answer("NPC-Control=1", "rw world/*"));
            await BarrierAsync(session, client, "end");

            lock (events)
            {
                Assert.Equal(2, events.Count);
                Assert.False(events[0].NpcControl);
                Assert.True(events[1].NpcControl);
            }

            Assert.True(session.MyRights!.NpcControl);
            Assert.Equal(new[] { "rw world/*" }, session.MyRights.FolderRights);
            lock (texts) Assert.DoesNotContain(texts, text => text.Contains("myrights", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task A_missing_key_is_unknown_not_denied_and_unknown_keys_are_ignored_and_keys_match_without_case()
    {
        await using var server = new FakeGameServer();
        (RcSession session, FakeConnection client) = await ConnectAsync(server);
        using (session)
        {
            Task<MyRightsEventArgs> received = NextRights(session);
            await FakeGameServer.SendServerTextAsync(client, Answer("WarpToXY=1", "futureright=1", "banplayers=yes", "adminmessage= 1 ", "rw world/*"));
            RcMyRights rights = (await received).Rights;
            Assert.Null(rights.NpcControl);
            Assert.False(rights.Has("NPC-Control"));
            Assert.True(rights.Get("warptoxy"));
            Assert.True(rights.Has("WARPTOXY"));
            Assert.False(rights.Get("banplayers"));
            Assert.True(rights.Get("adminmessage"));
            Assert.False(rights.Has("futureright"));
            Assert.Null(rights.Get("futureright"));
            Assert.Equal(3, rights.Rights.Count);
            Assert.Equal(new[] { "rw world/*" }, rights.FolderRights);

            Task<MyRightsEventArgs> lower = NextRights(session);
            await FakeGameServer.SendServerTextAsync(client, Answer("npc-control=0"));
            Assert.False((await lower).Rights.NpcControl);
        }
    }

    [Fact]
    public async Task Malformed_short_foreign_and_oversize_answers_are_ignored_without_throwing()
    {
        await using var server = new FakeGameServer();
        var log = new List<string>();
        (RcSession session, FakeConnection client) = await ConnectAsync(server, Options(log: line => { lock (log) log.Add(line); }));
        using (session)
        {
            var events = new List<MyRightsEventArgs>();
            session.MyRightsReceived += (_, e) => { lock (events) events.Add(e); };
            var texts = new List<string>();
            session.ServerTextReceived += (_, e) => { lock (texts) texts.Add(e.Text); };

            await FakeGameServer.SendServerTextAsync(client, "\u0047raalEngine", "myrights");
            await FakeGameServer.SendServerTextAsync(client, "\u0047raalEngine", "myrights", "");
            await FakeGameServer.SendServerTextAsync(client, "Other", "myrights", "", "NPC-Control=0");
            await FakeGameServer.SendServerTextAsync(client, Answer(Enumerable.Range(0, RcMyRights.MaxLines + 1).Select(index => $"rw f{index}/*").ToArray()));
            await FakeGameServer.SendServerTextAsync(client, Answer("NPC-Control=0", "rw " + new string('a', RcMyRights.MaxLineLength + 1)));
            await BarrierAsync(session, client, "end");

            lock (events) Assert.Empty(events);
            Assert.Null(session.MyRights);
            Assert.True(session.IsAuthenticated);
            lock (log) Assert.True(log.Count(line => line.Contains("myrights", StringComparison.Ordinal)) >= 4);
            // A foreign sender is not the answer: it is a server text like any other.
            lock (texts) Assert.Contains(texts, text => text.StartsWith("Other\nmyrights", StringComparison.Ordinal));

            Task<MyRightsEventArgs> good = NextRights(session);
            await FakeGameServer.SendServerTextAsync(client, Answer("NPC-Control=0"));
            Assert.False((await good).Rights.NpcControl);

            // A later bad answer keeps the rights known before it.
            await FakeGameServer.SendServerTextAsync(client, "\u0047raalEngine", "myrights");
            await BarrierAsync(session, client, "end2");
            Assert.False(session.MyRights!.NpcControl);
        }
    }

    [Fact]
    public async Task Only_the_rc_connection_answer_counts()
    {
        await using var server = new FakeGameServer();
        await using var nc = new FakeNcServer();
        server.NcAddress = $"127.0.0.1,{nc.Port}";
        (RcSession session, FakeConnection client) = await ConnectAsync(server);
        using (session)
        {
            await FakeGameServer.SendAddPlayerAsync(client, 2, "(npcserver)", "Test (Server)");
            await Eventually(() => session.HasNcServer);
            Assert.True(await session.ConnectNcAsync().Within());
            FakeConnection ncConnection = await nc.WaitForConnectionAsync().Within();

            await FakeGameServer.SendServerTextAsync(ncConnection, Answer("NPC-Control=0"));
            Task<TextEventArgs> chat = Next<TextEventArgs>(h => session.NcChatReceived += h, h => session.NcChatReceived -= h, e => e.Text == "barrier");
            await FakeGameServer.SendRcChatAsync(ncConnection, "barrier");
            await chat;
            Assert.Null(session.MyRights);
            Assert.DoesNotContain(ncConnection.Received, packet => packet.Id == (int)ClientPacketId.SendText);
        }
    }

    [Fact]
    public async Task A_reconnect_starts_without_rights_and_asks_again()
    {
        await using var server = new FakeGameServer();
        (RcSession first, FakeConnection firstClient) = await ConnectAsync(server);
        using (first)
        {
            await firstClient.WaitForPacketAsync(ClientPacketId.SendText, IsRequest);
            Task<MyRightsEventArgs> received = NextRights(first);
            await FakeGameServer.SendServerTextAsync(firstClient, Answer("NPC-Control=0"));
            await received;
            Assert.NotNull(first.MyRights);
        }

        var second = new RcSession(Options());
        using (second)
        {
            Assert.True((await second.ConnectAsync(server.Host, server.Port).Within()).Success);
            FakeConnection secondClient = await server.WaitForConnectionAsync(1).Within();
            Assert.Null(second.MyRights);
            await secondClient.WaitForPacketAsync(ClientPacketId.SendText, IsRequest);
            Assert.Null(second.MyRights);
        }
    }

    [Fact]
    public async Task Asking_again_sends_the_request_again()
    {
        await using var server = new FakeGameServer();
        (RcSession session, FakeConnection client) = await ConnectAsync(server);
        using (session)
        {
            await client.WaitForPacketAsync(ClientPacketId.SendText, IsRequest);
            Assert.True(await session.RequestMyRightsAsync().Within());
            await client.WaitForPacketAsync(ClientPacketId.SendText, IsRequest);
        }

        Assert.False(await session.RequestMyRightsAsync().Within());
    }

    [Fact]
    public void Parsing_is_bounded_and_never_throws()
    {
        Assert.NotNull(RcMyRights.Parse(["NPC-Control=1"], out string? problem));
        Assert.Null(problem);
        Assert.Null(RcMyRights.Parse(Enumerable.Repeat("rw a/*", RcMyRights.MaxLines + 1).ToArray(), out problem));
        Assert.NotNull(problem);
        Assert.Null(RcMyRights.Parse(["x" + new string('=', RcMyRights.MaxLineLength)], out problem));
        Assert.NotNull(problem);
        RcMyRights odd = RcMyRights.Parse(["", "  ", "=1", "NPC-Control", "rw world/a=b/*", "NPC-Control=1=1"], out _)!;
        Assert.False(odd.NpcControl);
        Assert.Equal(new[] { "NPC-Control", "rw world/a=b/*" }, odd.FolderRights);
        Assert.Equal(19, RcMyRights.RightKeys.Count);
        Assert.Equal("NPC-Control", RcMyRights.RightKeys[^1]);
    }

    [Fact]
    public void The_rights_cannot_be_changed_through_a_cast()
    {
        RcMyRights rights = RcMyRights.Parse(["NPC-Control=0"], out _)!;
        var cast = Assert.IsAssignableFrom<IDictionary<string, bool>>(rights.Rights);
        Assert.True(cast.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => cast["NPC-Control"] = true);
        Assert.Throws<NotSupportedException>(() => cast.Remove("NPC-Control"));
        Assert.Throws<NotSupportedException>(() => cast.Add("warptoxy", true));
        Assert.False(rights.NpcControl);
        Assert.False(rights.Get("npc-control"));
        Assert.Single(rights.Rights);
    }

    [Fact]
    public async Task The_fake_session_records_the_request_and_delivers_an_answer()
    {
        using var session = new FakeRcSession();
        Assert.Null(session.MyRights);
        var events = new List<RcMyRights>();
        session.MyRightsReceived += (_, e) => events.Add(e.Rights);
        Assert.True(await session.RequestMyRightsAsync());
        Assert.Single(session.CallsTo(nameof(IRcSession.RequestMyRightsAsync)));
        session.RaiseMyRights("NPC-Control=0", "rw world/*");
        Assert.False(session.MyRights!.NpcControl);
        Assert.Same(session.MyRights, Assert.Single(events));
    }

    [Fact]
    public async Task The_request_and_an_accepted_answer_are_logged_without_names_or_paths()
    {
        await using var server = new FakeGameServer();
        var log = new List<string>();
        (RcSession session, FakeConnection client) = await ConnectAsync(server, Options(log: line => { lock (log) log.Add(line); }));
        using (session)
        {
            await client.WaitForPacketAsync(ClientPacketId.SendText, IsRequest);
            lock (log) Assert.Single(log, line => line == "My rights are asked for (getmyrights).");

            Task<MyRightsEventArgs> received = NextRights(session);
            await FakeGameServer.SendServerTextAsync(client, Answer("warptoxy=0", "NPC-Control=1", "rw world/secret folder/*"));
            await received;
            await BarrierAsync(session, client, "end");
            lock (log)
            {
                Assert.Single(log, line => line == "My rights received: NPC-Control=1, 2 rights, 1 folder rows.");
                Assert.DoesNotContain(log, line => line.Contains("secret", StringComparison.Ordinal) || line.Contains("warptoxy", StringComparison.Ordinal));
            }

            Task<MyRightsEventArgs> unknown = NextRights(session);
            await FakeGameServer.SendServerTextAsync(client, Answer("warptoxy=1"));
            await unknown;
            await BarrierAsync(session, client, "end2");
            lock (log) Assert.Single(log, line => line == "My rights received: NPC-Control=unknown, 1 rights, 0 folder rows.");
        }
    }
}
