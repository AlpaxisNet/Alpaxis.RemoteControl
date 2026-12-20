using RemoteControl.Scripting.Intelligence;
using RemoteControl.Scripting.Semantics;

namespace RemoteControl.Scripting.Tests;

public sealed class FinderNamesTests
{
    private sealed class Names(OnlinePlayer[]? players = null, string[]? weapons = null, string[]? npcs = null, string[]? levels = null) : IGameNames
    {
        public IReadOnlyList<OnlinePlayer> Players => players ?? [];

        public IReadOnlyList<string> Weapons => weapons ?? [];

        public IReadOnlyList<string> Npcs => npcs ?? [];

        public IReadOnlyList<string> Levels => levels ?? [];
    }

    private static readonly IGameNames Game = new Names(
        [new OnlinePlayer("\u0047raal1234", "Stefan", "Stefan_C"), new OnlinePlayer("guest", "Guest", string.Empty)],
        ["Bomb", "Bow", "-Shop/Arrows"],
        ["Shop", "Guard", "shop"],
        ["onlinestartlocal.nw", "city.nw"]);

    private static (string Text, int Caret) Split(string textWithCaret)
    {
        int caret = textWithCaret.IndexOf('|', StringComparison.Ordinal);
        Assert.True(caret >= 0, "the text needs a caret marker");
        return (textWithCaret.Remove(caret, 1), caret);
    }

    private static CompletionResult? Complete(string textWithCaret, IGameNames? names = null, CompletionTrigger trigger = CompletionTrigger.UserRequested)
    {
        (string text, int caret) = Split(textWithCaret);
        var context = new IntelligenceContext(ScriptModel.Build(text), ApiDefinitionSet.BuiltInOnly, NoClassSource.Instance, names ?? Game);
        return ScriptIntelligence.Complete(context, caret, trigger);
    }

    private static string[] Inserted(string textWithCaret, IGameNames? names = null)
    {
        CompletionResult? result = Complete(textWithCaret, names);
        Assert.NotNull(result);
        return result.Items.Select(item => item.InsertText).ToArray();
    }

    [Fact]
    public void Findweapon_string_offers_weapons()
    {
        Assert.Equal(["-Shop/Arrows", "Bomb", "Bow"], Inserted("findweapon(\"|\")").Order(StringComparer.Ordinal));
        Assert.Equal(["Bomb", "Bow"], Inserted("findweapon(\"bo|\")").Order(StringComparer.Ordinal));

        // The weapon names are not mixed with the players, whatever the letters typed.
        Assert.DoesNotContain("\u0047raal1234", Inserted("findweapon(\"|\")"));

        // The same for the other functions of the server that take a weapon name, and the case of the call does not matter.
        Assert.Contains("Bomb", Inserted("findweaponnpc(\"|\")"));
        Assert.Contains("Bomb", Inserted("FindWeapon(\"|\")"));
        Assert.Contains("Bomb", Inserted("addweapon(\"|\")"));
        Assert.Contains("Bomb", Inserted("removeweapon(\"|\")"));
        Assert.Contains("Bomb", Inserted("player.addweapon(\"|\")"));
        Assert.Contains("Bomb", Inserted("findplayer(\"x\").removeweapon(\"|\")"));

        CompletionItem item = Complete("findweapon(\"bom|\")")!.Items.Single();
        Assert.Equal("Bomb", item.Label);
        Assert.Equal("Weapon", item.KindLabel);
    }

    [Fact]
    public void Findplayer_offers_account_nick_and_community_without_duplicates()
    {
        foreach (string call in new[] { "findplayer", "findplayer2", "findplayerbycommunityname" })
        {
            CompletionResult? result = Complete(call + "(\"|\")");
            Assert.NotNull(result);
            CompletionItem[] items = result.Items.ToArray();
            Assert.All(items, item => Assert.Equal(CompletionItemKind.Player, item.Kind));

            // Account, nick and community name of the first player; the second one has no community name, and its nick is its
            // account in another case, so it is listed once.
            Assert.Equal(
                ["\u0047raal1234  [ACCOUNT]", "Stefan  [NICK]", "Stefan_C  [COMMUNITY]", "guest  [ACCOUNT]"],
                items.Select(item => item.Label).Order(StringComparer.Ordinal));

            // The account is what is written, whichever name was matched.
            Assert.Equal("\u0047raal1234", items.Single(item => item.Label == "Stefan_C  [COMMUNITY]").InsertText);
        }

        // "guest" is the account of the second player and the same word in another case is its nick: one item, the account.
        CompletionItem[] guest = Complete("findplayer(\"gue|\")")!.Items.ToArray();
        CompletionItem only = Assert.Single(guest);
        Assert.Equal(("guest  [ACCOUNT]", "guest"), (only.Label, only.InsertText));

        // Two players with the same names in another case are listed once.
        var twins = new Names([new OnlinePlayer("Bob", "BOB", "bob"), new OnlinePlayer("bob", "Bob", "BOB")]);
        Assert.Equal(["Bob  [ACCOUNT]"], Complete("findplayer(\"|\")", twins)!.Items.Select(item => item.Label));
    }

