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
- The log viewer has a second repository to merge first: see "Upstream sync, both repositories" below.

## Behavior to keep when merging Titan
Each has a test in `MissionPlannerTests/` (the files below); after a merge, check the code still does this:
- **No usage statistics.** `Tracking.OptOut` in `ExtLibs/Utilities/Tracking.cs` is `get => true; set { }`; `queue` and
  `client` stay (the test reads them); `ApiKey` is empty; the opt-out box `chk_analytics` in `ConfigPlanner` is hidden. `UsageStats.Start` returns at once while `OptOut` is true, so
  `AppRuns` keeps no run files. (`Utilities/TrackingOptOutTests.cs`, `Utilities/UsageStatsOptOutTests.cs`)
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
- **No page of Titan's website is in the app**: the TitanLRS web flasher (`ConfigTitanLRS.cs` and its line in
  `InitialSetup.cs`) is not here. If Titan changes that file, git reports a modify/delete conflict: delete it again.
  (`Controls/LogViewerWindowTests.cs`, `check-upstream.ps1` check 2)
- **The error box sends nothing**: `Program.handleException` shows `ShowWithCopy` with OK and Copy only: no question, no
  POST, no `vps.oborne.me`, no `mail.php`. Its stack code is `ExitGuard`'s now. (`Utilities/NoErrorReportTests.cs`: neither
  string is in the build, so a merge that brings the report back turns it red)
