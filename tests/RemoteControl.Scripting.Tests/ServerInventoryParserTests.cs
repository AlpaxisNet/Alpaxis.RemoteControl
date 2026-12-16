using ExtractServerTables;
using RemoteControl.Scripting.Server;

namespace RemoteControl.Scripting.Tests;

public sealed class ServerInventoryParserTests
{
    private const string Objects = """
        # Server-side GS2

        ## Counts (the server-side help)

        | Class | Entries |
        | --- | ---: |
        | TServerPlayer | 3 |

        ## TServerPlayer

        ### Not implemented (1), most used first

        | Member | Kind | Uses | Status | Help |
        | --- | --- | ---: | --- | --- |
        | `pause` | property | 17 | missing: the help does not say enough | boolean |

        ### Implemented (5)

        | Member | Kind | Uses | Table | Help |
        | --- | --- | ---: | --- | --- |
        | `account` | property (read only) | 5438 | GaniObj | string (read only) |
        | `addweapon(str)` | function | 2174 | ServerPlayer |  |
        | `ani` | property | 1154 | ServerPlayer | string - the current gani |
        | `callweapon(int, params...)` | function | 0 | ServerPlayer | returns object - calls a weapon |
        | `onNickChanges(str, str)` | event | 3 | event | event - nick changes: new and old nick name |

        ## TServerLevel

        ### Implemented (1)

        | Member | Kind | Uses | Table | Help |
        | --- | --- | ---: | --- | --- |
        | `width` | property (read only) | 268 | LevelObject | integer (read only) |

        ## The client's projection

        - TServerPlayer (38): `hearts`
        """;

    private const string VarClass = "T\u0047raalVar";

    private const string Inventory = $"""
        ## Missing globals, most used first

        | Name | Uses |
        | --- | ---: |
        | `eval` | 5 |

        ## Globals: every entry

        | Name | Kind | Status | Where / why | Uses | Scripts | Help |
        | --- | --- | --- | --- | ---: | ---: | --- |
        | `eval` | function | missing | the script compiler at run time | 5 | 5 | eval(string) |
        | `echo` | function | implemented | GameServerService.cs:550 | 6704 | 1772 | echo(str) |
        | `abs` | function | implemented | Math.cs:1 | 1 | 1 | abs(float) - returns float - the absolute value |
        | `allplayerscount` | variable | implemented | X.cs | 1 | 1 | allplayerscount - integer (read only) |
        | `onplayerkilled` | event | implemented | PlayerConnection.cs | 24 | 23 | onPlayerKilled(obj, obj) event - a player has been killed, parameters are the victim and killer |
        | `onfake` | function | implemented | PlayerConnection.cs | 24 | 23 | onFake(obj) |
        | `weathereffectsenabled` | variable | not server side | client only | 0 | 0 | weathereffectsenabled - boolean |

        ## {VarClass} members: every entry

        | Name | Kind | Status | Where / why | Uses | Scripts | Help |
        | --- | --- | --- | --- | ---: | ---: | --- |
        | `join` | function | implemented | Props.cs:237 | 6547 | 4609 | {VarClass}.join(str) - lets the object join a class |
        | `name` | variable | implemented | Props.cs:40 | 12781 | 3683 | {VarClass}.name - string |

        ## String methods: every entry

        | Name | Kind | Status | Where / why | Uses | Scripts | Help |
        | --- | --- | --- | --- | ---: | ---: | --- |
        | `charat` | function | implemented | OP_OBJ_CHARAT | 382 | 179 | string.charat(pos) |
        | `substring` | function | implemented | OP_OBJ_SUBSTR | 4197 | 1155 | string.substring(index[,length]) |
        | `gone` | function | missing | nowhere | 0 | 0 | string.gone(pos) |

        ## Array methods: every entry

        | Name | Kind | Status | Where / why | Uses | Scripts | Help |
        | --- | --- | --- | --- | ---: | ---: | --- |
        | `size` | function | implemented | OP_OBJ_SIZE | 11435 | 2902 | array.size() |

        ## The other classes of the help

        | Class | Server entries | Client entries |
        | --- | ---: | ---: |
        | `TServerPlayer` | 115 | 38 |
        | `TSocket` | 30 | 1 |
        """;

