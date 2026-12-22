# Server tables

The script editor's contextual completion, hover and checks know what the game server really has. The tables are C# data in
`src/RemoteControl.Scripting/Server/ServerCatalog.Data.g.cs`, written by `tools/ExtractServerTables` from the script inventory of the
game server (`Alpaxis.Suite`, `server/docs/gs2-serverside-objects.md` and `gs2-serverside.md`). Nothing in the build or the tests needs the Suite.

- Alpaxis.Suite commit: `5ea1a78508b748798a283f2ecd2c4e73a48f4d24`
- Regenerate (against a Suite checkout on `main`; the tool only reads it):

```bash
dotnet run --project tools/ExtractServerTables -- <Alpaxis.Suite checkout> src/RemoteControl.Scripting/Server/ServerCatalog.Data.g.cs docs/SERVER-TABLES.md
```

Only what the inventory marks `implemented` is listed. A parameter written in square brackets in the help is optional and ends with `?`.
A name is spelled as the help spells it (`onPlayerKilled`, not the lower-case column). A note in the objects table's `Table` column after a
semicolon (what the server does less than the original) is appended to the help in parentheses.

## Members per receiver

| Receiver | Functions | Properties | Read only | Variables | Events | Total |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `TServerPlayer` | 35 | 45 | 25 | 0 | 4 | 109 |
| `TServerNPC` | 52 | 33 | 7 | 0 | 0 | 92 |
| `TServerLevel` | 24 | 2 | 7 | 0 | 0 | 33 |
| (globals and events) | 230 | 0 | 0 | 4 | 7 | 241 |
| `TGraalVar` | 45 | 0 | 0 | 8 | 0 | 53 |
| `string` | 12 | 0 | 0 | 0 | 0 | 12 |
| `array` | 10 | 0 | 0 | 0 | 0 | 10 |

Total: 550 members, 11 of them events.

## Coverage gaps

The classes the server's help names (the section "The other classes of the help"), and whether the tables have members for them. A class
without members is one the extraction cannot describe: the server has no object for it, or its inventory has no member table. A script that uses
such an object gets no member completion for it (and no diagnostic about it).

Classes of the help with members: `TServerPlayer`, `TServerNPC`, `TServerLevel`.

Classes of the help with no member in the tables:

| Class | Server entries | Client entries |
| --- | ---: | ---: |
| `GuiControlProfile` | 52 | 0 |
| `TSocket` | 30 | 1 |
| `TBilliardCalculation` | 27 | 0 |
| `TDrawingPanel` | 27 | 2 |
| `THTTPRequest` | 18 | 0 |
| `TTileImageMap` | 18 | 0 |
| `TBilliardBall` | 11 | 0 |
| `TCURLRequest` | 10 | 0 |
| `TProjectile` | 10 | 3 |
| `TTileLayer` | 9 | 0 |
| `TTileMapObject` | 9 | 0 |
| `THTTPServer` | 8 | 0 |
| `TTileMap` | 8 | 0 |
| `TTileAnimation` | 7 | 0 |
| `TCallStackEntry` | 5 | 0 |
| `TGaniObject` | 4 | 30 |
| `TSQLRequest` | 4 | 0 |
| `MRandomGenerator` | 3 | 1 |
| `TServerSign` | 3 | 0 |
| `TTileSprite` | 3 | 0 |
| `TTilesLayer` | 3 | 8 |
| `TGraalSocket` | 2 | 0 |
| `object` | 2 | 0 |
| `TStaticVar` | 1 | 0 |
| `TTileMapLayer` | 1 | 0 |

## Names inside the finders

With the caret inside the first string of one of these calls, the editor offers the names of the game from the session's lists
(`src/RemoteControl.Scripting/Intelligence/FinderNames.cs`). The list is a survey of the globals of `gs2-serverside.md`: the functions that find
or act on a weapon, a player, an NPC or a level by name. A call on an object (`obj.findplayer("...")`) is a function of that object, so only the
members of `TServerPlayer` marked "also as a member" count that way.

| Function | Names offered | Also as a member |
| --- | --- | --- |
| `findplayer`, `findplayer2`, `findplayerbycommunityname` | players online (account, nick, community name) | no |
| `findweapon`, `findweaponnpc` | weapons | no |
| `addweapon`, `removeweapon` | weapons | yes |
| `findnpc`, `findnpcbyname` | NPCs | no |
| `findlevel`, `levelexists`, `savelevel`, `copylevel` (first argument) | levels | no |
| `setlevel2` (first argument) | levels | yes |

`findnpcbyname` is not in the inventory (the server registers `findnpcbyid` and `findnpc`); it stays because the editor has always typed it as a
finder. Looked at and left out: `findplayerbyid`, `findnpcbyid`, `callnpc`, `callweapon`, `attachplayertoobj` take numbers; `findplayersbyguild`,
`addguildmember`, `removeguild`, `removeguildmember`, `getguildnick` take guild names (and `findplayersbyguild` returns a list of players, not a player);
`getplayerindex(str)` has no help text that says what the string is; `deletelevel` deletes "a level or other file", so a level name would mislead;
`player.findweapon` finds among the weapons the player has, not among the weapons of the server.

## What the extraction cannot see

- Members created at run time (`this.x = 1;`, `getdynamicvarnames()`): they stay dynamic and are completed only from the script.
- Members the inventory lists as missing, as needing a subsystem or as client side only: they are not in the tables.
- The members of the classes in the gap table above, and the sides (server or client) of the events other than the globals' events.

## What the tables do not come from

Two more files hold what the inventory does not list, both written by hand from the Alpaxis documentation and regenerated with it:

- `ServerCatalog.Alpaxis.g.cs`: the server-side additions of `docs/scripting/GSX-Server.md` of the Suite (`findrc`, `getmemstats`, `onRemoteControlLogin`, voice chat on the player, `TDiscordBot`, `TDiscordRequest`).
- `ApiDefinition.Alpaxis.g.cs`: the client-side additions the API source does not list yet (gamepads, voice chat and recognition, shaders, lights, particle systems, `GuiHtmlCtrl`, Graal3D), taken from `docs/graalscript` of Nullborne.GScriptDocs. The API source's own entry wins when it has one.

Four more hold what the Alpaxis client and server register in code, read from Alpaxis.Suite (the commit is in the file or its comment):

- `ClientCatalog.Data.cs`: the client's objects: `TPlayer` (what `player` is there), `TServerPlayer` (the other players), `TServerNPC`, `TServerWeapon`, `TServerLevel` and what a level holds, the Gui controls and what they return (rows, tree nodes, animations), `THTTPRequest`, `TDrawingPanel`, `TTileMap` with its parts, `TSocket`, `TParticleEmitter` and `TParticleModifier`.
- `ShowImageCatalog.cs`: `TShowImg`, what `findimg` and the show functions return.
- `ServerCatalog.Socket.cs`: the server's `TSocket`.
- `ServerCatalog.Requests.cs`: the server's `THTTPRequest`, `TCURLRequest`, `TSQLRequest` and `TDrawingPanel`.

`ObjectTypes.cs` says which object a function, a list or a member gives where the help only says "object" (`level.players` holds players, `putnpc2` returns an NPC).