    [Fact]
    public void Findnpc_offers_npcs()
    {
        Assert.Equal(["Guard", "Shop"], Inserted("findnpc(\"|\")").Order(StringComparer.Ordinal));
        Assert.Equal(["Guard"], Inserted("findnpcbyname(\"gu|\")"));
        Assert.Equal(["Guard", "Shop"], Inserted("with (findnpc(\"|\")) { }").Order(StringComparer.Ordinal));
        Assert.Equal("NPC", Complete("findnpc(\"gua|\")")!.Items.Single().KindLabel);
    }

    [Fact]
    public void Findlevel_offers_levels()
    {
        Assert.Equal(["city.nw", "onlinestartlocal.nw"], Inserted("findlevel(\"|\")").Order(StringComparer.Ordinal));
        Assert.Equal(["onlinestartlocal.nw"], Inserted("findlevel(\"onl|\")"));
        Assert.Equal(["city.nw"], Inserted("findlevel(\"cit|\")"));

        // The functions of the server that take a level name.
        foreach (string call in new[] { "levelexists", "savelevel", "copylevel", "setlevel2", "player.setlevel2" })
        {
            Assert.Contains("city.nw", Inserted(call + "(\"|\")"));
        }

        Assert.Equal("Level", Complete("findlevel(\"cit|\")")!.Items.Single().KindLabel);
    }

    [Fact]
    public void Second_argument_is_not_offered()
    {
        // Only the first string of the call is a name; the other strings of the line keep what they always did (the players).
        Assert.DoesNotContain("Bomb", Inserted("copylevel(\"city.nw\", \"|\")"));
        Assert.DoesNotContain("city.nw", Inserted("copylevel(\"city.nw\", \"|\")"));
        Assert.DoesNotContain("Bomb", Inserted("findweapon(\"a\", \"bo|\")"));
        Assert.DoesNotContain("Bomb", Inserted("findweapon(x, \"bo|\")"));
        Assert.DoesNotContain("Bomb", Inserted("findweapon(\"a\" @ \"bo|\")"));
        Assert.DoesNotContain("Bomb", Inserted("findweapon(\"a\"@\"bo|\")"));
        Assert.DoesNotContain("Bomb", Inserted("echo(findweapon(x) @ \"bo|\")"));

        // A function that is not a finder, a member that is not a finder, and a definition.
        Assert.DoesNotContain("Bomb", Inserted("echo(\"bo|\")"));
        Assert.DoesNotContain("Bomb", Inserted("this.findweapon(\"bo|\")"));
        Assert.DoesNotContain("Shop", Inserted("something.findnpc(\"sh|\")"));
        Assert.DoesNotContain("Bomb", Inserted("x = \"bo|\";"));
        Assert.DoesNotContain("Bomb", Inserted("findweapon \"bo|\""));
        Assert.DoesNotContain("Bomb", Inserted("findweapon[\"bo|\"]"));

        // After the closing quote it is code again.
        Assert.DoesNotContain("Bomb", Inserted("findweapon(\"Bomb\"|)"));
    }

    [Fact]
    public void Empty_list_offers_nothing_and_does_not_throw()
    {
        foreach (string call in new[] { "findweapon", "findnpc", "findlevel", "findplayer", "findplayer2", "levelexists", "addweapon" })
        {
            foreach (IGameNames names in new IGameNames[] { NoGameNames.Instance, new Names() })
            {
                CompletionResult? result = Complete(call + "(\"|\")", names);
                Assert.NotNull(result);
                Assert.Empty(result.Items);
            }
        }

        // Entries that are null, empty or unwritable are skipped.
        var odd = new Names([null!, new OnlinePlayer(null!, null!, null!)], [null!, string.Empty, "Good", "Bad\nName"], ["", "Shop"], [null!]);
        Assert.Equal(["Good"], Inserted("findweapon(\"|\")", odd));
        Assert.Equal(["Shop"], Inserted("findnpc(\"|\")", odd));
        Assert.Empty(Inserted("findlevel(\"|\")", odd));
        Assert.Empty(Inserted("findplayer(\"|\")", odd));

        // A list that fails (against its contract) gives no answer to use, not a crash.
        Assert.Null(Record.Exception(() => Complete("findweapon(\"|\")", new ThrowingNames())));
    }