    [Fact]
    public void ParseObjects_reads_implemented_rows_only()
    {
        var members = ServerInventoryParser.ParseObjects(Objects);

        Assert.DoesNotContain(members, m => m.Name == "pause");
        var add = Assert.Single(members, m => m.Name == "addweapon");
        Assert.Equal("TServerPlayer", add.Receiver);
        Assert.Equal(ServerMemberKind.Function, add.Kind);
        Assert.Equal(["str"], add.Parameters);
        Assert.Equal(5, members.Count(m => m.Receiver == "TServerPlayer"));
        Assert.Equal("TServerLevel", Assert.Single(members, m => m.Name == "width").Receiver);
        Assert.DoesNotContain(members, m => m.Receiver == "Counts (the server-side help)");
    }

    [Fact]
    public void ParseObjects_reads_parameters_returns_and_help()
    {
        var members = ServerInventoryParser.ParseObjects(Objects);

        var call = Assert.Single(members, m => m.Name == "callweapon");
        Assert.Equal(["int", "params..."], call.Parameters);
        Assert.Equal("object", call.Returns);
        Assert.Equal("calls a weapon", call.Help);
        var ani = Assert.Single(members, m => m.Name == "ani");
        Assert.Equal(ServerMemberKind.Property, ani.Kind);
        Assert.Equal("string", ani.Returns);
        Assert.Equal("the current gani", ani.Help);
        Assert.Empty(Assert.Single(members, m => m.Name == "addweapon").Help);
    }

    [Fact]
    public void ParseObjects_reads_events_of_a_class()
    {
        var nick = Assert.Single(ServerInventoryParser.ParseObjects(Objects), m => m.Name == "onNickChanges");

        Assert.Equal(ServerMemberKind.Event, nick.Kind);
        Assert.Equal("TServerPlayer", nick.Receiver);
        Assert.Equal(["str", "str"], nick.Parameters);
        Assert.Equal("nick changes: new and old nick name", nick.Help);
    }

    [Fact]
    public void ParseObjects_marks_read_only_properties()
    {
        var members = ServerInventoryParser.ParseObjects(Objects);

        var account = Assert.Single(members, m => m.Name == "account");
        Assert.Equal(ServerMemberKind.ReadOnlyProperty, account.Kind);
        Assert.Equal("string", account.Returns);
        Assert.Empty(account.Parameters);
    }

    [Fact]
    public void ParseInventory_reads_globals_events_and_string_methods()
    {
        var members = ServerInventoryParser.ParseInventory(Inventory);

        var killed = Assert.Single(members, m => m.Name == "onPlayerKilled");
        Assert.Equal(ServerMemberKind.Event, killed.Kind);
        Assert.Equal("", killed.Receiver);
        Assert.Equal(["obj", "obj"], killed.Parameters);
        Assert.Equal("a player has been killed, parameters are the victim and killer", killed.Help);
        Assert.Equal(ServerMemberKind.Event, Assert.Single(members, m => m.Name == "onFake").Kind);

        var charat = Assert.Single(members, m => m.Name == "charat");
        Assert.Equal("string", charat.Receiver);
        Assert.Equal(ServerMemberKind.Function, charat.Kind);
        Assert.Equal(["pos"], charat.Parameters);
        Assert.Equal(["index", "length?"], Assert.Single(members, m => m.Name == "substring").Parameters);

        Assert.Equal("array", Assert.Single(members, m => m.Name == "size").Receiver);
        Assert.Equal(VarClass, Assert.Single(members, m => m.Name == "join").Receiver);
        Assert.Equal(["str"], Assert.Single(members, m => m.Name == "join").Parameters);
    }

    [Fact]
    public void ParseInventory_reads_returns_and_variables()
    {
        var members = ServerInventoryParser.ParseInventory(Inventory);

        var abs = Assert.Single(members, m => m.Name == "abs");
        Assert.Equal("float", abs.Returns);
        Assert.Equal("the absolute value", abs.Help);
        var count = Assert.Single(members, m => m.Name == "allplayerscount");
        Assert.Equal(ServerMemberKind.Variable, count.Kind);
        Assert.Equal("integer", count.Returns);
        Assert.Equal(ServerMemberKind.Variable, Assert.Single(members, m => m.Name == "name").Kind);
    }

