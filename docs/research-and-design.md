# TuneForge: research and design

Personal Windows 11 maintenance app. Covers what IObit Advanced SystemCare, IObit Uninstaller and
Driver Booster are used for, minus the parts that do nothing or do harm. Written 2026-12-06.

## 1. Research findings

Evidence levels: most links below were found by web research on 2026-12-06; several were read only as
search excerpts, not full pages. The 2026 CVE identifiers for IObit were not confirmed on NVD.

### 1.1 What the commercial suites do, and whether it helps

| Feature | Verdict | Why |
|---|---|---|
| Junk / temp file cleaning | Build | Frees disk space. Does not make the PC faster, so the app reports space, not "issues". ([How-To Geek](https://www.howtogeek.com/162683/pc-cleaning-apps-are-a-scam-heres-why-and-how-to-speed-up-your-pc)) |
| Browser cache cleaning | Build, manual only | Useful for troubleshooting and space; the cache refills. Never scheduled. |
| Registry cleaning | **Skip** | "Microsoft does not support the use of registry cleaners" ([KB 2563254](https://support.microsoft.com/kb/2563254)). |
| RAM booster | **Skip** | Forces paging; makes things slower ([How-To Geek](https://www.howtogeek.com/171424/why-memory-optimizers-and-ram-boosters-are-worse-than-useless)). |
| Internet booster, service "optimizer" | **Skip** | No evidence of benefit; real breakage risk. |
| Custom defragmenter | **Skip** | Windows optimizes drives weekly on its own. The app only triggers the built-in optimizer. |
| Startup manager | Build | Measurably helps boot time. |
| Software updater | Build | `winget upgrade` is Microsoft's own, hash-verified package manager. |
| Uninstaller with leftover scan | Build | Helps with stubborn installs. Review-first, with backup. |
| Driver updating | Build, Windows Update only | See 1.3. |
| System health checks | Build | Disk health, security status, integrity (SFC/DISM), crash history. |

### 1.2 Trust history of the commercial tools

- **CCleaner**: signed build 5.33 shipped a backdoor to 2.27M machines in 2017
  ([Talos](https://blog.talosintelligence.com/avast-distributes-malware/)); flagged as a potentially
  unwanted application by Microsoft Defender in 2020 for bundled offers
  ([BleepingComputer](https://www.bleepingcomputer.com/news/microsoft/microsoft-now-detects-ccleaner-as-a-potentially-unwanted-application/)).
- **IObit**: Advanced SystemCare is detected as PUP.Optional by Malwarebytes; the IObit forum was
  compromised in 2021 and used to send ransomware to members
  ([BleepingComputer](https://www.bleepingcomputer.com/news/security/iobit-forums-hacked-to-spread-ransomware-to-its-members/));
  repeated privilege-escalation flaws in its kernel drivers (CVE-2020-10234, CVE-2025-26125,
  CVE-2024-7325) and a reported 2026 symlink flaw in Advanced SystemCare 19.
- Lesson: the risk in this product category is the tool itself. Kernel drivers, "unlocker" features and
  following symlinks while elevated are where the vulnerabilities cluster.

### 1.3 Driver sourcing

Microsoft's guidance is Windows Update first, then the hardware manufacturer, and to avoid other sites
([support article](https://support.microsoft.com/help/4028443)). Drivers on Windows Update are
WHQL-signed and go through staged rollout. Third-party updaters match hardware IDs against private
databases whose provenance cannot be verified. TuneForge therefore:

- searches Windows Update for driver updates through the documented Windows Update Agent API
  (`IUpdateSearcher.Search("IsInstalled=0 and Type='Driver'")`);
- creates a restore point and offers a driver backup (`pnputil /export-driver`) before installing;
- points to the official manufacturer tool for this machine (MSI, NVIDIA, Intel, AMD) and never
  downloads drivers from anywhere else.

### 1.4 Open-source projects reviewed

| Project | Verdict | Used how |
|---|---|---|
| BleachBit (GPL-3.0) | Trustworthy, but malware impostor sites exist (bleachbitcleaner.com served a stealer) | Idea source for cleaning locations and the "skip if app is running" guard |
| Bulk Crap Uninstaller (Apache-2.0) | Trustworthy | Idea source for leftover confidence scoring |
| Snappy Driver Installer Origin | Caution: third-party driver packs | Not used; Windows Update instead |
| Chris Titus WinUtil (MIT) | Trustworthy; lookalike domains exist | Idea source: restore point before changes, winget for apps |
| hellzerg Optimizer | Caution: aggressive tweaks | Not used |
| Sophia Script, privacy.sexy | Trustworthy | Principle borrowed: every change is reversible |
| winget (Microsoft, MIT) | Trustworthy | Called directly for software updates |

**Decision: no third-party code or binaries are bundled.** Every line is written for this app and it
depends only on components that ship with Windows. That removes the "is this download really the
official one" problem entirely.

## 2. Design

### 2.1 Goals, non-goals, anti-goals

- **Goals**: one installable local app that cleans junk and caches, runs system health checks, manages
  startup items, uninstalls programs with leftover cleanup, updates software and finds driver updates.
- **Non-goals**: registry cleaner, RAM/internet boosters, service tweaks, own defragmenter, antivirus,
  kernel drivers, telemetry, accounts, network calls other than Windows Update, winget and the check for a new version of TuneForge.
- **Anti-goals**: scare counts ("1,284 issues found!"), deleting anything the user did not see first,
  running permanently in the background, anything irreversible without a backup.

### 2.2 Approaches considered

| Approach | Trade-off | Outcome |
|---|---|---|
| C# / WPF on modern .NET 10 | Nicest language and tooling; needs the .NET SDK installed on this machine | Not available: SDK install was blocked in the build session |
| Electron + Node | Toolchain already present; ~150 MB, a browser engine running elevated, everything shelled out to PowerShell | Rejected |
| **C# / WPF on .NET Framework 4.8 (chosen)** | Older C# 5 syntax; in exchange the compiler and runtime already ship with Windows 11, the app is a few hundred KB, starts instantly and has zero downloaded dependencies | Chosen |

### 2.3 Structure

```
src/Core   TuneForge.Core.dll   all engine logic, no UI
src/App    TuneForge.exe        WPF interface
src/Cli    tfcli.exe            headless diagnostics, self-tests, scheduled cleanup
src/Setup  TuneForgeSetup.exe   installer / uninstaller with the app embedded
build.ps1                       builds everything with the in-box MSBuild
```

### 2.4 Safety rules (enforced in code, covered by self-tests)

The app can be restarted as administrator. From that moment, anything a normal program running as
the user could tamper with (environment variables, per-user registry values, user-writable folders
and executables) must not be trusted. An independent code review during the build found several
places where the first version did trust them; rules 1, 2, 3, 9 and 10 below are the result.

1. **Deletion allow-list.** A cleaning root must be one of a fixed list of Windows cache folders,
   Windows' error-report store, or a folder inside the user's own profile. It may never be, or
   contain, a protected folder (Windows, System32, WinSxS, Installer, Program Files, the profile
   root, Documents, Desktop, Pictures, Music, Videos, Downloads, OneDrive). The temp folder is
   derived from the profile location, never from the `TEMP`/`TMP` variables.
2. **Real location, checked on the handle.** Before each delete the file is opened, Windows is asked
   where that handle really points after resolving every junction and symlink, that location is
   checked against the root, and the same handle is deleted. Swapping a folder for a junction
   between scan and clean therefore cannot redirect a delete. A root that sits behind any link is
   ignored entirely.
3. **Temp files must be older than 24 hours**, re-checked at the moment of deletion, so running
   installers are not broken. Only folders emptied by the clean itself are removed.
4. **App caches are skipped while the app is running.**
5. **Leftovers go to the Recycle Bin**; registry keys are exported to a `.reg` backup first. Only
   high-confidence leftovers are pre-selected.
6. **Startup items are disabled the same way Task Manager does it**, never deleted.
7. **Drivers only from Windows Update**, with a restore point first.
8. **Least privilege.** The app starts unelevated. Scans and per-user actions work as-is; system-level
   actions ask to restart as administrator.
9. **Nothing user-writable is run with administrator rights.** While elevated, the app refuses to
   launch uninstallers of per-user apps and does not run winget (both live where any program can
   replace them); it says so and asks to be started normally for those. Web links open through
   Explorer so the browser is never elevated.
10. **The uninstaller never runs a copy of itself from the temp folder.** It removes its own file by
    handing one fixed command to `System32\cmd.exe`.
11. **Every action is written to a local history log.**

### 2.4.1 Second review: more elevated-mode rules

A second independent review attacked the fixes above. It found the handle-based deletion sound
(hard links, path spellings, struct layouts and directory removal were all traced), and found more
places where the elevated app still touched user-controllable state. Rules added as a result:

12. `cmd.exe` is always started with `/d`, so it never runs the per-user AutoRun command.
13. AppData and the temp folder are derived from the profile folder itself, not from the per-user
    "User Shell Folders" registry values.
14. While elevated, history, error logs and registry backups are written to an administrator-only
    folder under `ProgramData\TuneForge` (trusted only if an administrator owns it). The per-user
    folder is only read. Settings are read-only while elevated.
15. Settings are written atomically, store real (link-resolved) paths, and if the file exists but
    cannot be read the cleaner deletes nothing until the settings are reset.
16. While elevated: PowerShell is not run (Store apps are managed in standard mode), an
    uninstaller is only started from Windows or Program Files, and the Recycle Bin (which works
    by path, not by handle) is only used where parent folders are administrator-only.
17. The large-file finder never lists other accounts' files or hidden system folders.
18. Uninstalling removes only the shortcut and schedule that belong to that install.

Known residual risk, not fixable inside the app: an elevated .NET process honours profiler
environment variables that a program running as the user can set. This affects every elevated
.NET Framework program on the machine, not this one specifically.

### 2.4.2 What is and is not verified

Verified without administrator rights: 308 engine self-tests (including the junction-swap,
redirected-root, stale-scan, damaged-settings and hard-link cases), read-only scans of every module
against the real system, the Windows Update driver search, the winget listing, every page of the
interface, and a per-user install, run and uninstall of the installer.

Verified with administrator rights, by the administrator walkthrough (`tools\admin-walkthrough.ps1`,
run on 2026-12-06, 27 checks): the handle-based delete engine on a folder under `C:\Windows\Temp`,
refusal of a delete redirected through a junction, refusal of `Windows\INF` as a cleaning root,
scanning the four system-wide cleaning categories, the all-users startup toggle, the refusals
(per-user uninstaller, winget), restore-point creation, DISM `/CheckHealth`, the component-store
health check, drive temperature and wear counters, exporting one driver with pnputil, and a full
install into Program Files followed by uninstall.

The walkthrough found one real bug (drive counters were queried the wrong way; fixed and
re-verified) and one finding about the build machine (DISM reports the component store as
"repairable").

DISM `/RestoreHealth` and SFC `/scannow` were then run for real on the build machine
(`tools\repair-windows.ps1`, 2026-12-06): the repair took 36 minutes, SFC found no integrity
violations, and the component store now reports no corruption.

A click-through of the running interface (2026-12-06, mouse and keyboard driven, window captured with
`tools\ui-capture.ps1`) exercised every page: navigation, tick boxes, filters, search, sorting, every
confirmation dialog, the startup toggle (off and back on, confirmed in the registry), the weekly
schedule (created, checked with schtasks, removed), settings, and a complete uninstall of a
throw-away demo app (`tools\demo-app.ps1`) through leftover review to the Recycle Bin and a
registry backup. It found and fixed ten defects that static screenshots had not shown: Flush DNS
needs administrator rights, Enter confirmed destructive dialogs (Cancel is now the default), the
grouped Cleaner list overscrolled, the driver list was squeezed by the cards above it, the last
navigation item was hidden at minimum window height, some Store apps showed technical names,
leftovers in folders the user owns were wrongly marked "needs administrator", and several wording
problems.

Still not exercised: cleaning real files (the Clean button was only taken as far as its confirmation),
installing a driver update, a full driver backup, updating a real app through winget, and uninstalling
a real app. The interface has only been clicked through in standard mode, not while elevated. No real uninstall, leftover removal or app update has been performed
on real apps; those paths are covered by tests on throw-away data only.

### 2.4.3 The elevation bug found at install time

The first real install (2026-12-06) showed that neither the installer nor the app could ask for
administrator rights on their own. Starting the installer elevated from PowerShell worked, which is
how the first copy got into Program Files; the installer's own request failed in about two seconds
and no Windows prompt ever appeared. The walkthrough had not caught this because it started
everything already elevated, and the click-through always cancelled at the app's own confirmation.

Cause, established by experiment: both programs asked through .NET's `Process.Start` with the
`runas` verb. Before the shell starts anything it runs its zone check on the target, and on this PC
that check refuses an unsigned program asking to start an unsigned program: error `0xFFFFFFFE`
when messages are suppressed (the .NET default), or a "Windows Security: these files can't be
opened" box otherwise. A system program as the target (`cmd.exe`) is allowed, and so is the same
request made by PowerShell. A plain, non-elevated `open` of the same file fails the same way, and
succeeds with the documented `SEE_MASK_NOZONECHECKS` flag, which is how it was confirmed without
raising prompts. Why the check refuses these files is not known: they have no mark-of-the-web and
Windows maps them to the local machine zone. The only unusual setting found is the
`ScanWithAntiVirus = 3` attachment policy.

Fix: both programs now call `ShellExecuteEx` directly and skip the zone check for one target only,
their own executable, which is already running (`Elevation.ShellStart` in Core,
`Installer.RelaunchElevated` in Setup). The Windows administrator prompt is untouched and still
decides. Four self-tests cover the "own program" test and a real shell launch of a second copy.

Verified after the fix: started normally, the installer raised the Windows prompt within 1 second,
and the app's Restart as administrator button raised it within 0.7 seconds. Both prompts were first left
unanswered and timed out, after which the installer reported the refusal and the app carried on.
The installer was then run normally again and the prompt answered Yes: it finished in 4 seconds and
the files in Program Files are byte-identical to the fixed build, whose 132 self-tests also pass
when run from the installed copy. Finally the installed app's Restart as administrator button was
pressed and the prompt answered Yes: the standard copy closed, and the copy that opened has an
elevated token, shows "Administrator" in the sidebar and reopened on the page the button was
pressed from (Tools).

### 2.4.4 Boost: what it is and what it is not

Added on 2026-12-06 as the counterpart of IObit's "Turbo Boost" / "Game Booster". Those products do
three real things (switch the power plan, stop background programs, stop services) and wrap them in
things that do nothing or do harm (memory "cleaning", registry and network "tweaks"). TuneForge keeps
the three real ones and leaves the rest out, and says so on the page.

- **Power.** This PC, like most recent laptops, has only the Balanced plan; what moves the CPU
  between saving power and full speed is Windows 11's *power mode* (Settings > System > Power). A
  boost sets it to Best performance through the same call the Settings app uses
  (`PowerSetActiveOverlayScheme`) and puts the previous mode back when it ends. Only Windows' own
  three modes are ever accepted. Windows keeps a separate mode for battery and for mains; if the
  power source changed during the boost, ending it says so instead of writing the wrong one.
  **On this PC that step has no effect, and the app says so.** The setting changes, but Windows
  keeps reporting the mode in effect as "Better battery" (Best power efficiency), both through
  `PowerGetEffectiveOverlayScheme` and through its documented effective-power-mode notification,
  with the old call and with the newer `PowerSetUserConfiguredACPowerMode`. Two timing runs (a
  flat-out loop, and short bursts after pauses, alternating the modes four times) showed no
  difference beyond noise. The system log shows one program managing power policy here:
  `ipf_uf.exe`, Intel Dynamic Tuning, which laptop makers use for their own performance profiles
  (on this MSI laptop that is MSI Center's User Scenario). That it is the cause is an inference, not
  something proven. So after switching the setting, a boost waits up to 2.5 seconds for Windows to
  report the mode as in effect; if it does not, the report and the page say the step did nothing
  and point to the manufacturer's app, and the page remembers that for next time.
- **Background apps.** The page lists the signed-in user's programs with memory and CPU use.
  Nothing is ticked by default; ticks are remembered. Never listed and never closable: anything in
  the Windows folder, Windows' session processes, Defender and Windows Security, TuneForge, and the
  program that started TuneForge. Closing asks each window to close the way its X button does and
  waits; an app that still shows a window (usually "save your work?") is left alone and reported.
  Only what has no window left is ended. Which processes belong to the program is worked out again
  at that moment from the program file's path, never from an earlier list.
- **Services.** Optional, off by default, administrator only, and limited to a fixed list of six
  (Windows Search, SysMain, Delivery Optimization, BITS, diagnostics, Print Spooler). A service is
  stopped and later started; its start type is never changed, so a restart also brings it back. A
  service another running service depends on is not stopped. The page says the gain is small.
- **The record.** Each change is written to `boost.json` before the next step, so a boost can be
  ended after a crash or a restart. A boost started as administrator is recorded in the
  administrator-only folder and ended as administrator. A standard-mode boost ended from
  administrator mode is not deleted from the user's folder (rule 14); the end is noted in the
  administrator folder and the user's record is cleared on the next standard-mode start. The record
  is validated when read: an edited file cannot name another power mode, another service or a
  non-program file, and services are only ever read from the administrator's record.
- **Gaming settings.** Game Mode, background recording and Game Bar capture write the same per-user
  values the Settings app writes. The graphics card per program is the `UserGpuPreferences` value
  Windows uses; other settings stored in the same value are kept. GPU scheduling is shown only.

Verified: 39 self-tests (protection rules, the service list, graphics-card values in a throw-away
registry key, a full start and end that closes a stand-in program, refusal of a protected program in
the same request, an edited and an unreadable record, and that a mode which is not in effect is
reported as such). Then the page itself was operated in standard
mode through Windows' accessibility interface (`tools\ui-press.ps1`): a power-only boost changed the
real power mode setting, reported that Windows did not follow it, and ending it from a freshly
started copy of the app put the setting back; three stand-in
programs showed a windowed app closed and reopened afterwards, an app that refuses to close left
open with a message, and a windowless app ended; Background recording was switched on and off and
checked in the registry; a throw-away graphics-card entry was set to High performance and removed
without losing its other setting. That run found one defect: switches and chips reacted only to
mouse and keyboard clicks, not to the accessibility interface a screen reader uses. Fixed on this
page; the older Startup and Tools switches still have it.

Administrator test, 2026-12-08 (`tools\admin-walkthrough.ps1`, 7 of 9 checks passed): a service
outside the fixed list was refused, the boost started and ended, the power mode setting was changed
and put back, and Windows Search was running afterwards. Two checks failed for one reason: pausing
the service threw "Cannot access a disposed object". `BoostServices.Stop` disposed the list of
dependent services after checking them, and the framework's own `Stop()` walks that same cached
list again. The boost reported the failure honestly and nothing was left changed. Fixed by keeping
the list alive until the stop has finished. The self-tests cannot reach this code (it needs
administrator rights), so the administrator test was run again with the fix the same night: all 8
checks passed. Windows Search was stopped during the boost, the record listed it, and it was
started again when the boost ended.

Not verified: a boost around a real game with measured frame rates, closing real apps, and the file
picker of "Add a game".

### 2.4.5 The rest of the Advanced SystemCare toolbox

Added on 2026-12-08. The list of tools was read from the toolbox text file of the Advanced
SystemCare 19.5 that is installed on the build PC, not taken from memory.

| Advanced SystemCare tool | TuneForge | Why |
|---|---|---|
| Disk Cleaner, Large File Finder, Startup Manager, Win Fix, Turbo Boost, Software Updater | Already there | Cleaner, Large files, Startup apps, DISM/SFC, Boost, winget |
| Cloned Files Scanner | **File tools: Duplicates** | Real space, when the comparison is exact |
| Empty Folder Scanner | **File tools: Empty folders** | Tidiness only; the page says so |
| Shortcut Fixer | **File tools: Broken shortcuts** | Uninstalls leave them behind |
| File Shredder | **File tools: Shredder** | Useful against ordinary recovery tools; limits stated on the page |
| Disk Doctor | **Tools: Check drive C:** | Windows' own `chkdsk /scan` |
| Auto Shutdown | **Tools: Shutdown timer** | Windows' own `shutdown /s /t` |
| System Information | **Tools: Save a system report** | A text file of what the app already reads |
| Default Programs, MyWin10 | Shortcuts to Windows Settings | Windows has the pages; nothing to add |
| Process Manager | Not built | The Boost page lists and closes apps; Task Manager does the rest |
| Registry Cleaner, Registry Defrag, Smart RAM, Internet Booster | **Left out** | See 1.1: no benefit, real risk |
| Undelete, Context Menu Manager, DNS Protector, FaceID | Not built | Recovery and shell-extension editing are easy to get wrong; the others duplicate Windows Security |

Rules the new file tools share with Large files: only the user's personal files (never Windows,
installed programs, app data, another account, a hidden system folder or the never-clean list), links
are never followed, removal goes to the Recycle Bin after an explicit tick and a confirmation, and it
works in standard mode only.

- **Duplicates.** Size, then a fingerprint of the first and last 64 KB, then SHA-256 of the whole
  file: nothing is called a duplicate until every byte was read. Cloud-only files are skipped
  (reading them would download them) and two names for one physical file are not copies. A group is
  left alone if every copy was chosen, or if no copy that would stay is still there unchanged
  (size and time compared with the scan). A stopped scan lists nothing. The page shows the 150
  groups that waste most space.
- **Empty folders.** A folder counts as empty when no file exists anywhere inside it; only the top of
  an empty chain is listed. Dot-named folders (.git, .vs) and everything in them, hidden and system
  folders, and the folders Windows knows by name (profile, Documents, Desktop, AppData, Start menu)
  are never listed. Emptiness is checked again at removal.
- **Broken shortcuts.** Desktop and Start menu only. Broken means: the target is a plain path on a
  fixed drive that is connected now, and nothing is there. Network, removable-drive and Store-app
  targets are never reported. The user's own go to the Recycle Bin; all-users shortcuts need
  administrator rights and are deleted through a handle after checking the file is a `.lnk` inside
  one of the two all-users folders.
- **Shredder.** One pass of random data written through to the drive, then truncate, rename and
  delete. Refused: anything that is not a personal file, a file with a second hard link, cloud-only,
  compressed, sparse or encrypted files (Windows writes those elsewhere instead of over the old
  data), and a file another program has open. The history records the count, never the names. The
  page states what it cannot do: other copies (cloud, backups, File History) and, on an SSD, old
  data in cells the drive has not reused, which software cannot reach.
- **Shutdown timer.** Windows closes every app without asking when a timed shutdown fires, so the
  confirmation says that before anything is scheduled.

Verified: 34 self-tests (211 in all with the Recycle Bin moves), in a throw-away folder in the
user's profile because the usual sandbox is under AppData, which these tools refuse. Then the pages
were operated through the accessibility interface on throw-away data: three identical 2 MB files and
one that differs by a single byte (the odd one never listed; ticking all three refused; two recycled,
the oldest kept), three empty folders (two recycled), a broken Start menu shortcut removed while a
real broken one (Antigravity) was left untouched, a Windows file refused by the shredder and two test
files shredded after a cancelled first attempt, a 4-hour shutdown timer set and cancelled (confirmed
with `shutdown /a` afterwards), and a system report saved. Read-only runs on real data: 554 duplicate
groups in Downloads in 93 seconds, 130 empty folders in the profile in 5 seconds.

Administrator test, 2026-12-08 (`tools\admin-walkthrough.ps1`, all 7 checks passed): a throw-away
broken shortcut in the all-users Start menu was found and removed, a file that is not a shortcut in
that folder was refused, a duplicate and an empty folder in the user's profile were not removed
while elevated, the shredder refused while elevated, and `chkdsk C: /scan` ran to the end in 4.7
minutes with no errors found.

Not verified: the folder and file pickers, and any removal of real duplicates or folders.

### 2.4.6 Hardware: what it reads and what it cannot

The page answers "what is in this PC, and is the new part working?". Everything comes from sources
a normal program may read, without administrator rights:

| Part | Source |
|---|---|
| Processor identity, instruction sets | the CPUID instruction |
| Cores and caches | GetLogicalProcessorInformationEx |
| Memory slots, board, BIOS | the firmware's SMBIOS table, decoded here |
| Graphics | Windows' graphics interfaces (DXGI, D3DKMT), NVIDIA's driver library where present, PCI Express link state |
| Drives | the drive's own descriptor, NVMe health page, Windows' storage counters |
| Screens | the screen's EDID block and the current display mode |
| Live load, clocks, power | Windows' performance counters |

**Not read, on purpose.** CPU-Z also reads memory timings (CL and so on), XMP profiles, core
voltage and the processor's internal temperature. Those need a kernel driver. Drivers of that kind
have repeatedly been abused by malware, and the rule for this app is no third-party binaries, so it
goes without. The temperature shown is the board's, and is labelled so.

**Memory timings from CPU-Z.** Timings and XMP rarely change, so the Memory tab can import them from a
text report the user saved with CPU-Z. The report counts as untrusted text: size limit, only known
lines, every value limited, serial numbers not kept. It must name this PC's processor, memory size
and modules, or it is refused with the reason. The values are tied to the modules, the memory speed
and the BIOS version; when one changes they are hidden and the page asks for a new report. A change
of timings by hand in the BIOS at the same speed cannot be noticed, and the page says so. An XMP or
EXPO profile that is faster than the current speed is pointed out. Voltage and temperature are not
imported: a saved report only shows one moment.

**Change tracking.** Each visit compares the parts with the last one (`hardware.json` in the data
folder). It stores names and one-way fingerprints, never serial numbers. A kind of part that could
not be read is never reported as removed.

**Speed test.** For comparing this PC with itself. The points are not CPU-Z points. The page names a
cause for a low score only when the test measured it: battery, processor time lost to other
programs, or clocks. The one-core part runs on the performance cores, and Windows is asked not to
slow the test because its window is covered.

**Stability test.** Every core repeats a calculation with a known answer; one wrong answer means a
fault. It reports clocks at the start and end and the board's temperature, and stops when its tab is
left. It exercises the processor, not the whole memory.

**Next to CPU-Z.** Run side by side on 2026-12-26 on this laptop, against the report CPU-Z 2.11.1
(MSI edition) saved. `tools\compare-cpuz.ps1` checks 33 values: 32 are the same. The other is the
screen size: 15.3 inches there, 15.5 here. The panel reports 34.4 x 19.3 cm, which makes 15.5; 15.3
is what whole centimetres give.

| | CPU-Z | TuneForge |
|---|---|---|
| Processor name, code name, package, process, caches, instruction sets | yes | yes |
| Live clock per core, multiplier | yes | yes |
| Top speed of the efficient cores | yes | yes |
| Top speed for each number of busy cores | yes | no, only the highest of all |
| Core voltage, power limits, temperature inside the processor | yes | no, needs a driver |
| Memory type, size, channels, speed, module maker and part number | yes | yes |
| Memory timings, XMP/EXPO profiles, chip maker, week made | yes | after importing a report CPU-Z saved; it cannot read them itself. Points out an unused profile |
| Board, chipset, BIOS | yes | yes, plus Secure Boot and TPM |
| Graphics: cores, ROPs, base and boost clock, memory type, limits | yes, plus texture, ray tracing and tensor units | yes on NVIDIA, plus live load, temperature and power |
| Built-in graphics: execution units, top clock | yes | no |
| Drives: name, size, firmware, connection | yes | yes, plus health, life left, hours and errors |
| Screens | yes, in the report | yes |
| Battery | not in the report | yes |
| Benchmark | yes, with other processors to compare | yes, against this PC's own history only |
| Stress test | yes | yes, and it checks the answers |
| Text report | yes | yes, serial numbers left out unless asked |
| What changed since last time, advice in plain words | not in the report | yes |
| Needs administrator rights and a kernel driver | yes: Windows logged `cpuz159_x64.sys` being installed while it ran | no |

Mistakes found while testing, and fixed:

- Live clocks of the efficient cores were a third too high in version 1.1.0. Windows works every core's
  clock out from the base clock of the fast cores (2.0 GHz here), but the efficient ones have a base of
  1.5 GHz. The true clock is now measured once per run by timing a chain of additions that depend on
  each other, which takes one clock each. On this PC: 2,591 MHz measured where Windows said 3,465, and
  on a fast core 3,193 against 3,172. The measured base times the limit Windows records at start-up
  (220%) gives a top speed of 3.3 GHz, the same as CPU-Z. If the measurement is disturbed, those cores
  show no clock instead of a wrong one. Clocks saved by earlier speed tests are no longer compared.
- The switches on Startup apps and Tools only flipped their picture when a screen reader operated them;
  the setting stayed as it was. They now do what a click does.
- Only the top of the graphics card's clock table was shown (3,105 MHz), which reads like its normal
  speed. The comparison with CPU-Z showed it. The base and boost clocks (1,140 and 1,605 MHz) now
  stand next to it, read from the library NVIDIA's driver installs.
- A tab opened partway down when the tab before it had been scrolled. Each now opens at its top.
- The faint text colour (2.9 to 4.1 to 1) and white on the main button (2.2 to 1 at one end) were
  below the readable minimum of 4.5 to 1 across the whole app. The lowest pair is now 4.58, and the
  build stops if one drops below 4.5.
- Windows remembers the name of a drive that was replaced. The name now comes from the drive itself.
- A completely idle thread can come out slightly below zero, and Windows marks it invalid. It was
  left out, so an idle core showed no value, and Windows' own total was off (14% instead of 26%).
  It now counts as 0 and the total is averaged here.
- The first version of the "other programs" figure kept counting after the work had ended and blamed
  them for 41% on a good run. Each thread now times itself. Checked against known background work:
  97% of the processor on a quiet PC, 76% with six busy threads next to it.

Verified: 74 self-tests (decoders fed with hand-made and random data, advice, a simulated upgrade,
readings against Windows' own). On this PC the graphics values match `nvidia-smi`. Five speed tests
in a row stayed within 2% for all cores and 6% for one core. The import was run in the app with this PC's real report (CL 22, 22-22-22-52-74, no XMP) and with
a wrong file. These modules have no XMP, so XMP and EXPO lines were tested only on a made-up report that
uses the wording found in CPU-Z's program file. Only one real PC was available: AMD
parts, desktops and a real part swap were checked with made-up data only.

### 2.5 Modules

- **Dashboard**: system summary, live CPU/RAM, health score derived only from real checks, Smart Scan.
- **Boost**: power mode, closing chosen background apps, optional service pause, all restored on end;
  Windows gaming switches and the graphics card per game.
- **Hardware**: spec sheet of every part, live block diagram, advice, change tracking, speed test.
- **Cleaner**: temp files, Windows Update and Delivery Optimization caches, error reports, crash dumps,
  browser caches (Chrome, Edge, Brave, Firefox and others; cache only, never cookies/history/passwords),
  app caches, shader caches, developer caches (npm, pip, NuGet), Recycle Bin.
- **Health**: disk space and SMART health, memory, uptime, pending reboot, Windows Update recency,
  antivirus and firewall status, battery wear, problem devices, crash history, System Restore status;
  on-demand DISM and SFC integrity checks.
- **Startup**: Run keys, Startup folders, Store-app startup tasks, logon scheduled tasks.
- **Uninstaller**: desktop and Store apps, single or batch uninstall, leftover scan with confidence.
- **Drivers**: installed driver inventory, problem devices, Windows Update driver search and install,
  driver backup, official manufacturer tool links.
- **Software updates**: winget upgrade list and install.
- **File tools**: large files, duplicates, empty folders and broken shortcuts (to the Recycle Bin), and a shredder.
- **Settings**: never-clean exclusions and the temp-file age (floor of 24 hours).
- **Tools**: drive error check, system report, shutdown timer, power plan, DNS flush, drive optimize, component store cleanup, restore point, weekly
  cleanup schedule, Windows tool shortcuts, action history.

### 2.6 Installer and updates

**Updating TuneForge itself** (added 2026-12-26). An updater is the part of an app an attacker would
most like to control, because what it downloads runs as administrator. So:

- Each version is described by `update.json`: version, size, SHA-256 and the list of changes, signed
  with a 3072-bit RSA key (PSS, SHA-256). The public key and the address are compiled in, not settings,
  so no other program can point TuneForge somewhere else.
- Refused: a wrong or missing signature, a file that differs by one bit, a larger file than promised,
  the same or an older version, another product, a file name with a path in it, an address or a
  redirect without https, and a network share.
- For an all-users install the installed `TuneForge.exe` asks for permission. That elevated copy reads
  the download once, checks it again, and starts setup from an administrator-only folder. A program
  running as the user cannot swap the file between the check and the start.
- Setup keeps the old files until the new ones are in place and puts them back if copying fails. A
  power cut in the middle of copying is not covered; running setup again repairs it.
- The daily check is off until the user turns it on. It runs only while TuneForge is open, so there is
  no background service and no scheduled task. Fully silent installs were left out: they would need a
  permanent administrator task. The request holds nothing about the user or the PC.
- The whole installer is under 1 MB, so there are no partial patches: every update is the full program.

Verified on a copy of the project with its own key: two releases made with `tools\release.ps1`, the
first installed for one account, then updated from inside the app (back open as 1.2.0 after 4 seconds,
files identical to the build), automatic check and download, a damaged download, a missing source, a
copy that fails halfway (old files identical), and https with redirects against public servers. **Not
yet verified:** updating the all-users install in Program Files, with the Windows permission prompt,
and a download from a real published release.

**Installing.** Per-machine install to Program Files by default (an elevated-capable app should not live in a
user-writable folder), Start Menu shortcut, Add/Remove Programs entry, clean uninstall.

Updating over a copy that is open (added 2026-12-06 after the first real update went wrong):

- Setup asks a TuneForge running from the install folder to close, the way its X button does, and
  waits up to ten seconds. It is never ended by force; if it stays open setup stops. A copy running
  from another folder (a development build, a second install) is left alone.
- Nothing is replaced until every file of the install can be replaced, and each file is retried for
  a few seconds. The first real update replaced `tfcli.exe` and then failed on the next file, which
  the program that had just closed still held: a mixed install. An update is now all or nothing.
- A silent run started without administrator rights waits for its elevated copy and returns that
  copy's exit code. Before, it returned 0 as soon as the elevated copy had started, so a failed
  silent install looked like a success.

Verified on a throw-away per-user install: update with the app open (app closed, files replaced),
update while a file is held for three seconds (waits, then succeeds), update while a file is held
for 25 seconds (exit code 1, nothing changed, clear message), and a copy running elsewhere left
alone. The fixed installer then repaired the mixed Program Files install in 4 seconds: all files are
byte-identical to the build, and the 171 self-tests pass from the installed copy. Not yet verified:
the fixed installer updating the Program Files install while its app is open (no copy was open
from that folder on this run).
