# HISA - New Eden. At a Glance.

**Haakario Interstellar Survey Authority**

### EVE Online Intel, Maps, Alerts & XMPP Client

**A fast, lightweight, open-source intelligence and mapping companion for EVE Online.**

New Eden is a big place. Keeping track of what's happening around you shouldn't mean juggling a dozen windows or sacrificing your system's performance.

**HISA** brings interactive maps, local intel reports, system activity, character tracking, wormhole connections, jump networks, alerts, and mining tools together in one clean, responsive desktop app. It also ships with an optional **built-in Jabber/XMPP client**, so fleet pings and alliance chat can live right next to your map instead of in yet another program.

Whether you're watching for hostiles, planning a route, checking what's happening nearby, or managing mining operations, HISA puts useful information where you need it - without getting in your way.

### Built to be useful. Not in your way.

The goal has always been simple: **make something practical, fast, and lightweight.** Clean map rendering, configurable overlays, and efficient refreshes help you keep an eye on New Eden without needless clutter or overhead. Because a 2D map really shouldn't be trying to mine Bitcoin with your GPU. :P

HISA is actively used and developed. Bug reports, weird edge cases, and suggestions are welcome!

**Available for Windows, Linux, and macOS**, with compatibility depending on your setup.

**[Download the latest release](https://github.com/Crytopox/HISA/releases/latest)** · **[Join the Discord](https://discord.gg/ByVCvC6UY9)** · **[Other EVE tools](https://haakario.com/)**

## Features

### Themes

Open **Settings → Themes** to switch between HISA Dark (the default), HISA Light and HISA Legacy. Legacy keeps the familiar slate-blue colors with the current controls and typography.

- Choose **Duplicate** to customize any theme. **New** starts from a built-in base. Rename a custom theme in the name field.
- Preview controls, the map, Jabber and alerts without changing the live workspace. **Advanced** exposes individual colors and sizes. Search by role, or filter by modified properties and contrast warnings.
- **Save** updates the library. **Apply** saves and activates the current revision, including after restart. **Discard** returns to the saved version. Reset a property, a selected group or the entire theme to inherit defaults.
- **Export** writes a portable `.hisa-theme.json` file. **Import** opens a separate draft for review. Save it to keep it. Existing personal hostile colors and Jabber typography stay in effect unless you enable **Follow theme** in their respective settings.

### Interactive EVE Maps
- Universe, region overview, and individual region map views
- Custom, combined, and editable map layouts
- Built-in map editor for layout creation and adjustments

### Map Drawing Tools
- Click the pencil beside Follow to sketch routes, circle systems, or write notes directly on the map
- Pick a preset or custom color and adjust the brush and eraser sizes separately
- Drawings stay in place as you pan and zoom. HISA saves them on each map, even after a restart
- Erase part of a line or clear all drawings on the current map

### Fast and Lightweight
- Responsive large maps, overlays, and live data
- Cached refreshes to avoid unnecessary requests
- Clean map rendering focused on readability and speed
- Debug telemetry to track ESI usage and refresh behavior

### Map Visuals and Overlays
- Map color modes and indicators for security, regions, constellations, star classes, nullsec true-sec, A0 stars, system activity, intel hostiles, character presence, jump range, wormholes, incursions, storms, ice belts, Jove Observatories, SOV upgrades, and more
- Activity badges for jumps, ship kills, pod kills, and NPC kills
- Configurable hover information with fields and icons

### Intel and Killmail Tools
- Local intel chat log parsing
- Hostile scoring and icons directly on the map
- Intel overlay cards with report details
- zKillmail integration for recent killmail overlays

### Character Tracking
- Local character location tracking
- Character names, counts, and markers displayed on the map

### Jabber/XMPP Client
- Built-in Jabber client for direct chats, rooms, and fleet pings
- Alert rules with popups, sounds, and highlights
- Fleet ping cards in a Notifications feed, plus a floating overlay
- Local message history and clickable systems and links

See [Jabber/XMPP Client](#jabberxmpp-client-1) below for the full rundown.

### Fleet Boost Tracker
- Click **Start tracking** to count new pilot declarations across Shield, Armour, Info, and Skirmish; **Reset tracking** starts a fresh session for that channel.
- Each pilot's latest charge post replaces their previous charges. Mindlink declarations (`ML`, `+ML`, `mindlink`) remain attached to that pilot until cleared, removed, or reset.
- View reporting pilots by clicking a charge; remove a pilot from all charge counts when needed.

### Live Data Integrations
- Live Thera / Turnur wormhole data
- Live incursion and Metaliminal storm data
- ESI public data for system kills and jumps

### SOV, Network, and Jump Tools
- SOV upgrade import, filtering, and map display
- Ansiblex network links and overlays
- Jump range overlays and light-year coverage
- Route planning with route leg summaries
- Jump range calculator

### Mining Stats / Dashboard
*Optional: enable in Settings > Preferences > Mining Logs.*

Read local game logs to display live mining session information:
- Regular yield and critical bonus yield
- Waste
- Mining rate
- Estimated value and ISK rate

Review current-session or recent-range stats, aggregate totals, and a compact live overlay.

### Mining Sites Tracker
Track SOV prospecting array sites and mark them as **Cleared** or **Missing**.

- **Cleared:** reminders based on the upgrade's respawn timer
- **Missing:** a configurable reminder to check whether the site has respawned

Pair the tracker with **Alert Settings** and the **Mining site ready** event type.

## Jabber/XMPP Client

HISA includes a full Jabber client, so you don't need Pidgin or a separate app
running just to catch pings. Open it from the main window, sign in with your
Jabber account, and it can reconnect for you every time HISA starts.

**Chat**
- Direct messages and rooms in tabs, with an optional split view to watch two at once
- Contacts, presence (Online, Away, Do not disturb, and so on)
- Room topics, a people sidebar, and slash commands such as `/join`, `/me`,
  `/nick`, `/topic`, `/invite`, `/kick`, and `/ban` (type `/help` for the list)
- Clickable links: system names can be shown on the map, and Mumble links open directly

**Fleet pings and Notifications**
- Fleet and broadcast pings are turned into tidy, colour-coded cards showing the
  FC, formup, doctrine, comms, and PAP type at a glance
- Everything lands in a Notifications tab, which you can also pop out as a
  floating, always-on-top overlay

**Alerts and filters**
- Alert rules match on room or contact, sender, and text (plain or regex), then
  show a popup, play a sound, highlight the message, or add it to Notifications,
  with an optional cooldown so a busy channel doesn't spam you
- Soft pings for direct messages and mentions, each with its own sound and volume
- Message filters hide or collapse noisy senders (bots, for example) without
  deleting anything

**History and preferences**
- Messages are saved locally, so you can scroll back through earlier
  conversations after a restart. Pick how many days to keep, or clear it anytime
- Adjust fonts, spacing, timestamps, 12/24-hour clock, and how rooms behave
- Your password is stored in the system keychain (Windows Credential Manager,
  macOS Keychain, or the Secret Service on Linux), never in plain text

## Probe Formation Designer

Found under **Tools > Probe Formation Designer**, this is a place to build and
tweak probe formations outside the game, then push them straight into your EVE
settings.

- Lay out probes in a 3D view or by typing exact coordinates, and move, rotate, etc.
- Preview roughly where probes will land around your ship before you try it in game
- Keep a library of formations in HISA and share them as JSON
- **Send to EVE…** walks you through picking formations and accounts, shows
  exactly what will change, and writes them in.
  A backup is made before every write, and you can restore it from the same window.

Windows settings and common Steam/Proton locations are found automatically, and
you can add custom paths with **Locations…**. No ESI login is needed.

Implementation references and codec licenses are listed in
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## Screenshots

![Preview 1](https://i.imgur.com/LUIK7QL.png)

![Preview 2](https://i.imgur.com/rn0hbyG.png)

![Preview 3](https://i.imgur.com/XHqVRdr.png)

![Preview 4](https://i.imgur.com/IjNrxJX.png)

![Preview 5](https://i.imgur.com/huirzHI.png)

![Preview 6](https://i.imgur.com/4VCX2im.png)

![Preview 7](https://i.imgur.com/oP3uutk.png)

![Preview 8](https://i.imgur.com/DjzUZLH.png)

![Preview 9](https://i.imgur.com/MGrLQHN.png)

![Preview 10](https://i.imgur.com/3QSFQS6.png)

![Preview 11](https://i.imgur.com/EG5zIFK.png)

## Linux support

HISA ships Linux builds for `linux-x64`, `linux-arm64`, and `linux-musl-x64`.
In practice, the `linux-x64` build should run without issues on most modern
glibc-based distros such as Ubuntu, Linux Mint, Debian, Fedora, Pop!_OS,
openSUSE, Arch, EndeavourOS, and CachyOS. Use `linux-musl-x64` for musl-based
distros such as Alpine.

Releases are self-contained, so you do not need to install .NET separately.
HISA uses .NET 10 and Avalonia UI, so Linux systems may still need common
desktop libraries depending on the distro, typically X11/Wayland, fontconfig,
DBus, and OpenGL/Mesa-related packages.

For Avalonia UI dependencies for Linux:
https://docs.avaloniaui.net/docs/supported-platforms

## macOS support

HISA ships self-contained macOS builds for Intel Macs (`osx-x64`) and Apple
Silicon Macs (`osx-arm64`). No separate .NET installation is required.

The release archives contain an unsigned standalone executable, rather than a
signed `.app` bundle. macOS may therefore require you to explicitly allow the
app the first time you open it.

## Publishing a release

Releases are built manually from the current `main` branch by GitHub Actions. The
release workflow builds the solution, runs the test suite, publishes the Windows,
Linux, and macOS packages, generates SHA-256 checksums and signed build
provenance, and attaches the resulting files to a GitHub Release.

To publish a release:

1. Update `<Version>` in `src/Hisa.App/Hisa.App.csproj`.
2. Commit and push the release-ready code to `main`.
3. Open the repository's **Actions** tab on GitHub.
4. Select **Release**, click **Run workflow**, and run it.

The workflow checks out `main` explicitly and creates a matching release tag,
such as `v1.2.0` for `<Version>1.2.0</Version>`. Local publish scripts remain
available in `build/` for development checks, but published release files are
produced by GitHub Actions.

After downloading a release package, its provenance can be verified with the
GitHub CLI:

```powershell
gh attestation verify HISA-win-x64-v1.2.0.zip --repo Crytopox/HISA
```

## Building locally

The repository includes the trimmed `src/Hisa.App/Data/eve-hk-sde.db` database
required by HISA. A normal source checkout is sufficient for local development
and publishing.

To regenerate or refresh that database, build the full SDE SQLite database with
[Crytopox/HKSDEImporter](https://github.com/Crytopox/HKSDEImporter), place a copy
at `src/Hisa.App/Data/eve-hk-sde.db`, then run the HISA-specific SQLite trimming
script:

```powershell
sqlite3 src/Hisa.App/Data/eve-hk-sde.db ".read build/trim-eve-hk-sde.sql"
sqlite3 src/Hisa.App/Data/eve-hk-sde.db "VACUUM;"
```

For Linux and macOS builds, open **Actions → Linux and macOS packages**, select
a successful run, and download the **HISA-<runtime>** artifact from its
**Artifacts** section. The download contains the ready-to-extract
`.tar.gz` package. Relevant pull requests run this workflow automatically.
Once the workflow is on `main`, use **Run workflow** to build packages on demand.

To publish locally, first build the native XMPP library for each requested
runtime using the matching toolchain in `.github/workflows/xmpp-native.yml`.
Keep its output under `build/xmpp-native/<runtime>/`, then run the PowerShell
publish scripts:

```powershell
./build/publish-windows.ps1
./build/publish-linux.ps1
./build/publish-macos.ps1
```

The Windows script produces the `win-x64` ZIP archive. The Linux script produces
`linux-x64`, `linux-arm64`, and `linux-musl-x64` tar archives. The macOS script
produces `osx-x64` and `osx-arm64` tar archives. Output is written under
`build/releases/`.