    [Fact]
    public void ParseInventory_keeps_implemented_rows_only()
    {
        var members = ServerInventoryParser.ParseInventory(Inventory);

        Assert.DoesNotContain(members, m => m.Name is "eval" or "gone" or "weathereffectsenabled");
        Assert.Contains(members, m => m.Name == "echo" && m.Receiver == "");
    }

    [Fact]
    public void ParseOtherClasses_reads_the_class_table()
    {
        var classes = ServerInventoryParser.ParseOtherClasses(Inventory);

        Assert.Equal(2, classes.Count);
        Assert.Equal(new HelpClass("TSocket", 30, 1), classes[1]);
    }

    [Fact]
    public void Parsers_ignore_malformed_rows()
    {
        const string Broken = """
            ## TServerPlayer

            ### Implemented (3)

            | Member | Kind | Uses | Table | Help |
            | --- | --- | ---: | --- | --- |
            | `a` | function |
            | `` | function | 1 | T | x |
            | `b(` | function | 1 | T | x |
            | `c` | gadget | 1 | T | x |
            not a row
            | `d` | function | 1 | T | ok |

            ## Globals: every entry

            | Name | Kind | Status | Where / why | Uses | Scripts | Help |
            | --- | --- | --- | --- | ---: | ---: | --- |
            | `short` | function | implemented |
            | `bad` | function | implemented | w | 1 | 1 | bad(((  |
            | `fine` | function | implemented | w | 1 | 1 | fine(str) |

            ## The other classes of the help

            | Class | Server entries | Client entries |
            | --- | ---: | ---: |
            | `TSocket` | many | 1 |
            | `TOk` | 3 | 1 |
            """;

        var objects = ServerInventoryParser.ParseObjects(Broken);
        var inventory = ServerInventoryParser.ParseInventory(Broken);

        Assert.Equal(["d"], objects.Select(m => m.Name).ToArray());
        Assert.Equal(["bad", "fine"], inventory.Select(m => m.Name).ToArray());
        Assert.Equal(["TOk"], ServerInventoryParser.ParseOtherClasses(Broken).Select(c => c.Name).ToArray());
        Assert.Empty(ServerInventoryParser.ParseObjects(""));
        Assert.Empty(ServerInventoryParser.ParseInventory(""));
        Assert.Empty(ServerInventoryParser.ParseOtherClasses(""));
        Assert.Empty(ServerInventoryParser.ParseObjects(null!));
    }

    [Fact]
    public void ServerCatalog_has_known_members()
    {
        Assert.Contains(ServerCatalog.MembersOf("TServerPlayer"), m => m.Name == "account" && m.Kind == ServerMemberKind.ReadOnlyProperty);
        Assert.Contains(ServerCatalog.MembersOf("TServerNPC"), m => m.Name == "blockagain" && m.Kind == ServerMemberKind.Function);
        Assert.Contains(ServerCatalog.MembersOf("TServerLevel"), m => m.Name == "onwall");
        Assert.Contains(ServerCatalog.Globals, m => m.Name == "echo" && m.Receiver == "" && m.Parameters.SequenceEqual(["str"]));
        Assert.Contains(ServerCatalog.Events, m => m.Name == "onPlayerKilled");
        Assert.Contains(ServerCatalog.MembersOf("string"), m => m.Name == "charat");
        Assert.Contains(ServerCatalog.MembersOf("array"), m => m.Name == "size");
        Assert.Contains(ServerCatalog.MembersOf(VarClass), m => m.Name == "join");
        Assert.NotEmpty(ServerCatalog.SourceCommit);
    }

    [Fact]
    public void ServerCatalog_finds_receivers_ignoring_case()
    {
        Assert.Equal(ServerCatalog.MembersOf("TServerPlayer"), ServerCatalog.MembersOf("tserverplayer"));
        Assert.Empty(ServerCatalog.MembersOf("TNoSuchClass"));
        Assert.Empty(ServerCatalog.MembersOf(null!));
        Assert.Contains("TServerLevel", ServerCatalog.Receivers);
        Assert.DoesNotContain("", ServerCatalog.Receivers);
        Assert.All(ServerCatalog.Events, m => Assert.Equal(ServerMemberKind.Event, m.Kind));
        Assert.All(ServerCatalog.MembersOf("TServerPlayer"), m => Assert.Equal("TServerPlayer", m.Receiver));
    }
}
