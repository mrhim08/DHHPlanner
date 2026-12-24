# DHHPlanner

DHHPlanner is the ground control station (GCS) of DHH RC Lab for ArduPilot vehicles. It is based on [TitanPlanner](https://github.com/Titan-Dynamics/TitanPlanner) by Titan Dynamics, which is itself a fork of [ArduPilot Mission Planner](https://github.com/ArduPilot/MissionPlanner) by Michael Oborne and contributors. It keeps TitanPlanner's reworked interface and adds a built-in DHH flight panel with aircraft profiles, a DHH theme and branding, and its own settings folder, so it installs side by side with Mission Planner and TitanPlanner.

## Download

Windows only. Both downloads include an MSI installer (`DHHPlanner-Installer.msi`) and a zip (`DHHPlanner.zip`).

- **Latest release** (stable): https://github.com/mrhim08/DHHPlanner/releases/latest
- **Development build** (prerelease, rebuilt on every push to `development`): https://github.com/mrhim08/DHHPlanner/releases/tag/development-build

The installed app checks these releases for updates. DHHPlanner keeps its settings in its own folders (`Documents\DHHPlanner`, `ProgramData\DHHPlanner`) and does not import settings from Mission Planner or TitanPlanner.

### Upgrading from an install made before the folder was locked (release 1.3.9845.16087 or earlier)

Run the new MSI once. An in-app update cannot lock the folder of these older installs, so only the installer does. Close DHHPlanner and any Explorer window first, then run `DHHPlanner-Installer.msi`. The installer asks for administrator permission and installs only in `Program Files (x86)\DHHPlanner`.

The old install folder is moved to `DHHPlanner old files`, next to the new one (an earlier folder of that name becomes `DHHPlanner old files <number>`). If you had your own plugins, copy them back to `Program Files (x86)\DHHPlanner` (as administrator), then delete the old folder. If setup says it could not move the old folder, close DHHPlanner and every Explorer window and run it again.

After that, an update from inside DHHPlanner deletes every `.dll` and `.exe` the release does not list, in every subfolder, including plugins you added; copy them back after each in-app update. Updating by MSI keeps them. If an in-app update fails, DHHPlanner puts the previous version back and opens again: update again, and if it does not open, run `DHHPlanner-Installer.msi`. If the update's window was closed halfway, run `Updater.exe` in the install folder again to finish it.

## Main features

- The DHH panel, a tab in the Flight Data screen: the aircraft profile for the connected vehicle and its preflight checklist. The tab only reads telemetry and sends nothing to the vehicle.
- TitanPlanner's reworked HUD, 3D map, parameter editor, Motor Setup, USB auto-connect, offline map packs, fixed-wing autoland sequence and multi-aircraft tools.
- DHH Log Viewer: View Log in the Logs tab opens a log in a viewer built into the app. It works offline. (If the app's browser crashes, in this viewer or in any other web page, the crash data stays on the computer.)
- DHH branding: icon, splash screen and default theme.
- Self-update from this repository's releases.

See [CHANGES.md](CHANGES.md) for the full list.

## Aircraft profiles

An aircraft profile holds an aircraft's preflight checklist and warning limits. No profile ships with the application yet. To use one, put it in `<data folder>\dhh-aircraft\<id>\` (the data folder is `Documents\DHHPlanner`). The DHH tab can also read profiles from another folder (one sub-folder per aircraft, each with a `profile.json`): use "Chọn thư mục..." in the tab; the choice is remembered per computer and "Mặc định" goes back to the default. A profile without `match.firmware` or `match.requireParams` is skipped. The checklist shows pass or fail for each item and a total. The optional `flightStatus` key of `profile.json` is shown above `status`. Without a profile the DHH tab says so. A draft eCobra profile is kept in [DHH/profiles-draft](DHH/profiles-draft) and is not confirmed.

## Build from source

Requires Windows, Visual Studio 2022 and MSBuild (see `AGENTS.md`).

```bat
git clone https://github.com/mrhim08/DHHPlanner.git
cd DHHPlanner
git submodule update --init
.nuget\nuget.exe restore MissionPlanner.sln
msbuild -v:m -restore -t:Build -p:Configuration=Release MissionPlanner.sln
```

The output is in `bin\Release\net461\`. To run the MAVLink tests CI runs, see the Tests section of `AGENTS.md`. Contributors should read `AGENTS.md` and `DHH_AGENTS.md` first.

## Branches and upstream

- `development`: work in progress. Each push publishes the `development-build` prerelease.
- `master`: releases. Each push publishes a `DHHPlanner-<version>` release.

TitanPlanner (`Titan-Dynamics/TitanPlanner`, branch `development`) is the only upstream source of updates; it brings in ArduPilot Mission Planner changes itself. DHHPlanner does not merge ArduPilot/MissionPlanner directly. When a Mission Planner fix is needed before TitanPlanner has it, that commit is cherry-picked and listed in `CHANGES.md`.

## Bugs and contact

Report bugs and requests as [GitHub issues](https://github.com/mrhim08/DHHPlanner/issues). For other contact: dhhobbiesvietnam@gmail.com.

## License and credits

DHHPlanner is free software under the GNU GPLv3; see [COPYING.txt](COPYING.txt).

- Mission Planner: Michael Oborne and the [ArduPilot](https://ardupilot.org) contributors.
- TitanPlanner: [Titan Dynamics](https://github.com/Titan-Dynamics/TitanPlanner).
- Live ADS-B traffic: [adsb.fi](https://adsb.fi) open data (personal, non-commercial use). US temporary flight restrictions: the FAA's [TFR list](https://tfr.faa.gov). Motor frame diagrams: [ArduPilot documentation](https://ardupilot.org/copter/docs/connect-escs-and-motors.html) (CC BY-SA 3.0).