    private sealed class ThrowingNames : IGameNames
    {
        public IReadOnlyList<OnlinePlayer> Players => throw new InvalidOperationException("broken");

        public IReadOnlyList<string> Weapons => throw new InvalidOperationException("broken");

        public IReadOnlyList<string> Npcs => throw new InvalidOperationException("broken");

        public IReadOnlyList<string> Levels => throw new InvalidOperationException("broken");
    }

    [Fact]
    public void Prefix_filters_and_replace_range_is_inside_the_quotes()
    {
        // The whole text after the quote is what is replaced: it may hold spaces, slashes and dots.
        string text = "x = findweapon(\"-Shop/Ar";
        CompletionResult result = Complete(text + "|")!;
        Assert.Equal("-Shop/Ar", result.Prefix);
        Assert.Equal(text.IndexOf('"', StringComparison.Ordinal) + 1, result.ReplaceStart);
        Assert.Equal("-Shop/Ar".Length, result.ReplaceLength);
        Assert.Equal(["-Shop/Arrows"], result.Items.Select(item => item.InsertText));

        // Typed text in the middle of a closed string: the range ends at the caret and the rest of the string is left.
        (string closed, int caret) = Split("findlevel(\"onl|inestartlocal.nw\")");
        var context = new IntelligenceContext(ScriptModel.Build(closed), ApiDefinitionSet.BuiltInOnly, NoClassSource.Instance, Game);
        CompletionResult inside = ScriptIntelligence.Complete(context, caret, CompletionTrigger.UserRequested)!;
        Assert.Equal(("onl", closed.IndexOf('"', StringComparison.Ordinal) + 1, 3), (inside.Prefix, inside.ReplaceStart, inside.ReplaceLength));

        // The filter ranks a name that starts with the text before one that only contains it.
        var names = new Names(weapons: ["Crossbow", "Bow", "Elbow"]);
        Assert.Equal("Bow", Complete("findweapon(\"bow|\")", names)!.Items[0].InsertText);
        Assert.DoesNotContain("Bomb", Inserted("findweapon(\"zz|\")"));

        // The quote of the string is respected: a single quote string, and a name that holds the quote.
        var quoted = new Names(weapons: ["Bob's bow", "back\\slash"]);
        Assert.Equal(["Bob\\'s bow"], Inserted("findweapon('bob|')", quoted));
        Assert.Equal(["Bob's bow"], Inserted("findweapon(\"bob|\")", quoted));
        Assert.Equal(["back\\\\slash"], Inserted("findweapon(\"back|\")", quoted));

        // Spaces and a line break between the parts of the call are fine; a line break in the typed text is not a name.
        Assert.Contains("Bomb", Inserted("findweapon (  \"|\")"));
        Assert.Contains("Bomb", Inserted("findweapon(\n  \"|\")"));
        Assert.Empty(Inserted("findweapon(\"a\nb|\")"));
    }

    [Fact]
    public void Plain_strings_offer_no_players()
    {
        // Corrected (final review, I3): Task 8 left the players online offered in any other string; only the first argument of a
        // finder offers names now, so a plain string offers nothing.
        Assert.Empty(Complete("x = \"ste|\";")!.Items);
        Assert.Empty(Complete("x = \"|\";")!.Items);
    }

    [Fact]
    public void Interactive_trigger_in_a_finder_string_offers_names_at_once()
    {
        Assert.Contains("Bomb", Complete("findweapon(\"|\")", trigger: CompletionTrigger.Interactive)!.Items.Select(item => item.InsertText));
        Assert.Contains("Bomb", Complete("findweapon(\"b|\")", trigger: CompletionTrigger.Interactive)!.Items.Select(item => item.InsertText));
    }

