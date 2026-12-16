This is the Graal Remote Control, rewritten in C#: one program for Windows and Linux to run a game server from.

<div align="center">

RC chat, players, accounts and bans, a file browser, sync with git backups, and a script editor over the NPC-Control: with the
Alpaxis list server built in, and any other network one setting away.

[Download](https://github.com/AlpaxisNet/RemoteControl/releases/latest) ·
[Sign in](#sign-in) ·
[What it does](#what-it-does) ·
[Script editor](#what-the-script-editor-does-now) ·
[Your files](#your-files) ·
[Build and test](#build-and-test) ·
[Extensions](docs/EXTENSIONS.md) ·
[MCP](docs/MCP.md) ·
[For contributors](AGENTS.md)

<img src="docs/images/main-window.png" width="49%" alt="The main window of a server session: the picture header, the RC chat">
<img src="docs/images/script-editor.png" width="49%" alt="The script editor with highlighting and its find bar">

</div>

## What it is

Remote Control (RC) is the staff tool of Graal Online style game servers. This one is a complete rewrite in C# of
[GScript.RemoteControl](https://github.com/MorenoLand/GScript.RemoteControl), a C++/GTK3 client, and of the C library it stood on,
[GScript.RClib](https://github.com/MorenoLand/GScript.RClib). The windows, the options and the files are the ones its users know;
what changed is underneath:

- **One program, nothing to install.** .NET 11 and Avalonia instead of GTK3: a single executable with .NET inside, for Windows and
  Linux, that signs in to several servers at once.
- **Built not to crash.** The C++ crashed at random, and a review found why: network sends without a lock, events delivered to
  windows that were gone, a connection used after it was freed, packets trusted to be well formed, slow work on the
  user-interface thread. The rewrite is built on eight rules that rule each of these out ([AGENTS.md](AGENTS.md)), and it is
  tested: every window runs in tests without a screen.
- **For the Alpaxis network, and any other.** The built-in list server is Alpaxis (`listserver.alpaxis.net`); your own list
  servers are added in the settings, and an account's password only ever goes to the list server it was saved for.
- **Your files stay yours.** Options, saved accounts and list-server profiles of the C++ version are read as they are.

| | |
| --- | --- |
| Code | about 79,000 lines of documented C# in 15 projects, 39,000 lines of tests |
| Tests | **2,251** on Windows, all without a network, a screen or the user's files (some more run only on Linux, or only on Windows); two more run on request against a test network of your own |
| Systems | Windows 10 and 11 (x64), Linux (x64, X11 or XWayland); packages built by GitHub Actions on every tag |
| Network | the list server, the RC and NC connections and their file transfers in managed code; tried live against an Alpaxis network |

## Get started

**Download** the program for your system from the [latest release](https://github.com/AlpaxisNet/RemoteControl/releases/latest),
put it anywhere and start it (on Linux make it executable first):

```bash
chmod +x RemoteControl-1.3.16-linux-x64 && ./RemoteControl-1.3.16-linux-x64
```

The download is one program file that unpacks its libraries, pictures, sounds, fonts, language files and default options into a
temporary folder when it starts. The options are saved as `control2config.txt` in [your folder](#your-files).

To replace a built-in file, make the folder beside the program or in [your folder](#your-files) and give your file the same name
(the one beside the program wins when both have it):

| Folder | Replaces |
| --- | --- |
| `images/` | pictures and icons, such as `images/rc_background.png` |
| `sounds/` | sounds |
| `language-specs/` | the editor colour schemes, such as `language-specs/nord.xml` |

The names are those under [assets/runtime](assets/runtime). Files you don't replace stay built in; restart the program after a
change. The pictures most often replaced:

| File in `images/` | Is |
| --- | --- |
| `rc_icons.png` | the graphical-menu buttons: one sheet of square pictures in two rows (normal on top, pressed below), the first column left empty, in the order accounts, class list, data blocks, file browser, folder options, GUI scripts, help, level list, local NPCs, NPC list, options, player list, server flags, server options, to all, weapon list. The sheet may be drawn with separator lines: when its top-left pixel is a solid colour that fills the whole first column and the first row, every run of other pixels between such lines is one picture (the built-in sheet is 562 by 67 with 1-pixel green lines around 32 by 32 pictures); a sheet without lines is read as 32 by 32 pictures from the corner |
| `rc_background.png` | the picture behind the graphical menu |
| `rcicon.png` | the application and window icon |
| `rcicon_*.png`, `pmicon_*.png`, `plisticon*.png` | the player-list rank, private-message and status icons |
| `rcfiles_*.png` | the file-type icons of the file browser |

Buttons added by an [extension](docs/EXTENSIONS.md#plugin-dlls) bring their own picture and are not part of `rc_icons.png`. On Linux it needs what every
desktop has: X11 (or XWayland), fontconfig and a font; the tray icon needs a StatusNotifier host (KDE has one, GNOME needs the
AppIndicator extension that Ubuntu ships).

### Sign in

<img src="docs/images/login.png" align="right" width="30%" alt="The login window">

The login window takes a nickname, an account and its password. Accounts can be saved (encrypted, in your user folder) together
with the list server they belong to.

**List servers.** A list server is where accounts are checked and where the server list comes from. One is built in: **Alpaxis**
(`listserver.alpaxis.net`, port 14922). It is always there and cannot be changed. For another network, open the list-server
settings (the gear in the login window or in the server list) and add its name, host and port; your own entries can be edited,
reordered and removed. If an account was saved for a list server that is no longer among your profiles, the program asks which
one to use before it sends anything.

**Direct mode** connects an account straight to a game server's host and port, without a list server.

Each server you join gets a main window of its own, and the tray icon lists them. Closing a main window hides it when there is a
tray icon (the session stays signed in) and asks before signing out when there is none.

## What it does

<img src="docs/images/player-list.png" width="49%" alt="The player list with its tabs and status icons">
<img src="docs/images/file-browser.png" width="49%" alt="The file browser in its icon view">

| | |
| --- | --- |
| **Chat** | the RC chat, the NC chat, IRC channels and extension output in tabs; time stamps, alerts, emotes, links, `@mention` and command completion, a find bar, a chat log file |
| **Players** | the player list with other servers, guilds and channels; private and mass messages with history; attributes, rights, comments, account, profile, warp, disconnect, reset; bans in the old and the new form with their history; the accounts list |
| **Scripts** | weapons, classes, database NPCs and levels over the NC; an editor with highlighting, live checking, completion, hover and signature help that know the scope, the object and the classes a script imports or joins ([what the editor does now](#what-the-script-editor-does-now)), formatting, find and replace, a minimap; an external editor with upload on save. An editor counts as saved only when the text really went to the server, and closing one with changes asks |
| **Server settings** | server options, server flags and folder configuration as text |
| **Files** | a file browser as a list or as icons, with previews: upload (also by dropping files from the file manager, on Windows and on Linux), download, rename, move, delete, edit, open with the desktop's program and upload again when the file changes |
| **Server Backup** | Files → Server Backup downloads every file the account may read into a folder of your choice, in the server's folders (`levels/start.nw` goes to `levels/start.nw`); running it again fetches only what changed, keeps the earlier copy of a changed file in `.earlier-copies/`, and never deletes anything |
| **Import Missing** | Files → Import Missing (also a button in the file browser) asks the server which files its levels, NPCs, weapons, classes and animations name and it does not have, together with the server folder each belongs in, looks for files of those names under a folder of your computer (such as your UGD) in every subfolder, and lists them: the kind of file, where it is used, the server's folder, the local file and why a row is not ticked. Where several local files have the name, the one in a folder named like the kind (`heads`, `images`, ...) is chosen and "Other file..." picks another. After you confirm how many files and how many bytes go to which server, the ticked files are uploaded one after the other, each with the server's answer in its row. It needs a game server that knows the request (the server answers "searching" at once; a server that gives no answer of any kind within 60 seconds is taken not to know it, and the window says so; after "searching" it waits for the result however long the search takes, until you click Cancel or the connection ends), the right to update levels, and a folder right with `w` for each folder it uploads into (a right that ends in a slash, such as `rw world/heads/`, covers every file of that folder; a server that names no upload limit is not checked against one). Only one request runs at a time for a connection. It uploads only what you ticked and confirmed, and only files the server reported missing when it was asked: a file of that name that appeared on the server in the meantime would be replaced. If the server does not answer three uploads in a row, the run is ended and the window says so. It guesses no name that a script builds while it runs (`"head" @ id @ ".png"`): the server leaves those out, so they are not listed. While Import Missing searches or uploads, a server backup and a sync started by hand are refused with a sentence (and Import Missing is refused while one runs): a backup shares Import Missing's view of the file transfer, and a sync shares the one folder the server keeps for the connection. A sync that starts by itself (the option `syncenabled`) uses its own view and changes the folder before every transfer, and Import Missing takes a message of the server only when it names the file and folder it just sent, so such a pass may run beside it. The folder you searched is remembered in the option `importmissingfolder` |
| **Sync and git backups** | keeps a local folder and the server's files, scripts and configuration in step, one way or both, with exclusions, conflicts that lose nothing, deletions only with permission, and git commits and pushes |
| **Extensions** | packages in an `extensions` folder that run beside the program and talk to it in JSON lines ([docs/EXTENSIONS.md](docs/EXTENSIONS.md)) |
| **MCP** | `RemoteControl --mcp` is an MCP server over standard input and output through which an agent does what a user does, on every server the program is signed in to: weapons, classes and NPCs read, searched, checked and written; server files edited raw; players, accounts, rights and bans; messages, RC and NC commands; server options, flags and folders; scripts and files copied from one server to another, or exported into a local folder and imported back. Every change can wait for your approval (or, with the option `mcpbypass`, none does) and leaves a backup of what it replaced; the script API of api.gscript.dev is built in. Off until you switch it on ([docs/MCP.md](docs/MCP.md)) |
| **Looks** | thirteen themes, the classic picture header with your own pictures and background (animated WebP and GIF too), colours and fonts in the options |

Command line: `--debug` prints the program's log to standard error, `--packetlog` also prints every packet, `--mcp`
(`--mcp-instance N`) runs the MCP server, `--headless` runs the program with no window on the desktop and no display needed, for
MCP clients to drive ([docs/MCP.md](docs/MCP.md#without-a-desktop)).

## What the script editor does now

The editor of weapons, classes and database NPCs reads the script in front of it, the tables of what the game server really has
([docs/SERVER-TABLES.md](docs/SERVER-TABLES.md)) and the classes the script imports or joins, which it reads from the server when it
needs them. Where it cannot tell, it offers and says nothing rather than guess, and it falls back to what the editor did before.
Everything below needs the master option `lsp` ("LSP / autocomplete"), and each part has a switch of its own
([the twelve switches](#the-twelve-switches)).

- **Completion by context.** After `temp.`, `this.`, `thiso.`, `player.`, `client.`, `server.` and the other scopes, the members that
  scope has; after a variable whose kind it can follow (`new X`, `findplayer(...)`, `findnpc(...)`, `findweapon(...)`,
  `findlevel(...)`, a copy of another member), the members of that kind; inside `new GuiWindowCtrl() { ... }` the members every
  control has (`GuiControl`: `extent`, `profile`, `visible`...) and those the script API lists for that control; inside `with (expr) { ... }` the members of `expr`; after `function` the events;
  after `new` what can be made; after `Class::` the public functions of the class. Typing a `.` (or `::`) opens the list by itself (in a
  script longer than 16 Ki characters, a moment later, when the background analysis has read it, if the caret is still there),
  and when the editor does not know the object it shows nothing instead of every name. The list holds up to 150 rows; each shows its
  kind, its type and its documentation (a JSDoc comment for a function of a script, the server's help for a member of the game).
- **Names inside the finders.** With the caret inside the first string of `findweapon(`, `findplayer(`, `findnpc(`, `findlevel(`
  (and the other functions of the table in [docs/SERVER-TABLES.md](docs/SERVER-TABLES.md#names-inside-the-finders)), the editor offers
  the weapons, the players online, the NPCs or the levels from the lists the session already holds. Only the first argument is
  offered; nothing is offered for a second one, nor inside any other string (the players online are no longer offered in a plain
  string). These names are not ranked or counted by use.
- **Hover and signature help by context.** Both show the signature, the kind, the side and the JSDoc of a function wherever it comes
  from: the script, a class it imports or joins, `Class::f`, a method of an object whose kind is known, the server's tables or the
  script API. Signature help survives brackets and nested calls in the arguments. The hover on the name of a class says that it
  exists and cannot be read (only when the class list holds the name; otherwise only that its script cannot be read), or that it
  does not exist, when that is what is known. Both are drawn in the editor's syntax colours:
  the signature as coloured code with the kind as a badge, dimmed labels, coloured parameters and types, and the example highlighted.
- **Classes read from the server, on demand.** `import Name`, `join("Name")` and `Name::function(` make the editor
  ask the server for that class's script (at most three requests at a time, up to five seconds each) and offer its functions, and
  those of the classes it imports and joins in turn (at most four levels, 64 classes). `import` and `Class::` bring the public
  functions, `join` all of them. `new Name(` is no class: the server's `new` makes an object of a type of the game, a profile or a
  global template, so after `new` only the Gui controls and the classes of the script API are offered, and no function of a class
  is shown as a constructor (a hover or F12 on the name still says what is known of a class of that name). A class the account cannot read, that does not exist, that does not answer in time,
  that does not parse or that is too large is silently ignored: nothing is offered from it, nothing is reported, nothing waits.
  The server gives no answer for "no right" or "no such class", so silence is never taken as "missing". If the account's own rights
  say `NPC-Control=0` ([getmyrights](#what-is-different-from-the-c-version)), the editor does not even ask.
- **Live text of open windows.** A weapon, a class or an NPC script open in an editor window is read by the other editors from the
  window's text, saved or not, a moment after each edit, and the editors that use it update their lists and warnings. The editor
  never requests a script that is open in a window.
- **Reference warnings.** Yellow warnings, which never stop a save, for a class that an `import`, a `join("...")` or a `Class::f(`
  names and the server's class list does not have (`No class named "X".`), for a class that was read but is written in another case
  than the server's (the message gives the server's spelling), and for `Class::f(` when the class was read in full, with everything
  it imports and joins, and has no function `f` (`Class "X" has no function "f".`): like the server, `Class::f(` finds any function
  of the class, public or not, and of the classes it joins. Never warned: anything at all until the server's class list has arrived;
  a class that is loading, cannot be read or whose text has not been read; a class whose script the editor could not read whole (a
  failure, or 20,000 functions, the most it keeps); a walk that met an unknown class or hit a limit; a name that looks like a path;
  `this::`, `super::` and the other scopes before `::`; `new Name(` (the server's `new` makes an object of a type of the game, a
  profile or a global template, never an object of a class, so it says nothing about the class list); a script of 1 MiB or more. At
  most 200 warnings per script. The warnings follow the class list and the texts as they change, also the live text of an open class
  window. With these warnings on, the older note on every `join("...")` ("availability depends on the connected server") is no
  longer given (the warnings say whether the class is there); with them off it is, as before.
- **Go to definition: Ctrl+click and F12.** On the name of a class, or of a function, an enum or another
  symbol of this script, of a class, or of a weapon or NPC that a finder returned. Holding Ctrl over a name that can be followed
  underlines it in the link colour of the theme and shows the hand pointer (only once the script has been analysed, and not for a
  script of 1 MiB or more); the underline goes when Ctrl is released, the pointer leaves, the window loses the focus, or the text
  changes or scrolls. In the same script the caret moves; in another one that script opens in its editor window with the
  place selected (or comes forward when it is open). A class that is missing, unreadable or still being read opens nothing and the
  status line of the editor says why.
- **Where it is used: Shift+F12.** The places that use a function, a class or a member, one row per use (`script:line  text`), in the
  scripts open in windows and the classes the editor has read so far, and the list says so ("Open scripts and classes read so far
  only."). It is not a search of the whole server. Enter or a click goes to the place.
- **Completion ranked by use.** Among suggestions that match equally well, what you pick most and most recently comes first. The
  counts are kept in `completion-usage.json` in the editor cache folder (`cache/editors/` in [your folder](#your-files)): names only
  (`player.account`, `util.show`), never the text of a script or a class nor the names of players, weapons, NPCs or levels, at most 5,000 names, an old use weighing half after 100
  other picks; it is written whole when an editor window closes. A file that is not a table of counts is renamed aside and the counts start
  again; a file that cannot be read at all (locked, no access) is left as it is, the counts start empty and the file is not written
  over until the program runs again.
- **Inline parameter names.** Before each argument of a call the editor can resolve it shows the name of the parameter
  (`echo(` shows `text:`), like the parameter hints of an IDE. A parameter declared with a prefix shows the name after it
  (`function check(temp.pl, temp.weaponName)` shows `pl:` and `weaponName:`; signature help still shows the parameter as declared).
  Nothing is shown when the argument is only a name, or a chain of names, whose last name is the parameter's (`pl`, `temp.pl`,
  `this.pl` for `pl`), for arguments past the parameters, for a bare `..` or `…` of a function of the API (it names no parameter),
  or for a call of a class that cannot be read. The server's tables and the
  script API name some parameters by their type (`str`, `float`, `int`, `obj`, `object`, `bool`, `array`, `var`): those are left out,
  while a function of a script, a class, a weapon or an NPC always shows its own parameter names.
- **The older checks of the editor.** The yellow arity warning (`f() expects 2 argument(s), got 3`) takes a parameter written
  `..`, `...` or `…` (as in `format(string, ..)`) as any number of arguments, and when one name has several definitions (the
  built-in table, the API, a member of a Gui class such as `GuiContextMenuCtrl.addrow(int, str)` beside `addrow(int)`, the
  server's tables) it accepts every count one of them accepts. Inside the body of `with (object) { ... }` a bare name may be a
  member of the object, so there it gives neither "Likely implicit variable" nor an arity warning.
- **Class texts stay in memory.** The classes the editor reads are kept in memory only, for the session they were read from, and
  never written to disk. The only file this feature writes is `completion-usage.json`.

### The twelve switches

Options > Script > "Script intelligence", all on by default; the whole group follows the master `lsp` ("LSP / autocomplete") and is
unavailable while that is off. A key missing from an old `control2config.txt` takes its default, `true`. Each switch turns off only its
own part; the others, and the editor's older behaviour, stay.

| Option (key) | Turning it off |
| --- | --- |
| Completion by context (`lspcontext`) | the older completion: no members after a dot, no Gui blocks, `with` or `Class::`; the names inside the finders and the ranking go with it, because they are read through the context |
| Names in `findweapon`, `findplayer`, `findnpc`, `findlevel` (`lspfinders`) | the names inside the finders: only the player finders (`findplayer` and the like) still offer the players online |
| Hover by context (`lsphover`) | the older hover, without the context |
| Signature help by context (`lspsignature`) | the older signature help |
| Read classes, weapons and NPCs from the server (`lspclasses`) | the editor has no class source at all: nothing is requested, prefetched or listened for, so no functions of classes, no reference warnings (they need the classes), and no classes among the places of Shift+F12 |
| Share live text of open windows between editors (`lsplivetext`) | the window publishes no text: other editors see nothing of a class open in it (they do not get the server's text of it either) |
| Reference warnings (`lspreferences`) | no warnings about classes and their functions |
| Go to definition, Ctrl+click and F12 (`lspdefinition`) | F12 is not taken and Ctrl+click does what it did |
| Where it is used, Shift+F12 (`lspusages`) | Shift+F12 does nothing |
| Rank completion by use (`lspusageranking`) | no ranking and nothing is recorded |
| Type and documentation beside suggestions (`lspdetails`) | the list shows the kind, the label and the scope only, and no preview strip |
| Inline parameter names (`lspparamhints`) | no parameter names in calls |

### Deliberately left out, and limits

- **Run-time and server-side gaps.** Members made at run time (`this.x = 1;`, `getdynamicvarnames()`) stay dynamic and are completed
  only from the script. The tables have no members for the classes in the "Coverage gaps" of [docs/SERVER-TABLES.md](docs/SERVER-TABLES.md)
  (`TSocket`, `TProjectile`, the tile classes, ...): no completion for them and no warning. A user class named like an engine type
  (`TStaticVar`) is not checked after `new`.
- **The last assignment wins.** `temp.p = findplayer(x); temp.p = temp.p.account;` leaves `temp.p` with no known kind: the editor
  loses a completion rather than offer a wrong one.
- **Only the classes a script names are read.** There is no list of every class by its functions, no rename, no outline and no
  search of the whole server.
- **A class list a moment old.** When a class is added on the server, the editor learns it with the next class list, about half a
  second later; until then a reference to it may still be warned as missing (the warning goes by itself).
- **A weapon created on the server by someone else after the list arrived is not known** until the weapon list is read again.
  Only classes are checked against the server's list, so nothing is warned: the weapon just has no hover and no definition.
- **Class limits.** At most 200 scripts are held (the least recently used is dropped), a text of more than 512 KiB (as UTF-8) from the
  server is not read, a script that gets no answer is not asked again for five minutes, and a walk through the classes a class imports and joins stops at four levels, 64 classes
  or 20,000 functions and is then read only in part (a limit is never taken as proof that something is missing).
- **Large scripts.** A script of 1 MiB or more is not analysed at all: no context, no warnings, no hints, no definitions. In a
  script of more than 16,384 characters, completion while typing, hover and signature help, and in one of more than 131,072
  characters also Ctrl+Space, F12 and Shift+F12, wait for the analysis in the background and use the older completion meanwhile
  (F12 says "The script is still being analysed; try again in a moment.").
- **Inline hints have a budget.** At most 2,000 hints per script, the calls after them get none; finding the receiver of a member call
  (`obj.f(`, `Class::f(`) in a very long function costs part of a budget of 16 million characters and 8,000 calls, so the member
  calls late in an enormous function get no hint.
- **With `lsplivetext` off,** other editors see nothing from a class that is open in a window, and F12 and completion from another
  editor may not know the changes made there.
- **The tables are a copy.** The editor's tables come from the game server's source at a pinned commit, not from the server you are
  signed in to ([docs/SERVER-TABLES.md](docs/SERVER-TABLES.md)): a newer or older server may have more or fewer members.

## Your files

Everything of yours is in one folder: `%LOCALAPPDATA%\GScriptRC` on Windows, `~/.config/GScriptRC` on Linux (`XDG_CONFIG_HOME` is
honoured). The folder keeps the name the C++ version used, so its users find their accounts and settings where they left them.

| File or folder | What it is |
| --- | --- |
| `control2config.txt` | the options (`key=value`); the first start writes the defaults |
| `accounts.key`, `accounts.dat` | the saved accounts, encrypted (AES-256-GCM) with a key that never leaves this folder |
| `listservers.conf` | your own list servers (`name<TAB>host<TAB>port`); Alpaxis is built in and not in this file |
| `logs/` | the chat log (when switched on), the program's log and `crash.log` |
| `PMs/` | private-message history, one file per account |
| `Downloads/`, `ExternalEditor/`, `cache/`, `extensions/` | downloaded files, the external editor's workspace, previews and editor data (`cache/editors/completion-usage.json` is how often you picked each completion, names only; the texts of classes read from a server are never written to disk), your extensions |
| `mcp-audit.log`, `mcp-backups/`, `mcp-files/` | the MCP audit log, the previous version of everything MCP tools overwrote or deleted on a server, and the MCP workspace (local folders for `rc_export` and `rc_import`) |

A file the program cannot read is never overwritten: it is kept, and you are told.

## Build and test

You need the .NET 11 SDK and nothing else.

| | Command |
| --- | --- |
| Build | `dotnet build RemoteControl.sln -c Release` (0 warnings; warnings are errors) |
| Test | `dotnet test RemoteControl.sln -c Release --no-build` |
| Packages | `scripts/publish.sh` (Linux, macOS, Git Bash) or `scripts/publish.ps1` (Windows): `bin/<system>/` and `publish/RemoteControl-<version>-<system>` for each of `linux-x64` and `win-x64`; name other systems as arguments |

The tests need no network, no screen and none of your files: the window tests draw into memory, and a test can never start a
browser or any other program on your desktop. Two tests talk to a real network and run only when you name one
(`RC_LIVE_LISTSERVER=host:port`, `RC_LIVE_ACCOUNT`, `RC_LIVE_PASSWORD_FILE`, optionally `RC_LIVE_SERVER`): use a test network of
your own. GitHub Actions builds and tests every push on Linux and Windows ([build.yml](.github/workflows/build.yml)) and
publishes the packages of every `v*` tag as a release ([release.yml](.github/workflows/release.yml)). The release also carries `update.json`, signed with a key kept as a repository secret; the program checks it at start (`checkforupdates=false` in the options turns that off), verifies the signature and the download's SHA-256, and replaces its own program file after you confirm. The download goes to `updates/` in the per-user folder and keeps no copy of the old program; the next start deletes what is left.

## Repository

| Path | What it is |
| --- | --- |
| [`src/RemoteControl.Protocol`](src/RemoteControl.Protocol) | the network: the list server, the RC and NC connections, file transfers, the texts users edit (rights, accounts, attributes, bans) |
| [`src/RemoteControl.Core`](src/RemoteControl.Core) | settings and storage: options, saved accounts, list-server profiles, paths, the crash log |
| [`src/RemoteControl.Scripting`](src/RemoteControl.Scripting) | the script language: checking, formatting, completion, find and replace, highlighting definitions, the model of a script and the intelligence built on it (`Semantics`, `Server`, `Intelligence`) |
| [`src/RemoteControl.Extensions`](src/RemoteControl.Extensions), [`src/RemoteControl.Sync`](src/RemoteControl.Sync) | extension packages and the MCP server; synchronisation and git backups: each without its windows |
| [`src/RemoteControl.Ui.Common`](src/RemoteControl.Ui.Common), [`src/RemoteControl.Ui.Shell`](src/RemoteControl.Ui.Shell) | what every window shares (themes, pictures, controls, dialogs, error handling) and what the groups of windows agree on (sessions, the tool registry) |
| [`src/RemoteControl.Ui.*`](src) | one library per group of windows: `Start` (login, server list, list servers), `Session` (main window, options), `Players`, `Scripts`, `Files`, `Extensions` |
| [`src/RemoteControl.App`](src/RemoteControl.App) | the program: start-up, sessions, the tray icon, the global hotkey, the MCP host |
| [`tests/`](tests) | one test project per library, the fake servers and the screenless test kit they share |
| [`assets/runtime`](assets/runtime) | pictures, sounds, fonts, language files and the default options, built into the published program |
| [`tools/`](tools) | `ExtractServerTables`, which writes the script editor's tables of the game server's members from the server's own documentation ([docs/SERVER-TABLES.md](docs/SERVER-TABLES.md)); nothing in the build needs it |
| [`scripts/`](scripts), [`.github/workflows`](.github/workflows) | packaging, and the builds GitHub runs |

## Documentation

- [AGENTS.md](AGENTS.md): how the code is laid out and the rules every change keeps, for people and agents alike
- [docs/EXTENSIONS.md](docs/EXTENSIONS.md): writing, packaging and debugging extensions
- [docs/MCP.md](docs/MCP.md): the MCP server: switching it on, permissions and approvals, every tool, recipes
- [docs/SERVER-TABLES.md](docs/SERVER-TABLES.md): what the script editor knows of the game server's own objects, where it comes from, and what it cannot see

## What is different from the C++ version

On purpose:

- Ban History, Staff Activity, Edit Access and saving a ban first send the server's "client RC" request (the one the in-game RC
  sends), once per connection. An Alpaxis game server from before 2026-11-19 answers ban texts only after it, drops them without a
  word otherwise, and shows the other staff "New RC: … (in the client)" the first time. A newer one answers this program's ban
  texts in any case and announces nothing; the request is still sent for the servers that were not updated. A player of another server gets the short menu of the Servers tab, and a player
  who left is offered nothing that goes by the player id they had (the server may have given it to someone else).
- Edit Access sends a new ban, or a reset ban time, with the length of its ban type (the C++ sent none; Alpaxis then takes the
  type's own length, and bans nothing when it does not know the type) and a ban that is kept with the seconds left now; it asks
  before a ban without an end when a type's length is not known and sends that ban with the length 0, which Alpaxis reads as no
  end, and it asks before banning again a ban that ended while the window was open. A ban keeps its own type even when the server's list
  does not have it. Admin messages appear as alert lines in the RC chat.
- Once the login is complete, and again after every reconnect, the program asks the game server for the account's own rights: the
  `sendtext` `GraalEngine,getmyrights` (it needs no right). An Alpaxis server answers on that connection only with the server text
  `GraalEngine,myrights,"",` and one line per right (`warptoxy=1` ... `NPC-Control=0`), then the account's folder rights
  (`rw world/*`), and sends it again whenever the account's rights change. Nothing appears in the RC chat. A server that does not
  know the request never answers, and then nothing changes. The program uses the answer for one thing only: when it says
  `NPC-Control=0`, the script editor does not ask the server for classes, weapons or NPC scripts the account could not read: it
  shows them as unreadable at once instead of waiting five seconds for an answer that never comes, and it never calls such a class
  missing. A script open in an editor window, or read before, stays readable. When the right comes back (the server sends the
  answer again whenever the rights change), the scripts that could not be asked are asked again at once. A right the answer does
  not name counts as unknown, never as denied; with no answer at all (a server that does not know the request) the editor asks as
  before and takes silence for "cannot be read". To see whether it worked, look in the program's log (`logs/` in
  [your folder](#your-files)): `My rights are asked for (getmyrights).` when the request is sent, then `My rights received:
  NPC-Control=1, 19 rights, 2 folder rows.` when an answer is used (counts only, never a right's name or a folder), or `A myrights
  answer was dropped: ...` when one could not be read. No line after the request means the server did not answer it.
- The built-in list server is Alpaxis; the C++ inserted a "Retail" profile for another network by itself. A profile of your own
  with that name stays as it is.
- Deleting an account, a file, a script, an NPC or an extension asks first. After a disconnect the main window stays and offers to
  reconnect.
- A download never overwrites a different local copy (the old one is moved aside), and a server's file name can never leave the
  download or sync folder. A double click in the file browser hands only harmless files to the desktop; scripts and programs open
  in the text editor.
- Sync remembers what was last synchronised, so an edit made while the program was closed is not overwritten; a conflict keeps
  your file and puts the server's copy into `.graal-sync/conflicts/`; more than ten deletions at once wait for your confirmation.
  A folder the server does not open for the account any more stays among the folders you chose (the log says so): only a folder
  that is really empty leaves them.
- HTML in private messages is shown as text; nothing is ever loaded from the network for a message.
- On Windows the options, logs and message history moved from the program's folder to the user folder.
- With the Alpaxis servers in mind: class scripts and NPC flags are sent one line per string while every line fits in one (223
  bytes); one with a longer line is sent as comma text made so that the server cannot take it for strings, which an Alpaxis server
  that reads both forms tells apart without a guess (an older one cannot take such a line at all). The level list is that comma text
  too. A frame the program sends to a game server is at most 32 MiB and unpacks to at most 64 MiB, what an Alpaxis game server
  takes from a logged-in RC or NC since 2026-12-14 (an older one, and every server before the login, takes 8 MiB and closes the
  connection on a longer frame); to a list server 8 MiB. A larger one is refused with a message, never cut. Uploads go in pieces
  of 32000 bytes. Until 2026-12-14 a zlib packet over 204,800 bytes was refused, a workaround for a server bug fixed on
  2026-11-22: the NC, whose frames are all zlib, could not save a class, weapon or NPC script over 200 KB.
- Flags of more than 223 bytes: the packets of the server flags and of a player's attributes give each flag one length byte, so a
  long flag arrives cut. The program asks for the server flags and a player's flags with the client RC's texts first (`serverflags`,
  `playerflags`, after the "client RC" request below), which an Alpaxis server answers whole, and drops the cut list that follows;
  with the client RC open it saves them whole the same way. A server that does not answer the texts gets the packets as before.
- A game server may send frames of 65,535 bytes or more (the Alpaxis server does for a big folder listing or a big flag set): such a
  frame starts with `FF FF` and a four-byte length instead of a two-byte length, and the program reads it. A frame whose header
  announces an impossible length (zero after the marker, or over 64 MiB) or whose body cannot be decoded ends the connection with a
  "Protocol error" reason; it is never skipped, because what follows it cannot be trusted (read as packets it shows windows and
  players that do not exist). The NC connection then reconnects after 1, 5, 30 and 60 seconds when it keeps dropping soon after it
  came up, instead of every second.

Not there yet:

- Dragging files out of the file browser onto the desktop (dropping files in to upload, and moving files between folders inside
  the window, work).
- Rounded window corners (the desktop draws the window frame), reordering chat tabs by dragging, resizable columns in some lists.
- Several carets in the script editor type and delete together, but cursor movement, copy and paste use the main caret only.
- The global hotkey works on Windows and X11, not on Wayland or macOS.
- "Attach away" at the start of a session, and GTK icon names for extension buttons (a picture file works).
- macOS has never been tried; the code has no part that is against it (`scripts/publish.sh osx-arm64`).

## Credits

- The original RemoteControl was created by **Stefan Knorr** for Graal Online. This project is independent and unaffiliated.
- This program is a rewrite of **[GScript.RemoteControl](https://github.com/MorenoLand/GScript.RemoteControl)** and
  **[GScript.RClib](https://github.com/MorenoLand/GScript.RClib)** by MorenoLand, whose behaviour, file formats, pictures and
  extension guide it keeps. Thank you.
- Built with [.NET](https://dotnet.microsoft.com), [Avalonia](https://avaloniaui.net),
  [AvaloniaEdit](https://github.com/AvaloniaUI/AvaloniaEdit) and [SharpZipLib](https://github.com/icsharpcode/SharpZipLib).

## License

The source code is MIT licensed ([LICENSE](LICENSE)). Graal Online and its content belong to their owners: the artwork, logos and
other supplied runtime assets in `assets/runtime` remain the property of their respective owners.