- **The app closes whole and ends**: `Update.QuitForUpdate` closes `MainV2` (`Application.Exit` only with no main window);
  `MainV2.OnFormClosed` is `base`, `ExitGuard.Start()`, then the joystick (`JoystickBase.Stop`); `ExitGuard` ends the process
  once the windows are closed, after `Program.Finish` (once) and the settings file. (`Utilities/QuitForUpdateTests.cs`,
  `FormClosedOrderTests.cs`, `ExitGuardTests.cs`, `ProgramFinishTests.cs`, `ArduPilot/JoystickStopTests.cs`)
  With the joystick on, `OnClosing` waits for the sender thread (`WaitForJoystickSend`, 2 s at most) before the pages are
  disposed: if the joystick is still enabled it ends with `clearRCOverride()`, so the RC gets every channel back (the
  sender and `clearRCOverride()` share `JoystickBase.SendLock`, so no steering packet follows a release until the
  joystick is enabled again).
  Disconnect (`doDisconnect`) calls `MainV2.ReleaseJoystickFor(comPort)` before `comPort.Close()`: with the joystick on and
  the link the one it sends to, open, it reads the link's vehicle and stream, then turns the joystick off at once, both
  on the calling thread (`JoystickBase.TurnOff(link)`: `enabled` false, the link's overrides at 0, `EnabledChanged`; no
  lock, nothing sent). The release's 9 packets then go on a pool thread (`ReleaseChannels(link, mav, stream, stop)`,
  which sends and changes nothing else), waited on for 2 s at most, then stopped with a warning; `ReleaseJoystickFor`
  returns that `Task` (`null` when there is nothing to release, or on an error), so a caller can tell when a release
  left running has ended. They go to that link, vehicle and stream only: a link the app switches `comPort` to, a vehicle
  it selects or a stream it gives the link meanwhile gets none of them. `clearRCOverride()` (Disable, a lost joystick)
  changes the state the same way at the call, on the calling thread and with no lock, before it waits for
  `JoystickBase.SendLock`; closing the app calls it already holding `SendLock`, so it waits for a release in progress
  first and raises `EnabledChanged` under that lock. It then sends the release to the link, vehicle and stream it read
  at the call, nothing if the joystick is enabled again by the time it has the lock, and no more once a packet finds it
  enabled again. Every steering and release packet of the joystick is checked under `MAVLinkInterface.writelock` just
  before it is written, with the link's stream it was built for: a steering packet (`SendSteering`, in the
  RC_CHANNELS_OVERRIDE send and the MANUAL_CONTROL send of `joysticksend`; in SITL mode each calls `SITL.rcinput()`
  instead, a UDP datagram to the simulator and not a packet on the link) needs `enabled`, a release packet of Disconnect
  no stop, one of `clearRCOverride()` a joystick not enabled again. So a steering packet that was waiting for that lock
  is not written after `TurnOff`, a release packet not after the stop, nor one of `clearRCOverride()` once the joystick
  is enabled again, and none goes into a stream the link is given later (a reconnect reuses the same
  `MAVLinkInterface`). The joystick stays off after a reconnect until Enable. Limits: a write already in the old
  stream's `Write` cannot be called back; the `BaseStream` setter takes no lock, so a short gap is left between the
  check and the write; a link stuck for more than 2 s gets no more of the release of Disconnect once it is stopped
  (packets written before the stop may have arrived); if none did, the vehicle's override ends by `RC_OVERRIDE_TIME`,
  unless that is -1 (never), when the last sticks stay held; the release of `clearRCOverride()` has no time limit
  (Disable, on the window's thread, waits until a stuck link comes free). For a merge from upstream: take `SendLock`
  before `writelock`, never the other way round, and no lock in `TurnOff`;
  keep `SendSteering` in the two sends of `joysticksend`; every steering and release packet of the joystick raises
  `OnPacketSent` under the link's write lock, so a handler added there must not wait for the window's thread (a
  synchronous `Invoke`), or it holds the sender and the release; the handlers there now, in `MAVLinkFieldGraph` and
  `MAVLinkInspectorControl`, only store the packet. Closing the app raises `EnabledChanged` under `SendLock`, so a
  handler added there must not wait for the window's thread either; the one there now, in `ToolStripJoystickButton`,
  only posts to it (`BeginInvoke`).
  (`ArduPilot/JoystickReleaseTests.cs`)
  When the app changes links by itself, `MainV2.SerialReader` calls `MainV2.SwapTo(port)` where Titan has
  `comPort = port;`; keep that call in a merge. A joystick that is on is turned off before `comPort` changes, and looked
  for once more after it; nothing is sent and the HUD says so. It stays on if the closed link never had a vehicle, or no
  other link is open. In `JoystickBase.cs` a reading acts on the link it started with: keep the local `Interface` of
  `mainloop` (it hides the property, so Titan's lines use it as they are), set after the wait and before `enabled` is
  looked at, and the link handed from `DoJoystickButtonFunction` down to `ProcessButtonEvent`, whose parameter has that
  name too; a new button function needs nothing more, but a call out of `mainloop` that acts on the link must be given
  it. In `start` keep the link read first, compared before `enabled` is set and read again after it: if it has changed,
  the joystick stays off, unless that link never had a vehicle. Keep `StartingFor`, which holds `SendSteering` to that
  link until `start` has read it again, the barrier after it in `start` and the one in `SwapTo`, `LinkChanging`, so that
  no steering packet is written to the new link while `SwapTo` changes from a link with a vehicle (one already past the
  check for the old link may still be written to the old link; from a link that never had a vehicle the flag is not
  set), and the command line's
  `JoystickSetup.StartFromCommandLine`, where the joystick is the app's before `start`. In `JoystickSetup.cs` keep `SetEnabled(on)`, which does what was
  clicked and not the opposite of the state, for the page and for `ToolStripJoystickButton.FillMenu`, and
  `OffIfLinkChanged` before `start` and after it in both ways to enable. Enable is for the link at the click:
  `FillMenu` reads it in the click event, before `RunLater`, and passes it to `SetEnabled`.
  In `getDevices` and `getJoyStickByName` keep the looks at `DeviceLister`, which keeps the joystick page's tests off
  the computer's joysticks. In `start` keep the `return false` while the last reading loop has not ended, and
  `StillReading`, by which the page leaves the device alone (`ArduPilot/JoystickLoopRestartTests.cs`,
  `ArduPilot/JoystickSetupBusyEnableTests.cs`, `ArduPilot/JoystickReleaseTests.HeldPressRestart.cs`).
  (`ArduPilot/JoystickReleaseTests.LinkSwap.cs`, `ArduPilot/JoystickSetupVehicleTests.LinkSwap.cs`,
  `ArduPilot/JoystickSetupVehicleTests.LinkSwapMoment.cs`, `ArduPilot/JoystickSetupVehicleTests.Devices.cs`,
  `ArduPilot/JoystickSetupVehicleTests.DevicesChecks.cs`, `ArduPilot/JoystickReleaseTests.StartWindow.cs`,
  `ArduPilot/JoystickCommandLineTests.cs`, `ArduPilot/JoystickDeviceListIlTests.cs`,
  `ArduPilot/JoystickDeviceListIlCheck.cs`, `ArduPilot/JoystickReleaseTests.LinkChanging.cs`,
  `ArduPilot/JoystickReleaseTests.CommandMoment.cs`, `ArduPilot/JoystickReleaseTests.SwapThrows.cs`)
- **The Updater changes every file or none**: upstream's `UpdateFiles` in `Updater/Program.cs` is `UpdateSwap` here
  (`Utilities/UpdateSwap.cs`, also linked into `Updater/Updater.csproj`); a conflict there is resolved by taking the fix
  into `UpdateSwap.cs`. `Updater/Program.cs` only calls it, with `UpdateSwap.Turn` first. `UpdateDownload.DeleteLeftovers`
  clears stale `*.new` before the download, and fails it when one can't go. (`Utilities/UpdateSwapTests.cs`,
  `UpdateSwapTurnTests.cs`, `UpdateDownloadLeftoverTests.cs`)

## Log viewer
View Log (FLY, Logs tab; a row of the Log Index) opens `Controls/LogViewerWindow`: DHH Log Viewer, an offline build of
the UAV Log Viewer, in a WebView2 window. The viewer's source is the fork `mrhim08/DHH-UAVLogViewer` (its own
`DHH_AGENTS.md` says how it differs from Titan's). A `.log` text log goes to `LogBrowse` instead (Log Index only).

How it works:
- `LogViewer\viewer.zip` sits beside the exe. `LogViewerAssets.Extract` unpacks it to
  `%LOCALAPPDATA%\DHHPlanner\LogViewer\<hash8>` (first 8 hex digits of the zip's SHA-256; a `.complete` marker). The
  page is served at `https://viewer.dhhplanner.example/` (WebView2 virtual host, `DenyCors`).
- The log is served at `https://logs.titanplanner.example/<file name>` from `%LOCALAPPDATA%\DHHPlanner\LogViewerLog\<8hex>`,
  a folder that holds only that log (hard link, or a copy where a link is not possible). Requests to a virtual host do
  not pass `WebResourceRequested`, so the folder, not a filter, keeps the log's neighbors out of reach. Older folders
  go when a log opens and when the window is disposed.
- `LogViewerWindow.cs` is Titan's file with a few lines changed (`check-upstream.ps1` allows 8). `ViewerNetworkPolicy`
  (pure logic) decides which requests and navigations are allowed; `LogViewerAssets.Apply` installs the filters (requests, navigations, new windows) before each navigation.

No data leaves the machine, in five layers:
1. The viewer has no outside code or address: a CSP in its `index.html`, and `scripts/check-dist.mjs` in the fork
   fails the build on any forbidden string or channel.
2. The window may only reach `viewer.dhhplanner.example` and the one log (`ViewerNetworkPolicy`).
3. The browser is its own, in `%LOCALAPPDATA%\DHHPlanner\WebView2Viewer`, started with
   `--host-resolver-rules="MAP * ~NOTFOUND" --webrtc-ip-handling-policy=disable_non_proxied_udp` (no DNS, no WebRTC UDP).
   `Prepare` takes `WEBVIEW2_USER_DATA_FOLDER` away for the one call that creates the browser, because that variable
   wins over the folder `CreateAsync` is given. The spelling `--force-webrtc-...` does nothing. `Apply` refuses any
   browser that is not in that folder. The browser has `IsCustomCrashReportingEnabled = true` too (`BrowserOptions()`),
   so Windows has no report to send: with it on, 27 crashes left no Windows Error Reporting report and the dump stayed
   on the computer (not measured with it off).
4. CI: the `viewer` job has no permissions, `zipsha256=` in `LogViewer\UPSTREAM` pins the zip, and the Node version
   (22.24.0) is the same in `.github\workflows\main.yml` and `LogViewer\build-viewer.ps1`: change both or neither.
5. The browser starts without its `EBWebView\Local State`: with that file kept, the browser process itself connects to
   Microsoft from the second opening on. `Prepare` waits at most 3 s for the browser of the window closed last to exit
   (`WaitForBrowser`; it writes the file back as it ends, 0.3 to 1 s after its window closed), then `DropLocalState`, then
   creates the browser (`Prepare` returns the `CoreWebView2Environment` task). This is in `DHH/LogViewerAssets.cs`, never in `Controls/LogViewerWindow.cs`. The page's own data stays.

Measured 2026-12-23 on WebView2 159 with the real window: 0 of 28 openings had any connection, UDP byte or DNS answer from
outside (10 reopened after 8 s, 6 after 0.1 s, 6 after 0.5 s, 6 after 0.1 s with a 108 MB log), against 22 of 22 before
layer 5. Loopback is blocked too. Without the arguments the browser itself sends about 20 kB each time to
`edge.microsoft.com` and `config.edge.skype.com`. No outside page or new window can be opened from the viewer.
Also measured 2026-12-23 with the crash option on (the browser process has `--edge-webview-disable-crash-reporting=1`):
27 crashes in a test window with the viewer's arguments, 15 of the renderer and 12 of the browser, left no Windows Error
Reporting event, report folder or WerFault process. The 23 on a new profile made no connection, nor did the 12 openings
after a crash with `Local State` dropped as `Prepare` drops it (the dumps stayed as they were); with `Local State` kept,
as a control, 6 of 6 reopenings connected. The real window, 34 more openings (20 of a Release build): 0 connections,
0 DNS, 0 UDP bytes. The browser's net log has three UDP sockets an opening, each only a `connect` to one fixed IPv6
address (its check that IPv6 works, which fails on this computer), with no byte sent or received.
The other web pages, measured 2026-12-23 on WebView2 159 with a `ConfigWebPage` using the default
`BrowserEnvironment()` in a test window on `about:blank`: the browser process has
`--edge-webview-disable-crash-reporting=1`, also in a folder first opened without the option (3 of 3). 24 crashes, 18 of
the renderer and 6 of the browser, left no Windows Error Reporting event, report folder or WerFault process. No TCP
connection of the crash handler to outside the computer was seen. Each crash left one dump. After
`Browsers.ClearCrashDumps` the browser opened again in the same folder and a new crash left a dump (3 of 3).
Measured again on 2026-12-24 with the same result: 30 crashes, 22 of the renderer and 8 of the browser, left no Windows
Error Reporting event, report folder or WerFault process, and no TCP connection of the crash handler to outside the
computer was seen; each left one dump. The option was on in a folder first opened without it (3 of 3). After
`Browsers.ClearCrashDumps` the browser opened again in the same folder and a new crash left a dump (4 of 4; in one, a
browser dump lay between two renderer dumps and did not fit, and the clearing deleted it and the older one too, though
that one would have fit).

Limits:
- Encrypted DJI logs cannot be read (that needs a key server).
- No satellite imagery: only the bundled NaturalEarth base map.
- Graphs in a window of their own (the graph's toolbar has no button for one) and links to other sites are blocked.
- When the app is killed, the hard link of the last log stays until the next time a log opens.
- A window closed before its browser is up, then reopened within a second, may connect that once (nothing of the log goes
  with it).
- If the viewer's browser crashes, its dump stays in `%LOCALAPPDATA%\DHHPlanner\WebView2Viewer\EBWebView\Crashpad\reports`
  (5 to 9 MB each as measured, on the browser of the other pages). The app's other web pages (AM32, EdgeTX Buddy, LRS
  backpack, Motor Setup guide) have the option too:
  `ConfigWebPage.BrowserEnvironment()` returns `Browsers.SharedEnvironment()` (`Browsers.SharedOptions()`), in the folder
  `WEBVIEW2_USER_DATA_FOLDER` names. When the app opens, `Browsers.ClearCrashDumps` (`Program.Start`) keeps each
  browser folder's files there with the extension `.dmp` within 30 MB (`Browsers.DumpLimit`), the newest; a dump made while
  the app runs stays until the next time it opens. (`DHH/BrowsersTests.cs`)
- The browser of those other pages (the WebView2 runtime) connects on its own, whatever page it shows, `about:blank`
  too; nothing seen went to Titan or PostHog. Measured 2026-12-24 in a test window with its net log, for 60 s after
  the page had loaded, nothing clicked: `about:blank`, AM32, EdgeTX Buddy and the Motor Setup guide, 12 openings in
  new folders and 15 in folders used once before (the app's is a used one). The words `titan` and `posthog` are in
  none of the net logs, and no TCP connection seen was to an address that `titandynamics.aero`,
  `titan-dynamics.github.io` or `us.i.posthog.com` resolved to on 2026-12-25. One of the 27 could not be judged whole:
  two connections had no name, and one UDP socket was not in the net log.
- What that browser connects to by itself (what each is for is inferred from names and paths): `edge.microsoft.com`
  (component updates, about 60 s after it opens); in a new folder `config.edge.skype.com` (its configuration; the
  request has an ID that was the same in 12 new folders); on the three websites `*.smartscreen.microsoft.com`
  (SmartScreen's checks, on EdgeTX Buddy also its telemetry); not at every opening, downloads over port 80 from
  `msedge.b.tlu.dl.delivery.mp.microsoft.com` (content-delivery networks' addresses); and in a folder used before, 2
  or 3 connections of the main browser process to Microsoft's Exchange Online ranges, which its net log does not have
  (the Windows DNS cache had their address under `substrate.office.com` at 14 of 15 openings; judged on 2026-12-22
  most likely the Microsoft account's profile and picture, not proven). At every opening it also looks up the name
  `wpad` (proxy auto-detection). What the POSTs and those last connections send is not known.
- Those pages' own servers: AM32 `am32.ca`, `matomo.am32.ca` (its usage statistics), `api.iconify.design`; EdgeTX
  Buddy `buddy.edgetx.org`, `cloudbuild.edgetx.org`, `api.github.com`, Google Fonts, `cloudflareinsights.com`
  (Cloudflare's statistics); the guide `ardupilot.org`, `firmware.ardupilot.org`, `plausible.ardupilot.org` (its
  statistics), `i.creativecommons.org`, `licensebuttons.net`, `www.paypalobjects.com`.
- Not measured there: the LRS backpack page (it needs the radio's WiFi; with no answer from `10.0.0.1` the app starts
  no browser), connections shorter than about 60 ms outside the net log, what a Windows service does for the browser,
  anything after the first minute or a click, another computer or user, and what the app's own code sends (its usage
  statistics are off, `Tracking.OptOut`). Only View Log's browser is set up to make no connection.
- If the app's shared browser environment cannot be created (no WebView2 runtime), a page that is open keeps that error
  until it is opened again.
- A user who sets `WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS` on the machine can change the arguments (that is how the net
  log below is switched on).

Measure the network before a release: set that variable to
`--log-net-log="<file>" --net-log-capture-mode=Everything` (keep the quotes: a path is cut at its first space, and the
file of that name is overwritten), start DHHPlanner, open a log, close the window, then read the
file for DNS, socket and UDP events. Expect no DNS, no TCP and no UDP payload to the outside. Requests the browser itself starts to config.edge.skype.com, which fail, and a few UDP_CONNECT entries with error -109 and no bytes sent are normal. The tool that reads it is
internal and not in the repository. Clear the variable afterwards.

Tests: `Controls/LogViewerWindowTests.cs`, `DHH/LogViewerAssetsTests.cs`, `DHH/DropLocalStateTests.cs`,
`DHH/WaitForBrowserTests.cs`, `DHH/ViewerNetworkPolicyTests.cs`,
`Utilities/UsageStatsOptOutTests.cs`.

## Upstream sync, both repositories
Order matters: the fork first, then DHHPlanner. Ask the owner before every `git push`. All commands run in
PowerShell from the repository's folder. Node 22.24.0 runs through `npx`; the quoted text after `-c` is the command.
The sibling folders are `DHHPlanner` and `DHH-UAVLogViewer`.

### 1. The fork (`DHH-UAVLogViewer`, remote `titan` = `Titan-Dynamics/UAVLogViewer`)
```powershell
git status --short                      # must be clean
git fetch titan
git merge --no-edit titan/main          # on conflict: DHH identity and no outside connection win
git submodule update --init --recursive
git diff ORIG_HEAD HEAD --stat -- package.json package-lock.json   # then read the full diff of both
```
Read the `package-lock.json` and `package.json` diff by eye. The pinned hashes do not catch a malicious npm package
that is already in the lockfile: look for new packages, changed `resolved` hosts and new install scripts. Then:
```powershell
npx -y -p node@22.24.0 -p npm@10 -c "npm ci --ignore-scripts"   # only when the lockfile changed
npx -y -p node@22.24.0 -p npm@10 -c "npm run unit"            # 807 passed, 2 skipped at last count
npx -y -p node@22.24.0 -p npm@10 -c "npm run lint"
npx -y -p node@22.24.0 -p npm@10 -c "npm run package"           # builds, runs check-dist, writes viewer.zip + .sha256
npx -y -p node@22.24.0 -p npm@10 -c "node scripts/check-reproducible.mjs"   # ends with "0 different"
git status --short                      # the merge made its own commit; commit here only what you changed after it
git push origin main                    # ask the owner first
```
If check-dist reports a string, find which Titan change brought it; do not add
it to the allowed list to get past it. After a merge, `npm run package` may give a new SHA-256: that is expected, and
step 2 records it.

### 2. DHHPlanner (remote `titan` = `Titan-Dynamics/TitanPlanner`)
```powershell
git status --short                      # commit or set aside your own changes first
git fetch titan
git merge --no-edit titan/development
LogViewer\build-viewer.ps1 -Source ..\DHH-UAVLogViewer -UpdatePin
.github\scripts\check-upstream.ps1 -Viewer ..\DHH-UAVLogViewer   # every check must PASS
msbuild -v:m -restore -t:Build -p:Configuration=Release MissionPlanner.sln
vstest.console.exe bin\Release\net461\MissionPlannerTests.dll
```
- `-UpdatePin` needs the fork's HEAD pushed to `origin/main` (and fetched) and a clean fork tree. It then writes `sha=`
  and `zipsha256=` into `LogViewer\UPSTREAM` and copies `viewer.zip` to `LogViewer\` (git ignores the zip; CI builds
  its own and the release job compares it with `zipsha256=`). Commit `UPSTREAM`.
- `check-upstream.ps1` is read-only and fetches nothing. Check 1 is `Controls/LogViewerWindow.cs` against
  `titan/development`: lines added plus removed, line endings ignored, at most 8. Checks 1 to 3 need only the `titan`
  remote; 4, 4b and 5 pass once `UPSTREAM` is pinned.
- Full test baseline: 7 tests fail before any change (`getFilefromNetTest`, `DetectBoardTestMany`, `DetectBoardTest3`,
  `DetectBoardTest4`, `DetectBoardTest5`, `DetectBoardTest6`, `DetectBoardTest8`) and 13 are skipped. When the external
  weather server does not answer, `MakeRequestTest` is inconclusive (one more not run), not failed.
  Any other failure is new.
- Measure the net log (see "Log viewer") before a release.
- Then `git add` the changed files, commit, and `git push origin development` (ask the owner first).

When Titan changes `Controls/LogViewerWindow.cs`, `Controls/WebWindow.cs` or `GCSViews/ConfigurationView/ConfigWebPage.cs`,
keep in DHHPlanner:
- `ViewerUrl` is `https://viewer.dhhplanner.example/index.html`, never `titan-dynamics.github.io` (that page loads
  Google Analytics; `check-upstream.ps1` check 2 looks for it).
- `BrowserEnvironment() => DHH.Planner.LogViewerAssets.Prepare(this);` in the page.
- The default `ConfigWebPage.BrowserEnvironment()` is `DHH.Planner.Browsers.SharedEnvironment();` (the other pages'
  crash data stays on the computer).
- The `DHH.Planner.LogViewerAssets.Apply(core, logPath);` line at the start of `BeforeNavigate`.
- `LogFolder(logPath)` as the folder mapped to `LogsHost` (not the log's own folder).
- `ConfigWebPage` must still offer `BrowserEnvironment`, `BeforeNavigate` and `Url` to the page, and call
  `BrowserEnvironment` once, before `BeforeFirstLoad` and before the browser starts. `BrowserEnvironment` is DHH's
  addition: if Titan rewrites `Activate`, add it back. If Titan renames the others, adapt the hooks, not the viewer's
  rules. (`GCSViews/ConfigWebPageTests.cs`)

If the diff against Titan goes above 8 lines, look at what grew before raising the limit in `check-upstream.ps1`.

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