    [Fact]
    public void The_table_lists_every_finder_once()
    {
        Assert.Equal(
            [
                "addweapon", "copylevel", "findlevel", "findnpc", "findnpcbyname", "findplayer", "findplayer2", "findplayerbycommunityname",
                "findweapon", "findweaponnpc", "levelexists", "removeweapon", "savelevel", "setlevel2",
            ],
            FinderNames.Functions.Order(StringComparer.Ordinal));

        // Not a name: the guild finder takes a guild, the others take numbers.
        Assert.Null(FinderNames.ListFor("findplayersbyguild", isMemberCall: false));
        Assert.Null(FinderNames.ListFor("findplayerbyid", isMemberCall: false));
        Assert.Null(FinderNames.ListFor("findnpcbyid", isMemberCall: false));

        // A global finder is not a member of every object; the three functions of the player are members as well.
        Assert.Null(FinderNames.ListFor("findplayer", isMemberCall: true));
        Assert.Equal(FinderList.Weapons, FinderNames.ListFor("addweapon", isMemberCall: true));
        Assert.Equal(FinderList.Levels, FinderNames.ListFor("setlevel2", isMemberCall: true));
        Assert.Equal(FinderList.Players, FinderNames.ListFor("FINDPLAYER2", isMemberCall: false));
    }

    [Fact]
    public void A_broken_script_never_throws()
    {
        string[] broken =
        [
            "findweapon(\"|", "findweapon(\"|\n", "findweapon('|", "findweapon(\"\\|", "findweapon(\"\\\"|", "(\"|", "findweapon(//\n\"|",
            "findweapon(/* \"|", "\"|", "findweapon(\"😀|", "findweapon(\"\ud83d|\ude00\")", "@\"|",
        ];
        foreach (string textWithCaret in broken)
        {
            (string text, int caret) = Split(textWithCaret);
            var context = new IntelligenceContext(ScriptModel.Build(text), ApiDefinitionSet.BuiltInOnly, NoClassSource.Instance, Game);
            for (int at = -1; at <= text.Length + 1; at++)
            {
                CompletionResult? result = ScriptIntelligence.Complete(context, at, CompletionTrigger.UserRequested);
                if (result is not null)
                {
                    Assert.InRange(result.ReplaceStart, 0, text.Length);
                    Assert.InRange(result.ReplaceStart + result.ReplaceLength, 0, text.Length);
                }
            }

            Assert.InRange(caret, 0, text.Length);
        }
    }

    [Fact]
    public void A_very_long_list_is_bounded()
    {
        string[] weapons = Enumerable.Range(0, 200_000).Select(index => "weapon" + index).ToArray();
        CompletionResult result = Complete("findweapon(\"|\")", new Names(weapons: weapons))!;
        Assert.Equal(ScriptIntelligence.MaximumProposals, result.Items.Count);
    }

    [Fact]
    public void Later_arguments_and_plain_strings_offer_nothing_at_all()
    {
        // Not the players either: only the first argument of a finder is a name to offer.
        Assert.Empty(Inserted("findweapon(\"x\", \"Gr|\")"));
        Assert.Empty(Inserted("findplayer(\"x\", \"Gr|\")"));
        Assert.Empty(Inserted("echo(\"Gr|\")"));
        Assert.Empty(Inserted("temp.a = \"Gr|\";"));
        Assert.Contains("\u0047raal1234", Inserted("findplayer(\"Gr|\")"));
    }

    [Fact]
    public void Names_of_the_game_are_neither_ranked_nor_counted_by_use()
    {
        // Players and finder names are not names of a script: no use key, so nothing about accounts reaches the counts file.
        var usage = new CompletionUsage();
        usage.Record(CompletionUsage.KeyFor(string.Empty, "bow"));
        usage.Record(CompletionUsage.KeyFor(string.Empty, "bow"));
        (string text, int caret) = Split("findweapon(\"b|\")");
        var context = new IntelligenceContext(ScriptModel.Build(text), ApiDefinitionSet.BuiltInOnly, NoClassSource.Instance, Game, usage);
        CompletionItem[] weapons = ScriptIntelligence.Complete(context, caret, CompletionTrigger.UserRequested)!.Items.ToArray();
        Assert.Equal(["Bomb", "Bow"], weapons.Select(item => item.InsertText));
        Assert.All(weapons, item => Assert.Equal(string.Empty, item.UsageKey));

        (text, caret) = Split("findplayer(\"|\")");
        context = new IntelligenceContext(ScriptModel.Build(text), ApiDefinitionSet.BuiltInOnly, NoClassSource.Instance, Game, usage);
        CompletionItem[] players = ScriptIntelligence.Complete(context, caret, CompletionTrigger.UserRequested)!.Items.ToArray();
        Assert.NotEmpty(players);
        Assert.All(players, item => Assert.Equal(string.Empty, item.UsageKey));
    }
}
