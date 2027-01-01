# Icarus Server Manager + Prospect Editor

[![CI](https://github.com/andriffx/Icarus-Server-Manager/actions/workflows/dotnet-ci.yml/badge.svg)](https://github.com/andriffx/Icarus-Server-Manager/actions/workflows/dotnet-ci.yml)
[![Coverage](https://codecov.io/gh/andriffx/Icarus-Server-Manager/branch/main/graph/badge.svg)](https://codecov.io/gh/andriffx/Icarus-Server-Manager)
[![Manager Release](https://img.shields.io/github/v/tag/andriffx/Icarus-Server-Manager?filter=manager-v*&label=manager%20release)](https://github.com/andriffx/Icarus-Server-Manager/releases)
[![Editor Release](https://img.shields.io/github/v/tag/DukeVenator/Icarus-Server-Manager-Tool?filter=editor-v*&label=editor%20release)](https://github.com/DukeVenator/Icarus-Server-Manager-Tool/releases)
[![License: GPL v3](https://img.shields.io/badge/license-GPLv3-blue.svg)](LICENSE.md)
[![.NET 8](https://img.shields.io/badge/.NET-8-512BD4)](https://dotnet.microsoft.com/download/dotnet/8.0)

I run an Icarus dedicated server for my tabletop group. After too many nights spent hand-editing
JSON and checking whether the server had actually stayed up, I wrote two small Windows tools to do
the boring parts for me.

- **Icarus Server Manager** installs, configures, runs and watches the dedicated server.
- **Icarus Prospect Editor** edits prospect saves without turning them into soup.

They're free, they're what my group uses, and 3.0 is the version I'm happiest with so far.

<!-- MANAGER_RELEASE_BLOCK -->
**Latest Server Manager release:** [manager-v3.1.1](https://github.com/andriffx/Icarus-Server-Manager/releases/tag/manager-v3.1.1) — on that page, download **IcarusServerManager-manager-v3.1.1-win-x64.zip** from **Assets** (Windows; requires [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)).
<!-- /MANAGER_RELEASE_BLOCK -->

<!-- EDITOR_RELEASE_BLOCK -->
**Latest Prospect Editor release:** [editor-v3.0.0](https://github.com/DukeVenator/Icarus-Server-Manager-Tool/releases/tag/editor-v3.0.0) — on that page, download **IcarusProspectEditor-editor-v3.0.0-win-x64.zip** from **Assets** (Windows; requires [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)).
<!-- /EDITOR_RELEASE_BLOCK -->

**Last tested with Icarus Dedicated Server build:** 230

> **3.0 is a rewrite, not a feature drop.** I rebuilt both tools around one rule: don't say
> something worked until it has. Saves are written to a temporary file, read back, then swapped in.
> Editor drafts survive refreshes and recorder removal. Mount fields and talents apply together.
> The manager keeps hold of a server it can't confirm has stopped instead of starting a second one.
> The editor also got a proper UI pass. Full details in [CHANGELOG.md](CHANGELOG.md).

---

## Which one do I need?

**The manager**, if you want to:

- install or update the dedicated server without fighting SteamCMD by hand
- start, stop and restart it from a window instead of a console you forgot to keep open
- change INI settings, keep backups, and see CPU, memory and uptime
- get a Discord ping when something happens

**The editor**, if you want to:

- fix a prospect's name, difficulty or expiry
- add, remove or rename members and custom settings
- edit a mount's species, genetics or talents without touching raw binary
- look at recorder data when something has gone weird

The two apps don't depend on each other. Use one, the other, or both.

---

## Server Manager quick start

1. Download the manager zip from the release block above.
2. Extract it somewhere sensible and run `IcarusServerManager.exe`.
3. Open **Manager Settings**, set the server install folder, or run the **Setup wizard**.
4. Click **Install/Update Server**.
5. Fill in **Server Settings**.
6. Click **Save to INI**, then **Save Manager Options**.
7. Click **Start Server** and watch the **Console** tab.
8. Once it has run cleanly for a while, set up restart policies and Discord notifications.

The first install pulls a few gigabytes through SteamCMD. The window stays usable while it runs,
and it refuses to start the server until the install actually produced a server executable.

## Dedicated server on Linux with Docker Compose

On an x86-64 Linux host, download [compose.yaml](compose.yaml) or save the following as `compose.yaml`
in your deployment directory.

```yaml
services:
  icarus:
    platform: linux/amd64
    image: ${ICARUS_IMAGE:-ghcr.io/andriffx/icarus-server-manager:latest}
    init: true
    restart: unless-stopped
    stop_signal: SIGINT
    stop_grace_period: 60s
    environment:
      ICARUS_SERVER_NAME: ${ICARUS_SERVER_NAME:-Icarus Dedicated Server}
      ICARUS_GAME_PORT: ${ICARUS_GAME_PORT:-17777}
      ICARUS_QUERY_PORT: ${ICARUS_QUERY_PORT:-27015}
      ICARUS_UID: ${ICARUS_UID:-1000}
      ICARUS_GID: ${ICARUS_GID:-1000}
    ports:
      - "${ICARUS_GAME_PORT:-17777}:${ICARUS_GAME_PORT:-17777}/udp"
      - "${ICARUS_QUERY_PORT:-27015}:${ICARUS_QUERY_PORT:-27015}/udp"
    volumes:
      - ./icarus-data:/data
      - runtime:/home/icarus

volumes:
  runtime:
```

From that directory, start the server and follow its logs.

```bash
docker compose up -d
docker compose logs -f icarus
```

Compose pulls the AMD64 image from GitHub Container Registry. SteamCMD downloads Icarus on first
start and checks for game updates on subsequent starts. Wait for the game server to finish starting
before connecting. Allow UDP ports `17777` and `27015` at the host firewall or router if players
connect from outside the local network.

The `publish-image` workflow builds on pushes to `main` and publishes to
`ghcr.io/<owner>/<repository>` in lowercase with `latest` and `sha-<commit>` tags. For a fork, copy
[.env.example](.env.example) to `.env` and set `ICARUS_IMAGE` to the image published by your fork. A new GHCR package
starts private. Set its visibility to public under **Packages → Package settings** for anonymous pulls.
To use a private package, authenticate on the server before pulling. See the [GitHub Container Registry guide](https://docs.github.com/en/packages/working-with-a-github-packages-registry/working-with-the-container-registry).

To deploy a newer image, run `docker compose pull` followed by `docker compose up -d` from the same
directory so the deployment reuses its existing data and volumes.

| Change | Where | Apply |
| --- | --- | --- |
| Server name and UDP ports | Copy `.env.example` to `.env` and edit it | `docker compose up -d` |
| Join password, admin password, player limit, prospect and other game settings | `icarus-data/Saved/Config/WindowsServer/ServerSettings.ini` | `docker compose restart icarus` |

The first start creates `ServerSettings.ini` with a random `AdminPassword` and an empty
`JoinPassword`. Set a join password if you want a private server. Keep `AdminPassword` set. Later
starts keep the existing INI. World saves and logs are under `icarus-data/Saved/`, so back up
`icarus-data/` before replacing the server or editing a world. The Docker volume `runtime` stores
the downloaded binaries, SteamCMD and Wine state.

On Linux, the setup uses UID and GID `1000` by default. If your non-root account has different IDs,
set `ICARUS_UID` and `ICARUS_GID` in `.env` to the outputs of `id -u` and `id -g` before the first
`docker compose up -d`. You can stop the server with `docker compose stop icarus`.

See the [Icarus server settings reference](https://github.com/RocketWerkz/IcarusDedicatedServer/wiki/Server-Config-%26-Launch-Parameters) for other INI options.

---

## Prospect Editor quick start

1. Download the editor zip from the release block above.
2. Extract it and run `IcarusProspectEditor.exe`.
3. Click **Open Prospect** and pick a prospect JSON. You can also hand it a file on the command
   line: `IcarusProspectEditor.exe "C:\path\to\prospect.json"` or `--open <path>`. Dragging a file
   onto the exe works too.
4. Edit what you need. The tabs are Metadata, Members, Custom Settings, Characters, Missions,
   Prebuilts, Mounts and Diagnostics.
5. Click **Save**. You get a confirmation with a summary first, and a `.bak` of the old file every
   time.

![Prospect Editor: metadata tab](screenshots/editor/metadata.png)

### Please keep your own backups

The editor writes a backup and validates before replacing anything, but it cannot save you from an
edit that is valid JSON and nonsense to the game.

- Keep a copy of the prospect outside the editor's backup chain.
- Use **Save As** before a big change.
- Treat the Advanced raw field editors as a last resort.

You accept the risk of editing your own saves. I can't be liable for lost worlds or corrupted
prospects.

---

## What the manager does

**Installing and running**

- Stop the managed server before clicking **Install/Update Server**. The manager backs up
  existing prospect JSON files and their `.json.backup*` rotations to `backups/PreUpdate`
  next to the manager. Each ZIP is checked against the originals with SHA-256. A backup
  error cancels the update. A fresh install without worlds needs no backup.
- SteamCMD gets the install folder before login. The manager retries failed update jobs
  after 5 and 10 seconds, with a 30-minute limit across all attempts. Known disk and
  permission errors stop retries. Check Console and `steamcmd/logs/content_log.txt` for details.
- Starts, stops, restarts and force-stops it from the app.
- Enable **Try Ctrl+C on stop (Windows)** before starting the server. At launch the manager
  requests a separate Unreal console with `-Log -NewConsole` and keeps `-stdout` for live logs.
  A minimized log window may appear. Look for **Private Windows console verified** in the
  manager log after startup. This verifies console access only. Stop checks again, requests
  Ctrl+C on a private console and tries a normal window close if Ctrl+C cannot be sent.
- **Safe shutdown** runs before Stop, automatic restarts and closing the manager with a
  running server. Pause gameplay first. The manager waits for the active prospect JSON
  to change, checks its timestamp, contents, world ID and binary payload twice, then
  verifies a SHA-256 backup under `backups/SafeShutdown` beside the manager. Only then
  does it request exit. Progress made after the verified save can still be lost.
- Admins can use `/ReturnToLobby` in game. If the manager observes the transition and
  a fresh save around it, that save can be verified without another autosave. A confirmed
  empty lobby with no world loaded since launch needs no backup.
- **Safe shutdown wait** defaults to the configured autosave interval plus 30 seconds
  (90 seconds with one-minute saves). **Graceful shutdown max wait** applies separately
  after the exit request. A missing or invalid save, failed backup, timeout or **Cancel wait**
  blocks the shutdown request and pauses automatic restarts. Check the log, correct the
  problem and retry Stop. You can enable Discord notifications for failed verification.
  No timeout triggers a force kill. Manual **Force Kill** bypasses save protection.
- Only one lifecycle operation can own the server at a time.
- If a stop can't confirm the process exited, the manager keeps the handle and refuses to launch a
  replacement. Better a stuck server than two of them.
- Refuses to close mid-operation or mid-install.

**Keeping it alive**

- Restarts after a crash, with a retry budget that only resets after ten stable minutes.
- Restarts on a schedule (every X hours) and inside a daily maintenance window.
- Restarts when memory stays too high or when the server has been empty too long.
- A manager-initiated shutdown is never counted as a crash.

**Seeing what's happening**

- Console with filters and presets (Minimal, Balanced, Verbose, QuietGame, Custom).
- Console and Stats show **Last Save** (local file modification time) and **Save Status**.
  The Console shows the countdown and a **Cancel wait** button during safe shutdown.
- CPU, memory and uptime stats, with a chart and CSV export.
- Last World view, plus a prospect picker for swapping the active world.
- The **Players** tab shows live connections, used slots, local join times and session durations.
  Select a row and click **Copy Steam ID** when the server supplies one. The tab keeps the latest
  500 join, leave and server stop events across restarts until you close the manager.
- Player tracking reads server output before console filters apply. It works without a prospect
  save. The **Stats** tab labels the optional save snapshot separately. Missing or unrecognized
  server messages can make the live list incomplete.

**Config and backups**

- Server Settings editor that writes the INI for you.
- Save and load presets, export and import full config bundles.
- One-click INI backup, plus world backups to a zip or folder.
- Light and dark theme, and a built-in update checker for the manager itself.
- Options migrate automatically, with a backup. A malformed options file is left alone rather than
  overwritten with defaults.

**Discord**

- Notifications for lifecycle, player and operational events, each with its own toggle.
- Spam control for busy channels.
- Diagnostics record the host, status code and exception type. URLs, tokens, payloads and response
  bodies stay out of the logs.

**Scheduled restarts** are restarts only. They never run SteamCMD updates, and the labels say so.
A late timer tick still counts for 15 minutes instead of silently skipping the day.

---

## What the editor does

**Opening and saving**

- Opens encoded prospect saves directly.
- Saves to a temp file, reads it back as a valid prospect, then swaps it in.
- Creates a backup before replacing anything, and never deletes backups for you.
- Keeps your unsaved drafts out of the live document until the save has actually succeeded.
- Save As only moves the document path after the new file is written.

**Editing**

- Metadata: identity, ownership, gameplay and timing fields, with an Advanced identifiers section.
- Members and custom settings, including row-level revert.
- Eight tabs, including Characters, Missions and Prebuilts recorder views.
- A recorder inspector for the raw fields, if you really need it.
- Validation per field. A bad value blocks the whole save instead of half-applying.
- Warnings before actions that can break a live world.

**Mounts**

- A dedicated mount editor with Overview, Genetics, Talents and Advanced tabs.
- Species swap with a preview tied to the species and talents it was calculated from.
- Genetics radar and clamped sliders.
- Talent rank changes, additions and deletions that actually reach the save.
- Unknown stored species stay selectable instead of being replaced by whatever is first in the list.

**Not losing work**

- Recorder edits and removals count as unsaved changes.
- Removing recorders keeps pending metadata, member, setting and mount edits.
- Revert Selected restores the row you changed, rather than deleting it.
- Revert All reloads from disk after a confirmation.
- Closing or opening another prospect offers Save, Discard or Cancel.

**Interface**

- Responsive layout that reflows instead of clipping when the window is narrow.
- Light and dark themes, including the menu bar and tab strip.
- Built-in update checker for the editor.
- Sortable tables, with a sort glyph. Sorting doesn't mark the document dirty.
- Header shows the prospect name, a middle-ellipsized path, and a Copy path button.
- Accessible names on inputs, checkboxes, the tab strip and every grid.
- Keyboard shortcuts that are actually bound (Ctrl+O, Ctrl+S, Ctrl+Shift+S, Ctrl+E, Ctrl+R,
  Ctrl+Shift+R, F5).

**Exports**

- Raw or enriched decoded JSON export, from a snapshot taken when the export starts.
- Refuses to write over the source file, including relative-path and case aliases.
- Refuses to overwrite an existing file that still reads as an encoded prospect.

### Mount editor screenshots

![Mount editor: species swap](screenshots/editor/mountwizard.png)

![Mount editor: genetics radar](screenshots/editor/mountradar.png)

![Mount editor: talents](screenshots/editor/mounttalent.png)

![Mount editor: advanced raw fields](screenshots/editor/mountraw.png)

---

## More screenshots

The shell keeps all eight tabs, both themes, and a status line that knows the difference between
saved, edited and failed.

![Editor shell, light theme](screenshots/editor/shell-light.png)

![Editor shell, dark theme](screenshots/editor/shell-dark.png)

![Mounts tab](screenshots/editor/mounts.png)

![Mounts tab, dark theme](screenshots/editor/mounts-dark.png)

| Members | Characters |
| --- | --- |
| ![Members tab](screenshots/editor/members.png) | ![Characters tab](screenshots/editor/characters.png) |

![Diagnostics tab](screenshots/editor/diag.png)

![Recorder inspector, dark theme](screenshots/editor/recorder-inspector-dark.png)

More editor views are documented in the [Prospect Editor wiki pages](https://github.com/DukeVenator/Icarus-Server-Manager-Tool/wiki).

---

## Things I do often

**Change the server name or ports**

1. Open **Server Settings**.
2. Edit the values.
3. Click **Save to INI**.
4. Restart from the app.

**Move a server to another machine**

1. Export a config bundle.
2. Copy it over.
3. Import it and fix any paths that changed.

**Back up a world**

- Use the backup actions in **Server Settings**, either a zip or a folder copy.

**Undo a bad prospect edit**

- If you haven't saved: **Revert All**.
- If you have: restore the `.bak` file that sits next to the prospect.

---

## Requirements

- Windows
- [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) for the release zips
- .NET 8 SDK if you want to build it yourself

---

## Where it keeps files

- Manager options: `%LocalAppData%\IcarusServerManager\manager-options.json`
- Manager logs: `logs\manager-YYYYMMDD.log` next to the executable
- Editor logs: `%LocalAppData%\IcarusProspectEditor\logs\`
- Editor update settings: `%LocalAppData%\IcarusProspectEditor\prospect-editor-update.json`
- Server INI default: `Icarus\Saved\Config\WindowsServer\ServerSettings.ini`

---

## Building it yourself

```bash
dotnet restore IcarusServerManager.sln
dotnet build IcarusServerManager.sln -c Release
dotnet test IcarusServerManager.sln -c Release
```

```bash
dotnet publish IcarusServerManager/IcarusServerManager.csproj -c Release -r win-x64 --self-contained false -o ./publish
dotnet publish IcarusProspectEditor/IcarusProspectEditor.csproj -c Release -r win-x64 --self-contained false -o ./publish-editor
```

Local and branch builds of Server Manager and ManagerUpdater use `ManagerVersion` in
`Directory.Build.props` (currently `3.1.2`). The release workflow takes the version from
the manager tag when building a tag. The Prospect Editor uses MinVer independently.

---

## Releases and CI

Tags drive everything:

- Server Manager: `manager-vX.Y.Z` (legacy `vX.Y.Z` still works)
- Prospect Editor: `editor-vX.Y.Z`

`dotnet-ci.yml` builds and tests branches and pull requests. Running `release-manager` manually
uploads an Actions artifact. Pushing a manager tag creates a GitHub Release with the matching
`IcarusServerManager-<tag>-win-x64.zip` and updates the release block above.

Server Manager checks public releases in `andriffx/Icarus-Server-Manager` for a newer compatible
version. Disable automatic checks in Manager Settings to skip startup and scheduled checks.
**Check manager updates now** still works while automatic checks are off. Stop the server and
wait for server operations to finish before updating.

```bash
git tag -a manager-v3.1.2 -m "Icarus Server Manager 3.1.2"
git push origin manager-v3.1.2

git tag -a editor-v3.0.0 -m "Icarus Prospect Editor 3.0.0"
git push origin editor-v3.0.0
```

---

## Wiki and references

- [Project wiki](https://github.com/DukeVenator/Icarus-Server-Manager-Tool/wiki)
- [Icarus dedicated server config and launch parameters](https://github.com/RocketWerkz/IcarusDedicatedServer/wiki/Server-Config-&-Launch-Parameters)

---

## License

GPLv3. See [LICENSE.md](LICENSE.md).
