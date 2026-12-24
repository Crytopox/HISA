# HISA - New Eden. At a Glance.

**Haakario Interstellar Survey Authority**

### EVE Online Intel, Maps, Alerts & XMPP Client

**A fast, lightweight, open-source intelligence and mapping companion for EVE Online.**

New Eden is a big place. Keeping track of what's happening around you shouldn't mean juggling a dozen windows or sacrificing your system's performance.

**HISA** brings interactive maps, local intel reports, system activity, character tracking, wormhole connections, jump networks, alerts, and mining tools together in one clean, responsive desktop app. It also ships with an optional **built-in Jabber/XMPP client**, so fleet pings and alliance chat can live right next to your map instead of in yet another program.

Whether you're watching for hostiles, planning a route, checking what's happening nearby, or managing mining operations, HISA puts useful information where you need it - without getting in your way.

### Built to be useful. Not in your way.

The goal has always been simple: **make something practical, fast, and lightweight.** Clean map rendering, configurable overlays, and efficient refreshes help you keep an eye on New Eden without needless clutter or overhead. 

Because a 2D map really shouldn't be trying to mine Bitcoin with your GPU. :P

![ResourceUsage](https://i.imgur.com/zUncude.png)

HISA is actively used and developed. Bug reports, weird edge cases, and suggestions are welcome!

**Available for Windows, Linux, and macOS**, with compatibility depending on your setup.

**[Download the latest release](https://github.com/Crytopox/HISA/releases/latest)** · **[Join the Discord](https://discord.gg/ByVCvC6UY9)** · **[Other EVE tools](https://haakario.com/)**

## Is this vibe coded?

No, although I do use AI to help with implementation and some visual assets (I can barely draw stick figures, lol). I still personally plan, design, and review every feature.
 
I do software development for a living, and while I don't have multiple decades of experience under my belt, I use my personal projects as an opportunity to learn, experiment and explore different technologies I wouldn't usually use in my day job. 
 
I use AI to help me build things, not to avoid learning how they work.

## Features

### Intel and alerts

- **Live intel** - See hostile reports from your intel channels directly on the map.
- **Threat Tracker** - Review pilot movements, active hours, and the reasons behind a threat score.
- **Watchlist** - Flag pilots and corporations to follow their appearances in intel and killmails.
- **Alert rules** - Choose which events trigger popups and sounds.
- **Killmails** - Check recent losses on the map with data from zKillboard.
- **Intel History** - Review earlier reports from the channels you choose.

### Built-in Jabber/XMPP client

- **Chat** - Join rooms, send direct messages, and open linked systems on the map.
- **Fleet pings** - See formup details, doctrine, and comms in a floating notification feed.
- **Message alerts** - Highlight mentions or get sound and popup alerts by room, sender, or keyword.
- **Chat history** - Read earlier conversations after a restart and choose how long to keep them.

### Interactive maps

- **Map views** - Switch between the universe, region overview, individual regions, and custom maps.
- **Character tracking** - See your pilots’ locations or follow one as they move between systems.
- **Map filters** - Highlight security status, star types, ice belts, and other system details.
- **System activity** - Compare jumps, ship losses, pod kills, and NPC kills.
- **Drawing tools** - Sketch routes and notes that stay anchored as you zoom and save separately on each map.
- **System marks** - Label important systems with custom icons and text.
- **Map Editor** - Create custom layouts or combine regions into one map.

### Routes and jump planning

- **Route planning** - Plot a route and review each leg.
- **Wormhole connections** - Check live connections through Thera and Turnur.
- **Jump range** - See which systems are within reach of a selected origin.
- **Jump Route Optimizer** - Compare routes through multiple systems within your jump limit.
- **LY Coverage Planner** - Find staging systems that put the most destinations within range.
- **Ansiblex Network** - Display jump bridge connections on the map.
- **Pharolux Cyno Beacons** - Import beacon locations and see them on the map.

### Fleet, mining, and exploration

- **Fleet Boost Tracker** - Check which boosts are covered and who’s providing them.
- **Mining Stats** - Monitor yield, waste, and ISK per hour in a dashboard or compact overlay.
- **Mining Sites Tracker** - Mark sites as cleared or missing and get reminders to check them again.
- **Probe Formation Designer** - Arrange probes in 3D, share formations, and send them to EVE with a backup.

### Sovereignty and events

- **SOV upgrades** - Import and filter upgrades by system.
- **SOV campaigns** - Track active sovereignty contests on the map.
- **Incursions** - See which systems are affected by active incursions.
- **Metaliminal storms** - Follow storm locations across New Eden.

### Appearance

- **Themes** - Customize the interface, preview changes, and share themes.
- **Hostile colors** - Choose how different threat levels appear on the map.

[Screenshots](#screenshots) · [Supported platforms](#supported-platforms) · [Quick tips](#quick-tips) · [Build from source](#build-from-source) · [Releases](#releases)

## Screenshots

![Preview 1](https://i.imgur.com/LUIK7QL.png)

![Preview 2](https://i.imgur.com/rn0hbyG.png)

![Preview 3](https://i.imgur.com/XHqVRdr.png)

![Preview 4](https://i.imgur.com/IjNrxJX.png)

<details>
<summary>Show more screenshots</summary>

![Preview 5](https://i.imgur.com/huirzHI.png)

![Preview 6](https://i.imgur.com/4VCX2im.png)

![Preview 7](https://i.imgur.com/oP3uutk.png)

![Preview 8](https://i.imgur.com/DjzUZLH.png)

![Preview 9](https://i.imgur.com/MGrLQHN.png)

![Preview 10](https://i.imgur.com/3QSFQS6.png)

![Preview 11](https://i.imgur.com/EG5zIFK.png)

![Preview 12](https://i.imgur.com/67k6Alb.png)

![Preview 13](https://i.imgur.com/QKoUBYS.png)

![Preview 14](https://i.imgur.com/ysLp5It.png)

![Preview 15](https://i.imgur.com/y98dTZt.png)

</details>

## Supported platforms

[Download the latest release](https://github.com/Crytopox/HISA/releases/latest) for your system. The packages include .NET.

| Platform | Package | Notes |
| --- | --- | --- |
| Windows | `win-x64` | Extract the whole ZIP and run HISA. |
| Linux | `linux-x64`, `linux-arm64`, `linux-musl-x64` | Use the musl build for Alpine. Some systems need [Avalonia desktop libraries](https://docs.avaloniaui.net/docs/supported-platforms). |
| macOS | `osx-arm64` for Apple Silicon, `osx-x64` for Intel | The executable is unsigned. macOS may ask you to allow it on first launch. |

## Quick tips

- **Map drawing.** Click the pencil beside **Follow**. Choose a preset or custom color and adjust brush and eraser sizes independently. Press **Esc** to stop drawing.
- **Themes.** Open **Settings → Themes** to switch themes, customize a copy, or import and export your own.
- **Jabber.** Sign in from the main window. Set alerts by room, sender, or keyword. Open **Notifications** for fleet pings or type `/help` in chat for commands.
- **Fleet boosts.** Click **Start tracking** in a channel. Each pilot’s latest charge report updates the counts. Click a charge to see who reported it.
- **Mining.** Enable **Settings → Preferences → Mining Logs** for session stats. For site reminders, choose **Mining site ready** in **Alert Settings**.
- **Probes.** Open **Tools → Probe Formation Designer**. **Send to EVE** previews changes and backs up your settings. You can restore them from the same window.

## Build from source

Install the .NET 10 SDK and run these commands from the repository root.

```sh
dotnet build HISA.slnx
dotnet run --project src/Hisa.App
```

The trimmed EVE database is included. To use Jabber locally or publish a package, build the native XMPP library for your target using the [XMPP workflow](.github/workflows/xmpp-native.yml). Place its output in `build/xmpp-native/<runtime>/` before building HISA.

<details>
<summary>Refresh the EVE database</summary>

Build the full SQLite database with [HKSDEImporter](https://github.com/Crytopox/HKSDEImporter). Copy it to `src/Hisa.App/Data/eve-hk-sde.db`, then trim the copy.

```sh
sqlite3 src/Hisa.App/Data/eve-hk-sde.db ".read build/trim-eve-hk-sde.sql"
sqlite3 src/Hisa.App/Data/eve-hk-sde.db "VACUUM;"
```

</details>

## Releases

**Local packages.** Run the PowerShell script for your target. Packages land in `build/releases/`. The Windows and Linux packages are compiled to native code, which needs extra tools:

- **Windows:** Visual Studio or its Build Tools with **Desktop development with C++**.
- **Linux:** Docker. This also works from Windows and macOS.
- **macOS:** only the .NET SDK. This package is not native code.

```powershell
./build/publish-windows.ps1
./build/publish-linux.ps1
./build/publish-macos.ps1
```

**GitHub releases.** Update `<Version>` in [Hisa.App.csproj](src/Hisa.App/Hisa.App.csproj), push to `main`, then run **Actions → Release → Run workflow** on `main`. The [release workflow](.github/workflows/release.yml) builds and tests HISA, tags the version, and publishes packages with checksums and signed build provenance.

To verify a download with the GitHub CLI, substitute your archive’s filename.

```sh
gh attestation verify HISA-win-x64-v1.2.0.zip --repo Crytopox/HISA
```

[Third-party notices and licenses](THIRD-PARTY-NOTICES.md)
