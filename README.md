This is the Remote Control, rewritten in C#: one program for Windows and Linux to run a game server from.

<div align="center">

RC chat, players, accounts and bans, a file browser, sync with git backups, and a script editor over the NPC-Control: with the
Alpaxis list server built in, and any other network one setting away.

[Download](https://github.com/AlpaxisNet/RemoteControl/releases/latest) ·
[Sign in](#sign-in) ·
[What it does](#what-it-does) ·
[Script editor](#script-editor) ·
[Your files](#your-files) ·
[Build and test](#build-and-test) ·
[Extensions](docs/EXTENSIONS.md) ·
[MCP](docs/MCP.md)

<img src="docs/images/main-window.png" width="49%" alt="The main window of a server session: the picture header, the RC chat">
<img src="docs/images/script-editor.png" width="49%" alt="The script editor with highlighting and its find bar">

</div>

## What it is

Remote Control (RC) is the staff tool of game servers. This one is a complete rewrite in C# of
[GScript.RemoteControl](https://github.com/MorenoLand/GScript.RemoteControl) and
[GScript.RClib](https://github.com/MorenoLand/GScript.RClib): the same windows, options and files, on .NET 11 and Avalonia.

- **One program, nothing to install:** a single executable for Windows and Linux that signs in to several servers at once.
- **For the Alpaxis network, and any other:** the built-in list server is Alpaxis (`listserver.alpaxis.net`); add your own in the
  settings. An account's password only ever goes to the list server it was saved for.
- **Your files stay yours:** options, saved accounts and list-server profiles of the C++ version are read as they are.

## Get started

**Download** the program for your system from the [latest release](https://github.com/AlpaxisNet/RemoteControl/releases/latest),
put it anywhere and start it (on Linux make it executable first):

```bash
chmod +x RemoteControl && ./RemoteControl
```

To replace a built-in picture, sound or colour scheme, put a file of the same name in `images/`, `sounds/` or `language-specs/`
beside the program or in [your folder](#your-files) (the names are those under [assets/runtime](assets/runtime)). On Linux the
tray icon needs a StatusNotifier host (KDE has one; GNOME needs the AppIndicator extension).

### Sign in

<img src="docs/images/login.png" align="right" width="30%" alt="The login window">

The login window takes a nickname, an account and its password; accounts can be saved, encrypted, with their list server.

**List servers.** Alpaxis (`listserver.alpaxis.net`, port 14922) is built in. For another network, open the list-server settings
(the gear in the login window or the server list) and add its name, host and port.

**Direct mode** connects straight to a game server's host and port, without a list server.

Each server you join gets its own main window, and the tray icon lists them. Right-click servers in the tray menu to mark the
windows a click on the tray icon shows and hides together.

## What it does

<img src="docs/images/player-list.png" width="49%" alt="The player list with its tabs and status icons">
<img src="docs/images/file-browser.png" width="49%" alt="The file browser in its icon view">

| | |
| --- | --- |
| **Chat** | the RC chat, the NC chat, IRC channels and extension output in tabs; time stamps, alerts, mentions, command completion, find, a chat log |
| **Players** | the player list with other servers, guilds and channels; private and mass messages; attributes, rights, comments, accounts, warp, disconnect, reset; bans and their history |
| **Scripts** | weapons, classes, database NPCs and levels over the NC, in an editor with highlighting, live checking, completion, hover, formatting, find and replace; an external editor with upload on save |
| **Server settings** | server options, server flags and folder configuration |
| **Files** | a file browser as a list or icons, with previews: upload (also by drag and drop), download, rename, move, delete, edit |
| **Server Backup** | downloads every file the account may read into a folder; running it again fetches only what changed and never deletes anything |
| **Import Missing** | asks the server which files its levels and scripts name but it does not have, finds them in a local folder and uploads the ones you tick |
| **Sync and git backups** | keeps a local folder and the server's files, scripts and configuration in step, with git commits and pushes |
| **Extensions** | packages in an `extensions` folder that talk to the program in JSON lines ([docs/EXTENSIONS.md](docs/EXTENSIONS.md)) |
| **MCP** | `RemoteControl --mcp`: an MCP server through which an agent does what a user does, with approvals and backups; off until you switch it on ([docs/MCP.md](docs/MCP.md)) |
| **Looks** | thirteen themes, the classic picture header with your own pictures, colours and fonts |

Command line: `--debug` prints the log to standard error, `--packetlog` also every packet, `--mcp` runs the MCP server, `--headless`
runs without a window ([docs/MCP.md](docs/MCP.md#without-a-desktop)).

## Script editor

The editor knows the scope, the object and the classes a script imports or joins (with the constructor that `new Type(` calls in a
class brought by `import path.class_type;`, and the functions of the object it makes), which it reads from the server when it needs them,
and the members the game server really has ([docs/SERVER-TABLES.md](docs/SERVER-TABLES.md)). The constants a script declares
(`const NAME = value;`) are offered and described from their declaration on, never those of another script; a constant or an enum
is known only in the part of the script it is declared in (before or after `//#CLIENTSIDE`), as the server compiles them. Where it cannot tell, it offers
nothing rather than guess. Everything needs the option `lsp` ("LSP / autocomplete"); each part has a switch under Options > Script >
"Script intelligence", all on by default:

| Option (key) | What it does |
| --- | --- |
| `lspcontext` | completion by context: members after a dot, Gui blocks, `with` and `Class::` |
| `lspfinders` | names inside `findweapon`, `findplayer`, `findnpc` and `findlevel` |
| `lsphover`, `lspsignature` | hover and signature help by context |
| `lspclasses` | reading classes, weapons and NPCs from the server |
| `lsplivetext` | sharing the text of open windows between editors |
| `lspreferences` | warnings for missing classes and functions |
| `lspdefinition`, `lspusages` | go to definition (Ctrl+click, F12) and where it is used (Shift+F12) |
| `lspusageranking`, `lspdetails` | ranking completion by use, and the type and documentation beside suggestions |
| `lspparamhints` | inline parameter names in calls |

The suggestion list is compact, like the suggest widget of VS Code but in the colours of the editor theme: one line per proposal (a kind letter, the name with what you typed marked, the type and the scope, dim), twelve lines before it scrolls, and under it the signature and up to three lines of documentation of the selected one (`lspdetails`). It follows the editor zoom, and sits above the caret line when there is no room below.

Blocks and multi-line comments fold with a box in the margin and a line down to where they close, as in Notepad++ (off until you switch on `scriptfolding`, "Code folding", under Options > Script; Alt+0 folds all, Alt+Shift+0 opens all, Ctrl+Shift+[ and Ctrl+Shift+] fold and open the block at the caret).

## Your files

Everything of yours is in one folder: `%APPDATA%\Alpaxis\RC` on Windows, `~/.alpaxis/RC` on Linux. The folder of versions before 1.3.36
(`%LOCALAPPDATA%\GScriptRC`, `~/.config/GScriptRC`) is moved there on the first start.

| File or folder | What it is |
| --- | --- |
| `control2config.txt` | the options |
| `accounts.key`, `accounts.dat` | the saved accounts, encrypted (AES-256-GCM) with a key that never leaves this folder |
| `listservers.conf` | your own list servers |
| `logs/`, `PMs/` | the chat log, the program's log and `crash.log`; private-message history |
| `Downloads/`, `ExternalEditor/`, `cache/`, `extensions/` | downloads, the external editor's workspace, previews and editor data, your extensions |
| `mcp-audit.log`, `mcp-backups/`, `mcp-files/` | the MCP audit log, backups of what MCP tools replaced, and the MCP workspace |

## Build and test

You need the .NET 11 SDK.

| | Command |
| --- | --- |
| Build | `dotnet build RemoteControl.sln -c Release` |
| Test | `dotnet test RemoteControl.sln -c Release --no-build` |
| Packages | `scripts/publish.sh` or `scripts/publish.ps1`: `publish/RemoteControl` (Linux) and `publish/RemoteControl.exe` (Windows) |

GitHub Actions builds and tests every push on Linux and Windows and publishes every `v*` tag as a release with a signed
`update.json`, which the program checks at start (`checkforupdates=false` turns that off).

## Repository

| Path | What it is |
| --- | --- |
| [`src/RemoteControl.Protocol`](src/RemoteControl.Protocol) | the network: list server, RC and NC connections, file transfers |
| [`src/RemoteControl.Core`](src/RemoteControl.Core) | options, saved accounts, list-server profiles, paths |
| [`src/RemoteControl.Scripting`](src/RemoteControl.Scripting) | the script language: checking, formatting, completion, highlighting |
| [`src/RemoteControl.Extensions`](src/RemoteControl.Extensions), [`src/RemoteControl.Sync`](src/RemoteControl.Sync) | extensions and the MCP server; sync and git backups |
| [`src/RemoteControl.Ui.*`](src) | the windows, one library per group |
| [`src/RemoteControl.App`](src/RemoteControl.App) | the program: start-up, sessions, the tray icon, the MCP host |
| [`tests/`](tests) | one test project per library |
| [`assets/runtime`](assets/runtime) | pictures, sounds, fonts and default options built into the program |

## Documentation

- [docs/EXTENSIONS.md](docs/EXTENSIONS.md): writing and packaging extensions
- [docs/MCP.md](docs/MCP.md): the MCP server, its permissions and tools
- [docs/SERVER-TABLES.md](docs/SERVER-TABLES.md): what the script editor knows of the game server's objects

## Credits

- A rewrite of **[GScript.RemoteControl](https://github.com/MorenoLand/GScript.RemoteControl)** and
  **[GScript.RClib](https://github.com/MorenoLand/GScript.RClib)** by MorenoLand.
- Built with [.NET](https://dotnet.microsoft.com), [Avalonia](https://avaloniaui.net),
  [AvaloniaEdit](https://github.com/AvaloniaUI/AvaloniaEdit) and [SharpZipLib](https://github.com/icsharpcode/SharpZipLib).

## License

The source code is MIT licensed ([LICENSE](LICENSE)). The artwork, logos and other supplied runtime assets in `assets/runtime`
remain the property of their respective owners.
