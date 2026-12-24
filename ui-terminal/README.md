# XYVR in the terminal

An interactive command line version of XYVR. It uses the same backend and the same data folder as the
graphical version, fills the whole terminal, and follows it when you resize the window.

## Run

From the root of the repository, with the .NET 10 SDK:

```
dotnet build ui-terminal/ui-terminal.csproj -c Release
./build-cli/xyvr-cli
```

Use `./build-cli/xyvr-cli --savepath <folder>` to use another data folder than the default one.

Only one XYVR can use a data folder at a time, so close the XYVR window before starting this on the same data.

## Use

Type to search. Type `/` for the commands, and `/help` for the keys and the search syntax.

| Key          | Action                       |
|--------------|------------------------------|
| ↑ ↓ PgUp PgDn | Select, or scroll           |
| Enter        | Details, then actions        |
| Tab          | Contacts, Live, Settings     |
| Esc          | Go back, clear the search    |
| Ctrl+C twice | Save and exit                |

| Command        | Action                                              |
|----------------|-----------------------------------------------------|
| `/live`        | Live sessions                                       |
| `/contacts`    | The address book                                    |
| `/deprioritized` | Worlds which come last in the live sessions       |
| `/settings`    | Show the settings                                   |
| `/connections` | Add accounts, log in and out                        |
| `/refresh`     | Download contacts and notes from connected accounts |
| `/actions`     | What can be done with the selection                 |
| `/open`        | Open a link of the selection in the web browser     |
| `/copy`        | Copy a link of the selection                        |
| `/join`        | Join the session of the selection                   |
| `/merge`       | Merge two people                                    |
| `/split`       | Separate the accounts of a person                   |
| `/tags`        | Tags of a person, which can color their name        |
| `/noncontacts` | Show or hide non-contacts with notes                |
| `/mouse`       | Turn the mouse off or back on                       |
| `/censor`      | Hide people and worlds, to share the screen         |
| `/censor-people` | Hide people, but keep world names                 |
| `/quit`        | Save and exit                                       |

Live sessions show how crowded they are next to the player count: one `▮` per five people (the last one may stand
for fewer), green where they include people you know.

Live sessions whose world name contains a deprioritized name come last. Manage the names with `/deprioritized`, or
from the actions of a session. The list is shared with the graphical version.

While you search, Live also lists every contact which matches, below the live results, as in Contacts.

### Watching Basis servers

In Settings, under Connections, add "Basis servers", then give it server addresses (`host` or `host:port`). Their actions add or
remove servers. Servers are asked for their player count once a minute. While at least one player is on a server, it
is listed under Live in a group above the live sessions, the one with the most players first.

In Settings, each connection shows after `⇅` how much data it sent and received in the last minute, 5 minutes, hour and 24 hours.
This is counted from when XYVR starts, and is not saved.

Wide windows (100 columns or more) show the details of the selection next to the list.

You can click the tabs, entries, buttons, links, names, menus and the hints at the bottom. Right click an entry for
its actions, and use the wheel to scroll. While the mouse is on, most terminals still select text with Shift+drag;
`/mouse` or `--no-mouse` turns it off. On Windows only the keyboard works.

`/copy` relies on the terminal supporting the OSC 52 clipboard sequence, which some do not.
Set `NO_COLOR` to turn colors off. The log is in `build-cli/Latest.log`, and the one of the run before in `build-cli/Previous.log`.

For servers of other platforms, add a "Server file" connection instead: it reads a
server file which another program writes.

## Showing your screen

`/censor` replaces names, notes, profiles, statuses, links, world names and what you type with blocks.
`/censor-people` keeps world names readable, but still hides instance names. Start with `--censor` or `--censor-people` so that nothing
shows before you switch it on. Links are not opened while censored. Copying one still copies the real link.

## Differences with the graphical version

- No pictures.
- The list of world names to show less prominently is stored by the web view, so it is not available here.
