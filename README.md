# TuneForge

A personal Windows 11 maintenance app: disk cleanup, file tools (large files, duplicates, empty
folders, broken shortcuts, shredder), system health checks, a full hardware spec sheet, a game and performance boost, startup
manager, uninstaller with leftover cleanup, software updates and driver updates.
Built as a clean replacement for IObit Advanced SystemCare, IObit Uninstaller and Driver Booster.

- **No third-party code.** Every line was written for this app. It depends only on parts of
  Windows itself (.NET Framework 4.8, Windows Update, winget, DISM, SFC).
- **No snake oil.** No registry cleaner, RAM booster or "internet booster". The reasons and
  sources are in [docs/research-and-design.md](docs/research-and-design.md).
- **No telemetry, no account, no background service.** The only network use is Windows Update
  and winget, when you ask for them, and the check for a new version of TuneForge, when you press
  the button or turn on the daily check.
- **Small.** The installer is about 460 KB; the installed app is under 1 MB.

![The Hardware page: a map of the memory, processor, graphics card and drives, with live load](docs/hardware.png)

![The Processor tab: every core with its own load and clock, above the full specifications](docs/processor.png)

## Install

Download `TuneForgeSetup.exe` from [Releases](https://github.com/JC-delasalas/TuneForge/releases/latest),
or build it yourself with `.\build.ps1`, which puts it in `dist`. It installs for all users into `C:\Program Files\TuneForge`
(Windows asks for administrator approval once) and adds a Start Menu shortcut. Remove it any time
from Settings > Apps > Installed apps.

Options: `/currentuser` (install for your account only, no admin prompt), `/desktop` (desktop
shortcut), `/silent`, `/dir=PATH`, `/uninstall`.

TuneForge can update itself: **Settings > Check for updates**, or the switch **Update automatically**,
which looks once a day while TuneForge is open and downloads what it finds. You choose when to install,
and Windows asks for permission. An update that is not signed with this project's key is refused. Updates
come from this repository's releases.

To update by hand, run the new `TuneForgeSetup.exe` over the old install. If TuneForge is open, setup asks
it to close first; it never ends it by force, and it changes nothing unless every file can be
replaced.

Windows may show a SmartScreen notice the first time, because a personal build is not code-signed.

## Using it

The app starts **without** administrator rights. Scans, your own temp files, browser caches,
startup items for your account, the uninstaller and software updates all work that way. Actions
that touch the whole system (Windows temp and update caches, DISM/SFC repairs, restore points,
driver installs, all-users startup entries) offer to restart the app as administrator.

| Page | What it does |
|---|---|
| Dashboard | Health score from real checks, reclaimable space, startup count, pending updates, live CPU and memory. Read-only. |
| Boost | For games and heavy apps. Start a boost: Windows' power mode goes to Best performance, the background apps you ticked are closed (politely; one that asks about unsaved work is left open), and optionally a few Windows services are paused. End it and the power mode and services go back. It checks whether Windows really followed the power mode and tells you when it did not. Also Windows' own gaming switches (Game Mode, background recording) and the graphics card each game uses. No memory "cleaner" and no registry tweaks. |
| Hardware | What is inside this PC, in the spirit of CPU-Z: processor (code name, cores, caches, instruction sets), memory slot by slot, graphics, motherboard and BIOS, drives with health, screens and battery. The overview draws how the parts connect, with live load and clocks. **Worth knowing** points out what holds the PC back (single channel, memory below its rated speed, a narrow graphics slot, a 144 Hz screen at 60 Hz). **What changed** lists parts added, removed or replaced since the last visit, so you can check an upgrade. Search, plain explanations of the terms, a ten-second speed test, a stability test that checks every core's answers, memory timings and XMP imported from a CPU-Z report, a report file. Serial numbers stay hidden until you ask. |
| Cleaner | Temp files, Windows Update and Delivery Optimization caches, error reports, crash dumps, browser caches (never cookies, history or passwords), app caches, shader caches, developer caches (npm, pnpm, Yarn, pip, NuGet), Recycle Bin. You review sizes first. |
| File tools | Five tools for your personal files; Windows, programs and app data are never listed. **Large files**: your biggest files. **Duplicates**: exact copies, compared byte for byte; at least one copy always stays. **Empty folders**: folders with no file in them (never hidden ones or .git and the like). **Broken shortcuts**: Desktop and Start menu shortcuts whose target is gone. Those four remove to the Recycle Bin after you tick and confirm. **Shredder**: overwrites a file with random data and deletes it for good, with its limits spelled out. |
| Health check | Disk space, SMART drive health, memory, uptime, pending restart, Windows Update recency, antivirus, firewall, battery wear, problem devices, crash history, System Restore. Plus DISM and SFC integrity checks and repair. |
| Startup apps | Registry Run entries, Startup folders, Store-app startup tasks and logon scheduled tasks. Disables them the way Task Manager does; never deletes. |
| Uninstaller | Runs the app's own uninstaller (tick several to uninstall them one after another), then finds leftover folders and registry keys with a confidence rating. Files go to the Recycle Bin; registry keys are backed up to a `.reg` file first. |
| Drivers | Installed driver inventory, problem devices, driver updates **from Windows Update only**, restore point before install, full driver backup, links to the official MSI / NVIDIA / Intel tools. |
| Software updates | Lists and installs app updates through winget. |
| Tools | Restore point, Windows component cleanup, drive optimize, drive error check (chkdsk /scan), DNS flush, system report to a text file, power plan, shutdown timer, optional weekly cleanup, Windows tool shortcuts, activity history. |
| Settings | A never-clean list of folders and files, and how old a temp file must be (one day minimum). Settings can only make cleaning more careful. |

Everything the app changes is recorded under Tools > Activity history
(`%LocalAppData%\TuneForge\history.log`). Registry backups are in `%LocalAppData%\TuneForge\Backups`.

## Safety rules built into the code

1. Deletion only happens inside a fixed allow-list of cache folders. A central guard refuses
   drive roots, Windows, System32, WinSxS, the Installer folder, Program Files and your
   Documents, Desktop, Pictures, Music, Videos, Downloads and OneDrive folders.
2. Junctions and symbolic links are never followed, and every file's real location is verified on
   an open handle right before it is deleted, so a swapped-in link cannot redirect a delete.
3. Temp files must be untouched for 24 hours, checked again at the moment of deletion.
4. An app's cache is skipped while that app is running.
5. Leftovers are only pre-selected at the highest confidence level and are always reviewed first.
6. Drivers only ever come from Windows Update.
7. When running as administrator, the app will not launch per-user uninstallers or winget, because
   those live in places any program could have modified. Start it normally for those two features.

These rules are covered by the self-tests (`tfcli.exe selftest`), which run in a throw-away sandbox.

### What has been tested

- 308 engine self-tests in a sandbox (GitHub runs them again for every pull request), including the attack cases two security reviews raised and a
  simulated hardware upgrade on a made-up PC.
- An administrator walkthrough (27 checks) covering elevated deletion on a Windows folder, the
  all-users startup toggle, restore points, DISM, drive health counters, driver export and a
  Program Files install and uninstall.
- DISM repair and SFC were run for real once (`tools\repair-windows.ps1`) and fixed a flagged component store.
- A full click-through of the interface in standard mode, including a complete uninstall and leftover
  removal of a throw-away demo app (`tools\demo-app.ps1`).
- The installer and the app's "Restart as administrator" both raise the Windows permission prompt
  (an earlier build was refused by Windows before the prompt; see section 2.4.3 of the design notes).
  Both have been run to completion: the installer installed, and the app reopened as administrator on the same page.
- The Boost page, operated through Windows' accessibility interface in standard mode: boosts started
  and ended with the real power mode, stand-in apps closed, left open and reopened, the gaming
  switches and the graphics-card choice. As administrator (2026-12-08): the boost started and ended
  and the power mode was put back, but pausing a service failed with an internal error. After the
  fix the same test passed in full: Windows Search was paused for the boost and started again when
  it ended. Not yet run: a boost around a real game, and closing your real apps.
- On the PC this was built on, switching Windows' power mode has no effect: Windows keeps running in
  its efficiency mode whatever the setting says, most likely because the laptop maker's performance
  software decides it. The Boost page detects this and says so instead of claiming a speed-up. On
  such a PC the performance profile has to be chosen in the maker's app (MSI Center here).
- The File tools and the new Tools items, operated the same way on throw-away files: duplicates
  found and the extra copies recycled (ticking every copy is refused), empty folders recycled, a
  broken Start menu shortcut removed while a real one was left alone, two files shredded, a shutdown
  timer set and cancelled, a system report saved. As administrator (2026-12-08): the drive check ran
  to the end (4.7 minutes, no errors found), a throw-away all-users shortcut was removed, and the
  tools refused to touch personal files while elevated. Not yet run: these tools on your real files.
- The Hardware page, operated the same way: every tab, search, both switches, copy, report and
  speed test. Values were compared with Windows' own and, for the graphics card, with `nvidia-smi`.
  Checked on one real PC (this Intel and NVIDIA laptop); AMD processors, AMD and Intel graphics
  cards and desktops were checked with made-up data only. Upgrade
  tracking was run in the app on this PC's real parts against an edited earlier record. Not yet seen:
  a real part being swapped.
- Side by side with CPU-Z 2.11.1 on this PC: 32 of 33 values are the same, and the other (screen size)
  is more exact here. Run `tools\compare-cpuz.ps1 -Report <file>` on a report CPU-Z saved to repeat it.
- Readability: `tools\ui-audit.ps1` checks the theme's text contrast on every build (WCAG AA, 4.5 to 1),
  and on request that every control on the Hardware page has a name, a keyboard stop and a fair size.
- The uninstaller has been used for real: the activity history shows three iTop programs removed on
  2026-12-06, and they are gone from the installed-programs list.
- Not yet run: cleaning real system-wide files, installing a driver update and a full driver backup.
  Treat the first use of each as a test.

While running as administrator the app deliberately does less: no per-user uninstallers, no winget,
no Store apps, no settings changes, and leftovers or large files in your own folders are handled in
standard mode. Those all involve locations any program could tamper with.

## Command line

`tfcli.exe` is installed next to the app for read-only diagnostics:

```
tfcli hardware [--live] [--private] | speedtest | stability [seconds]
tfcli sysinfo | scan | health | startup | apps [--store] | leftovers <name> | drivers | driver-updates | winget
tfcli selftest
```

## Building from source

Requires nothing beyond Windows 11. The build uses the C# compiler and MSBuild inside
`C:\Windows\Microsoft.NET\Framework64\v4.0.30319`.

```powershell
.\build.ps1
```

This builds the engine, the app and the CLI into `build\bin`, runs the self-tests and produces
`dist\TuneForgeSetup.exe`. The source is C# 5 (the language version of the in-box compiler).

```
src\Core    engine: cleaner, health, startup, apps, leftovers, drivers, Windows Update, winget
src\App     WPF interface
src\Cli     diagnostics and self-tests
src\Setup   installer and uninstaller
```

## Making a new version

Done once for this repository, to choose where updates come from and make the signing key:

```powershell
.\tools\set-up-updates.ps1 -Address https://github.com/JC-delasalas/TuneForge/releases/latest/download
```

The address can also be a folder on this PC. With GitHub the repository must be public, because the app
downloads without signing in. The private key is kept outside the repository, encrypted for your
Windows account. A copy installed before this step has no address, so install the next one by hand.

For every version after that, write what changed in `CHANGELOG.md`, then:

```powershell
.\tools\release.ps1 -Version 1.2.0
```

This sets the version number (it is written in one place, `src\Version.cs`), builds, runs all tests,
signs the release and checks it the way an installed copy will. The two files to upload are in
`dist\release`. If any step fails the version number is put back.

If you publish your own version, run `set-up-updates.ps1` with your own address first. Otherwise your copies
will look for updates here, and will refuse any you sign.

## Administrator walkthrough

`tools\admin-walkthrough.ps1` exercises the features that need administrator rights, once, and prints
a report (also saved to `build\admin-report.txt`). Windows asks for permission first. It requests one
restore point; everything else is read-only or uses throw-away files and registry values that the
test creates and removes. It does not clean real files or install drivers.

## Licence

Copyright (C) 2026 JC-delasalas. TuneForge is free software under the
[GNU General Public License, version 3](LICENSE). You may use, study, change and share it; if you
share a changed version, its source must be open under the same licence.

It comes **with no warranty**, as sections 15 to 17 of the licence say. It can delete files and change Windows
settings, so read what it lists before you confirm, and keep backups.

The name TuneForge and its icon are not covered by the licence. Please give a changed version its own name.

To report a security problem, see [SECURITY.md](SECURITY.md). To contribute, see [CONTRIBUTING.md](CONTRIBUTING.md).
