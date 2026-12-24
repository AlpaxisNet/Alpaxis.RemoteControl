using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using RemoteControl.Protocol.Session;
using RemoteControl.Ui.TestKit;

namespace RemoteControl.Ui.Players.Tests;

/// <summary>Menus that only offer what reaches the player: a player of another server, a player who left.</summary>
public sealed class MenuTargetTests
{
    private static string[] Headers(IEnumerable<Control> menu) => menu.Select(item => item is MenuItem menuItem ? (string)menuItem.Header! : "-").ToArray();

    [AvaloniaFact]
    public void A_player_of_another_server_gets_the_servers_menu_and_is_no_admin()
    {
        using var fixture = new Fixture();
        fixture.Fake.PlayerList.Add(Fixture.Player(20, "Remote", "Far", level: string.Empty, category: PlayerListCategory.External));
        fixture.Fake.PlayerList.Add(Fixture.Player(21, "Staff", "Here", level: string.Empty));
        PlayerListWindow window = fixture.OpenList();

        PlayerRow remote = window.RowOf(20)!;
        Assert.True(remote.IsExternal);
        Assert.False(remote.InAdmins);
        Assert.True(window.RowOf(21)!.InAdmins);
        Assert.Equal(["Private Message", "History", "Ban History", "Staff Activity", "-", "Copy Account"], Headers(window.MenuFor(remote)));
    }

    [AvaloniaFact]
    public void Players_a_server_adds_to_the_list_are_shown_under_their_server_only()
    {
        using var fixture = new Fixture();
        PlayerListWindow window = fixture.OpenList();
        fixture.Fake.RaisePlayerJoined(Fixture.Player(7, "local", "Lou"));
        fixture.Fake.RaisePmServersUpdated(["Atlantis", "Classic"]);
        window.ActivateServer("Classic");
        RcPlayer ann = Fixture.Player(16002, "ann", "Ann (Knights) (on Classic)", string.Empty, category: PlayerListCategory.External), ben = Fixture.Player(16003, "ben", " (on Classic)", string.Empty, category: PlayerListCategory.External);
        fixture.Fake.RaisePlayerJoined(ann);
        fixture.Fake.RaisePlayerJoined(ben);
        TestUi.Settle();
        Assert.Equal(["Atlantis", "Classic", "Ann (Knights)", "ben"], window.Servers.Select(row => row.Text1));
        Assert.Equal(["Admins", "Players", "Lou"], window.Items.Select(row => row.Nick));
        Assert.Equal([7], window.MassPmTargets().Ids);
        Shots.Save(window, "player-list-this-server-without-others");
        TestUi.Find<TabControl>(window, "Tabs").SelectedItem = TestUi.Find<TabItem>(window, "ServersTab");
        Shots.Save(window, "player-list-server-opened");

        fixture.Fake.RaisePrivateMessage(16002, "ann", "Ann (Knights) (on Classic)", "hi", PrivateMessageKind.Normal);
        TestUi.Settle();
        Assert.Null(window.RowOf(16002));
        Assert.NotSame(window.Servers[3].Icon, window.Servers[2].Icon);
        fixture.Players.OpenPrivateMessage(16002);
        Assert.Equal("PM: Ann (Knights) (ann) (on Classic)", fixture.Latest<PrivateMessageWindow>().Title);

        window.ActivateServer("Classic");
        Assert.Equal("Classic", fixture.Fake.LastCall("UnmapPmServerAsync")!.Argument<string>(0));
        fixture.Fake.RaisePlayerLeft(ann);
        fixture.Fake.RaisePlayerLeft(ben);
        TestUi.Settle();
        Assert.Equal(["Atlantis", "Classic"], window.Servers.Select(row => row.Text1));
        Assert.Equal(["Admins", "Players", "Lou"], window.Items.Select(row => row.Nick));
        Assert.Empty(fixture.Players.ServerPlayers);

        window.ActivateServer("Classic");
        Assert.Equal(2, fixture.Fake.CallsTo("RequestPmServerPlayersAsync").Count);
        window.OnShownByUser();
        TestUi.WaitUntil(() => fixture.Fake.CallsTo("RequestPmServerPlayersAsync").Count == 3, what: "the open server asked again");
    }

    [AvaloniaFact]
    public async Task A_player_who_left_gets_no_action_that_goes_by_the_old_id()
    {
        using var fixture = new Fixture();
        PlayerListWindow window = fixture.OpenList();
        fixture.Fake.RaisePlayerJoined(Fixture.Player(12, "\u0047raal12", "Bob"));
        fixture.Fake.RaisePrivateMessage(12, "\u0047raal12", "Bob", "hey", PrivateMessageKind.Normal);
        fixture.Fake.RaisePlayerLeft(Fixture.Player(12, "\u0047raal12"));
        PlayerRow offline = window.RowOf(12)!;
        Assert.True(offline.IsOffline);

        List<Control> menu = window.MenuFor(offline);
        Assert.Equal(
            ["Private Message", "History", "Ban History", "Staff Activity", "Profile", "-", "Edit Attributes", "Edit Rights", "Edit Comments", "Edit Access",
             "Reset", "-", "Edit Account", "-", "Copy Account", "Copy Nickname"],
            Headers(menu));

        fixture.Fake.ClearCalls();
        Fixture.Click(Fixture.Item(menu, "Edit Attributes"));
        await TestUi.WaitUntilAsync(() => fixture.Fake.WasCalled("RequestPlayerAttributesAsync"));
        Assert.Equal("\u0047raal12", fixture.Fake.LastCall("RequestPlayerAttributesAsync")!.Arguments[0]);

        Fixture.Click(Fixture.Item(menu, "Edit Access"));
        await TestUi.WaitUntilAsync(() => fixture.Fake.WasCalled("RequestNewPlayerBanAsync"));
        Assert.Equal(new object?[] { "\u0047raal12", -1 }, fixture.Fake.LastCall("RequestNewPlayerBanAsync")!.Arguments);
    }

    [AvaloniaFact]
    public void An_online_player_keeps_the_whole_menu()
    {
        using var fixture = new Fixture();
        fixture.Fake.PlayerList.Add(Fixture.Player(7, "\u0047raal7", "Seven", "castle.nw"));
        PlayerListWindow window = fixture.OpenList();
        string[] headers = Headers(window.MenuFor(window.RowOf(7)!));
        Assert.Contains("Disconnect", headers);
        Assert.Contains("Warp", headers);
        Assert.Contains("Update Level", headers);
        Assert.Contains("Admin Message", headers);
    }
}
