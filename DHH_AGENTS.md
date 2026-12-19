# DHH_AGENTS.md

Fork-specific instructions for coding agents (Claude Code, Codex, ...) working on **DHHPlanner**,
DHH RC Lab's product built on TitanPlanner (Titan Dynamics), which is a fork of ArduPilot Mission Planner
(chain: ArduPilot -> Titan -> DHHPlanner). Read `AGENTS.md` first (it is Titan's, inherited) for the codebase
(build, architecture, the `#if !LIB` trap, WinForms triplets, localisation). This file is
DHH-owned: neither Titan nor upstream touches it, so keep fork knowledge here, not in `CLAUDE.md`.

## Product identity

| Item | Value | Where |
|---|---|---|
| Product name | `DHHPlanner` | `ExtLibs/Utilities/Settings.cs` (`AppConfigName`, also names the user data folder `Documents\DHHPlanner`), `Program.cs` (`name`, drives splash + window title) |
| Company | DHH RC Lab | `Properties/AssemblyInfo.cs`, `MissionPlanner.csproj` metadata, `wix/Program.cs` Manufacturer |
| MSI UpgradeCode | own GUID, never reuse upstream's | `wix/Program.cs` |
| Exe name | still `MissionPlanner.exe` (on purpose: fewer upstream conflicts; Updater depends on it) | — |
| Default theme | `DHH.mpsystheme` (Brand Rev04 palette: blue `#0F5CA7`, orange `#F79421`, banner `#08365F`, outline `#00B8FF`) | repo root, `MainV2.cs`, `Utilities/ThemeManager.cs` |
| App self-update | GitHub Releases of `mrhim08/DHHPlanner` | `app.config` `UpdateLocation*` keys, `Utilities/Update.cs` |
| First-run defaults | `HandleDhhEditionUpgrade()` runs once (setting `dhh_edition`): DHH theme and the Params/Video/Tuning/Inspector tabs shown | `Program.cs` |
| Splash | `dhh_logo.png` (Rev04 splash, 1280x800, embedded in `Splash.resx` as `dhhLogo.Image`; the form is 640x400, the version and credit labels sit in the bottom strip); "Version: DHH x.y" | `Splash.cs`, `Splash.Designer.cs`, `Splash.resx` |
| Brand images | From the DHHPlanner Brand Rev04 pack (blue icon-light, dark horizontal logo, dark splash); the 16/24/32 px icon entries come from the owner's hand-drawn "DH" small icons, recolored to `#0F5CA7`. App icon: `mpdesktop.ico` (16/24/32/48/64/128/256), `mpdesktop44.png`, `mpdesktop150.png`. Main-menu logo (600x94, click opens the GitHub repo): `Resources/0d92fed790a3a70170e61a86db103f399a595c70.png` (`Properties/Resources.resx`, used in `MainV2.cs`) | repo root, `Resources/` |
| Network identity | ADS-B User-Agent `DHHPlanner` plus public contact `dhhobbiesvietnam@gmail.com` (adsb.lol wants contact info in the User-Agent) | `ExtLibs/Utilities/adsb.cs` |
| Offline map pack | writes tag `DHHPlanner.OfflineMapPack`; the reader does not check the tag, so Titan packs load | `Utilities/OfflineMapPack.cs` |
| Credits | Michael Oborne copyright kept; no Titan personal credits in assembly metadata (`HUD.cs` header still says "Modified by Mohammad Adib": GPL notice, keep) | `Properties/AssemblyInfo.cs` |

DHHPlanner keeps its settings separate from stock Mission Planner on purpose, so both can be
installed side by side. Do not add a settings migration from "Mission Planner" or TitanPlanner:
`Settings.PreviousAppConfigNames` (Titan's `DataFolderMigration` mechanism) stays empty. The MSI only
upgrades/removes DHHPlanner (own UpgradeCode); Titan's `KeepStockMissionPlanner` / old-Titan-removal
upgrade logic was removed from `wix/Program.cs` on purpose.

Vehicle-firmware and parameter-metadata downloads must keep pointing at ArduPilot servers. Only
the application self-update keys point at DHH.

## Fork features and where they live

| Feature | Files |
|---|---|
| DHH panel (FlightData tab "DHH"): the aircraft profile and its preflight checklist (pass/fail per item and a total); reads telemetry only, sends nothing to the vehicle | `DHH/DHHPanel.cs` (compiled into the exe, desktop only) |
| Aircraft profiles | Confirmed profiles: `DHH/dhh-aircraft/<id>/profile.json`, `checklist.json`, `params/*.param`, copied to the output as `dhh-aircraft\` (none yet); a folder of the same name in the user data dir overrides it. The DHH tab can read another folder instead (`ProfileFolder`, setting `dhh_profile_folder_<MACHINE>`, only `A-Z 0-9 _` because `Settings.Save` silently drops keys with other characters; read in the background; a chosen folder that is gone yields no profiles, never the default; changing it is refused while a folder read is loading or while the vehicle is armed or was last seen armed, and a last-seen-armed latch keeps it locked after the link is lost). Unconfirmed drafts (eCobra) live in `DHH/profiles-draft/<id>/`, are not packaged, and `Program.CleanupFiles` deletes an install's old `dhh-aircraft\ecobra`. Only move a profile into `DHH/dhh-aircraft/` once the design team confirms it, and then remove the eCobra delete block in `Program.CleanupFiles` |

### DHH panel safety rules (do not weaken)
- The tab sends no command to the vehicle: no mode change, ARM/DISARM, parameter write or MAVLink command
  (`DHH/DhhTabSlimTests.cs` scans the IL of `DHHControl`). It only subscribes to VIBRATION.
- The checklist total is "ĐẠT" only with a live link (packet < 2 s old), every auto check passing, every manual
  item ticked, and the built-in prearm/GPS/EKF/profile-match checks passing even if a profile's
  checklist omits them. Unknown/no-data counts as fail.
- The profile folder cannot be changed while the vehicle was last seen armed.
- No blocking MAVLink call on the UI thread or in `Loop()`; every handler is wrapped so the
  plugin can never crash the app.

## Upstream sync
- Remotes: `titan` = `Titan-Dynamics/TitanPlanner`, `upstream` = `ArduPilot/MissionPlanner` (kept to read and cherry-pick from); work on `development`.
- The only update source is `titan/development`: merge it into `development` (Titan merges ArduPilot regularly, so this brings
  both). Never merge `upstream/master` or Mission Planner directly. When a Mission Planner fix is needed before Titan has it,
  cherry-pick that commit alone and add a line for it to `CHANGES.md` (Reliability Fixes Over Upstream, naming the PR or commit).
- Conflict rule: **DHH identity, Titan UI, upstream fixes.** Keep DHH's name/GUIDs/URLs/theme/logos, keep
  Titan's UI and features, take upstream's fixes. Re-check every row of "Product identity" afterwards, and
  re-run `git grep -n -i -E "titan|titanuas|titandynamics"` for identity that crept back in (Titan's logos,
  `titandynamics.aero` links, `TitanPlanner-*` release names, Tornado/Proton icons, its contact address).
- Keep DHH changes in new files (`DHH/`) and hook into Titan/upstream files with as few lines as possible;
  `GCSViews/FlightData.cs` and `MainV2.cs` are the main conflict hot spots.
- Preserve each file's existing line endings and BOM; never reformat whole upstream files.

## Behavior to keep when merging Titan
Each has a test in `MissionPlannerTests/` (the files below); after a merge, check the code still does this:
- **No usage statistics.** `Tracking.OptOut` in `ExtLibs/Utilities/Tracking.cs` is `get => true; set { }`; `queue` and
  `client` stay (the test reads them); `ApiKey` is empty; the opt-out box `chk_analytics` in `ConfigPlanner` is hidden. (`Utilities/TrackingOptOutTests.cs`)
- **Click on a waypoint to go there is off by default**: `Map2DSettings.ClickWaypointGoThere` and the Reset in
  `Map2DSettingsDialog`. (`Controls/Map2DSettingsTests.cs`)
- **The DHH tab is a plugin tab placed by upstream's default**: nothing in `FlightData` names `tabDHH`
  (`HudTabDefaults` is Titan's list), so the tab goes at the end of the HUD's tabs at first. `DHHPanel` writes no tab setting, and
  `FlightData.saveTabControlActions()` (called by plugins) creates no `FlightData_*Tabs` key. (`Utilities/DhhTabSaveTests.cs`) (`Utilities/DhhTabDefaultsTests.cs`)
- **A joystick never starts from another vehicle type's file**: `JoystickBase.LoadConfig` never takes another type's
  file, the file with no type included (it is Other vehicles'); with none it uses the defaults (`NewestSaved` is only
  for `DefaultConfigType`). The joystick page follows the vehicle's type whenever the joystick is not enabled and
  holds another (`FollowVehicle`: after Disable or a stop on its own), when it opens (`OpenConfigJoystick`) and on
  Enable (`FollowVehicle` before `start`). (`ArduPilot/JoystickLoadConfigTests.cs`, `JoystickSetupVehicleTests`)
- **View Log opens the in-app log browser** (`LogBrowse`), no website: no `LogViewerWindow`, no web address of a log
  viewer in the build. (`Controls/LogViewerRemovedTests.cs`)

## Known gaps (to do before the first release)
- Release packaging: the CI zip (`7z a ... *`) and the MSI (`wix/Program.cs`) now include
  `dhh-aircraft/**/params/*.param`; no profile is packaged yet; the legacy `create.bat` 7z line re-adds `dhh-aircraft` after its `*.param`
  exclusion. Not yet exercised on a real CI run.
- `.github/workflows/main.yml` publishes `DHHPlanner.zip`, `DHHPlanner-Installer.msi`, `version.txt`, `checksums.txt`
  to `development-build` (push to `development`) and `DHHPlanner-<version>` (push to `master`) of
  `mrhim08/DHHPlanner`; untested until the first run. Release notes list all non-ArduPilot commits (including
  Titan's) as DHHPlanner's; add a `titan` split in `.github/scripts/release-notes.sh` if that gets noisy.
  Linux/mac/android workflows only publish in the ArduPilot repository.
- `ExtLibs/Installer` (web installer project) still downloads and installs stock Mission Planner;
  do not ship it until it is re-pointed.
- `MainV2.cs` Windows XP branch still sets update URLs to `firmware.ardupilot.org/MissionPlanner/xp/`.
- The tlog thumbnail shell handler (CLSID in `wix/Program.cs`, cache in
  `ProgramData\Mission Planner\tlogimagecache`) is shared with stock Mission Planner.
- Branding: app icon, menu logo, splash and theme colors are DHH's (see "Product identity"). Plane/copter
  map icons are upstream's generic images (`Resources/planetracker.png`, `quad2.png`) drawn by Titan's marker code;
  check the size looks right. Titan's tab icons and `Resources/acc_*.png` calibration pictures are Titan-made art
  (the PNGs carry a Titan developer's local file path in their metadata); replace them when DHH has its own.
- Splash form has no window icon (`$this.Icon` resource dropped with the logo swap; harmless).
- File associations `.tlog`/`.log`/`.dfbin`: whichever of DHHPlanner / Mission Planner / TitanPlanner is installed last owns them.
- Android/linux/mac workflows only run or publish in the ArduPilot repository.

## CHANGES.md
`CHANGES.md` is the user-facing summary of what DHHPlanner adds over upstream, describing how it
behaves today (not a changelog). Update it, and `README.md` when user-facing, whenever a fork
feature lands. `ChangeLog.txt` is upstream's and is not maintained here.
