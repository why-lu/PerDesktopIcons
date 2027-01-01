# PerDesktopIcons

English | [简体中文](README.zh-CN.md)

![PerDesktopIcons](assets/app-icon.png)

Give every Windows virtual desktop **its own set of native desktop icons**—icons automatically swap when you switch desktops while preserving their positions and order, similar to Dexpot's "different icons per desktop" feature.

- **Stack**: C# + WinUI 3 (Windows App SDK 1.8.x), unpackaged (no MSIX required), **fully self-contained since v2.0.0** (bundles its own runtime with zero system conflicts)
- **Icon mode**: **Native desktop icons**—icon files are stored in per-desktop groups and moved between the real desktop and group folders on switch
- **Layout restoration**: Official Shell `IFolderView::SelectAndPositionItems` API to save/restore coordinates, with batch commits + read-back verification
- **Virtual desktops**: Wrapped around MIT-licensed [Slions/VirtualDesktop](https://github.com/Slion/VirtualDesktop) with OS build detection

> **Risk Notice**: This project relies on undocumented Windows virtual desktop COM interfaces, which may break after major OS updates until the dependency is updated. Please read [Backup & Rollback](#backup--rollback) below before use.

## Features

**Desktop Icons**
- **Per-Desktop Icons & Layouts**: Each virtual desktop maintains its own independent set of icons and coordinate order, supporting per-monitor / per-resolution layout profiles. Manages both the User Desktop and Public Desktop while keeping system icons (such as This PC and Recycle Bin) in place.
- **Real-Time Tracking & Smart Filtering**: Newly created or dropped desktop files are automatically assigned to the current desktop (filtering out incomplete download temp files and alerting on OneDrive-synced folders). Supports keyword search, source filtering (All / User / Public), and flicker-free List/Grid view switching.
- **Icon Library & Batch Organization (v2.5.0)**: View which desktop each icon belongs to, its source (User or Public), and its status on the current desktop in the **Icon Library**. Search by icon name or desktop, click **Add** to include it on the current desktop, or multi-select items to assign them to a target desktop (existing items are skipped automatically). Unrecognized desktops appear as **Other Desktop** with their ID shown on hover.
- **Safety & Reliability Fixes (v2.4.6)**: Rejects malformed desktop keys and out-of-bounds filenames, preserves accurate state when switching fails, and avoids concurrent file/CLI operations during exit and dynamic wallpaper restoration.
- **Four-Page Layout & Motion (v2.5.0)**: **Desktop Management** features a pinned batch-action bar and right-side controls for switching desktops and toggling icon visibility, while the title bar keeps a quick desktop switcher. **Desktop Wallpaper** enlarges the preview and centralizes all four wallpaper sources. **Settings & About** prioritizes runtime status with collapsible environment and storage paths. Page transitions slide smoothly and respect the system's reduced-motion setting.
- **Post-Install Launch Fix (v2.4.7)**: Launches the app with elevated privileges after installation completes to avoid Windows Error 740.
- **Undo Accidental Deletions**: Supports `Ctrl+Z` or the **Undo** button to restore deleted icons in bulk (backed up to `PerDesktopIcons\Undo` on the same drive, auto-cleaned after 7 days).
- **Global Hotkeys**: Automatically detects how many virtual desktops exist and exposes `Ctrl+Alt+1~N / ← / →` to switch desktops plus `Ctrl+Alt+S` to toggle icon visibility; the Settings hotkey list, the desktop page shortcut hints, the home-page desktop list and registered global hotkeys all follow the real desktop count and stay in sync when desktops are created or removed. Keys can be customized in **Settings & About → Global Hotkeys**, with a top banner warning on conflicts.

**Per-Desktop Wallpapers**
- **Multi-Source Wallpapers & Smart Yielding (v2.4.4)**: Bind a different wallpaper to each virtual desktop—supporting local images, system wallpapers, **Bing Daily Wallpaper** (auto-caches up to 40 images, no API key required), **Wallpaper Engine**, **Lively Wallpaper**, and **frame-rust** (synced via official CLIs). Mix sources across desktops freely; inactive dynamic wallpaper engines automatically yield the desktop on switch without overlapping layers.
- **Live Preview & Safe Restore**: A 16:9 hero preview card at the top shows the active wallpaper and its source in real time, and your original wallpaper is automatically restored when the app exits.
- **Custom Wallpaper Library (v2.8.3)**: The wallpaper page adds a **Custom Wallpapers** source. Import local images via multi-select, the hero "Pick Local Image…" button, or drag-and-drop into a managed library (`PerDesktopIcons\Wallpapers\Custom` on the drive where the app is installed; image signatures are validated on import) and reuse them for any virtual desktop just like system wallpapers. Importing via the Import button or drag-and-drop only adds images to the library without touching the current desktop wallpaper or dynamic wallpaper bindings; the hero "Pick Local Image…" button imports and applies immediately. Tiles show the applied badge and can be removed individually after confirmation (desktop bindings referencing it are cleared as well), with internal filename prefixes hidden in the display name.

**UI, Reliability & Updates**
- **Native Windows 11 Minimalist UI & Multilingual Support (v2.6.0 / v2.8.5)**: Built with Mica and Acrylic materials, supporting instant **Follow System / Light / Dark** theme switching and instant language switching in **Settings & About → General & Appearance** (17 languages since v2.8.5), plus language selection during installation (16 languages). Auto-start uses Task Scheduler without power restrictions and stays silently in the system tray at login.
- **Empty Desktop Refresh Fix (v2.6.1)**: Explicitly notifies Explorer to refresh both User Desktop and Public Desktop directories after icon changes, addressing stale or blank views when switching to an empty desktop.
- **Cross-Desktop Icon Selection (v2.6.2)**: The Desktop Management page links directly to the Icon Library, where icons stored under other virtual desktops can be selected and added to the current desktop without searching internal storage folders in the native file picker.
- **Icon Change Recovery & Tray Folder Shortcuts (v2.7.0)**: Saves a recovery snapshot before adding, removing, undoing, or organizing icons. Explorer-side additions and deletions are detected by the existing watcher and periodic scan. The app keeps the latest recovery snapshot and one current baseline, and the tray menu can open folders for each virtual desktop.
- **Updater & Undo Conflict Safety (v2.7.1)**: Keeps shell metacharacters in install paths out of updater log commands. Undo now preserves existing same-name files and its recovery record when a conflicting file or missing backup prevents a safe restore.
- **Update Restart Notice & Checksum Gate (v2.7.2)**: Shows a localized notice before the app exits and the updater starts replacing files, so you know an automatic restart and UAC prompt are imminent. Online updates now require the release's `SHA256SUMS.txt` and reject packages that cannot be verified.
- **Updater Antivirus Compatibility (v2.8.1)**: Shows the update restart/UAC notice from the app in a native message box before exit and removes the hidden encoded PowerShell command from the generated updater script, preventing Huorong's heuristic (`HEUR:Trojan/Veil.a`) from quarantining the script and blocking in-app updates. Users upgrading from v2.7.2 or earlier need to install v2.8.1 manually once; in-app updates work normally afterward.
- **Temporary Full Icon Sync on Exit (v2.8.0)**: After restoring the original baseline desktop on exit, icons still stored for other virtual desktops are copied to the system desktop for visibility while each desktop's stored copy stays intact. Existing same-name files are never overwritten; baseline icons take priority, then the desktop active at exit, then remaining desktops in stable key order. A manifest records every temporary copy (owner desktop plus size/mtime fingerprint). On the next launch those unchanged copies are removed and icons return to their previous desktop assignment; files the user added after exit are adopted normally, and same-name files that were modified or replaced are kept and never deleted.
- **Automatic Cold Backup & Crash Recovery**: Automatically backs up your original desktop before first takeover (50 MB per-file limit) and supports manual snapshots in **Settings & About**. Config and undo stacks use atomic writes; Explorer restarts, unexpected exits, or locked files are handled with automatic protection and self-healing restoration.
- **Non-Baseline Desktop Startup Handoff & Cross-Desktop Protection (v2.5.2)**: When starting on a non-baseline desktop after a reboot or desktop switch, baseline desktop icons are returned to their home first before switching into the current desktop—preventing the current desktop from absorbing baseline icons and emptying the original desktop. If the baseline desktop was deleted by the user, exiting automatically promotes a surviving desktop as the new baseline. Partial move failures no longer cause cross-desktop misplacement, and crash recovery properly restores shared same-name icons.
- **Update Directory Isolation (v2.5.1)**: When the install directory overlaps with the default update directory, uses `PerDesktopIcons.Update` on the same drive instead. Backups automatically skip old update directories, desktop icon data, and wallpaper caches.
- **Rate-Limit-Free Online Updates**: One-click upgrades via **Settings & About → Check for Updates** (or the title bar update badge), with required SHA-256 verification, an automatic backup, rollback on failure, and zero console window flashes.
- **frame-rust Wallpaper Support (v2.8.0)**: Adds frame-rust as a fourth wallpaper source controlled through its official CLI (`bin\frame-tools.exe run-wallpaper <path> --no-tray`, with display flags derived from frame-rust settings). Detects the installation, lists Steam Workshop / WE preset / extra library / imported wallpapers, applies per-desktop frame-rust wallpapers, stops frame-tools workers when yielding to other dynamic engines or static wallpapers, and restores the original frame-rust wallpaper on exit.
- **Reliability & Hardening Fixes (v2.8.0)**: Falls back to the next engine or the original static wallpaper when a dynamic-engine restore command fails; moving an icon out no longer gets stuck when a stale store duplicate exists; Windows filename aliases (trailing dot/space, reserved device names) are rejected; invalid desktop keys no longer break icon queries; English "Other Desktop" counts and language-switched badges refresh correctly; desktop switching recovers from unexpected errors without freezing the busy state; config saves retry on concurrent edits; auto-start removal no longer depends on system error text.
- **Wallpaper, Undo & Storage Hardening (v2.8.0)**: Snapshots Wallpaper Engine / Lively original wallpapers only when the engine was already running before takeover, and actively dismisses touched engines that have no original wallpaper on exit or when returning to a default desktop; read-only icons can now be deleted and "Keep Only Here" works on them; expired undo backups are cleaned recursively with read-only attributes cleared even when undo.json is absent; icon store folders replaced by directory junctions are refused for move, add, delete and restore so the elevated process cannot touch files outside the store; config replacement retries briefly when the target is transiently locked; null positions and lists in hand-edited configs and backup manifests are normalized safely.
- **frame-rust Switching Fix & Wallpaper Scheduling Reliability (v2.8.2)**: Fixes clicking a frame-rust wallpaper not switching the desktop—frame-rust pauses rendering while a maximized/fullscreen window exists, so workers are now launched like frame-rust's own manager with `--ready-event` plus a named event, ensuring the first frame is painted and revealed before pausing; exiting now waits up to 5 seconds (instead of 1) for in-flight wallpaper scheduling so no app-launched worker is left behind; Wallpaper Engine CLI calls drain stderr concurrently, a single unreadable Workshop folder no longer aborts wallpaper listing, and the wallpaper library list is cached for 5 seconds so WE and frame-rust sources share one scan.
- **Stability, Caching & UI Refresh Fixes (v2.8.2)**: Self-heals corrupt or dangling recovery-snapshot state instead of permanently blocking every icon change; unavailable desktop folders (OneDrive/network drives not ready) no longer wipe the desktop icon list; recovery snapshots refresh only on real external additions/deletions; icon library loading and add/remove/undo backups and file work run off the UI thread, and only the active tab is refreshed; update status text and the tray tooltip follow language changes; Bing reports an error when all image downloads fail and cache pruning protects the original wallpaper; single-hash checksum files with comment or blank lines parse correctly; timer callbacks, icon library and Bing cache loads have exception guards.
- **Backup & Undo Junction Protection (v2.8.2)**: Icon stores, undo backups, initial/manual cold backups and automatic recovery snapshots now validate every ancestor directory for junctions as well as the folders themselves, refusing to read/write or recursively delete files outside when an ancestor is replaced by a link; undo entries only accept backup paths inside the undo root, preventing a tampered undo.json from making the elevated process restore arbitrary files.
- **Enterprise Hardening (v2.8.2)**: Config, logs, session/exit-sync/undo manifests and the Bing wallpaper cache now refuse directory junctions and symbolic links; automatic cold backups, recovery snapshots and exit sync never follow linked files (OneDrive on-demand placeholders are still supported); fixes races between background icon edits and exit restore, timer vs. debounce reconciliation, and add/undo/visibility toggles during desktop switches; captures a fresh original wallpaper after a clean exit instead of restoring a stale path, and keeps the session journal when wallpaper restore times out; update assets must use trusted GitHub HTTPS release URLs and conflicting checksum entries are rejected; the autostart task XML is held open read-only with a SHA-256 check while schtasks imports it; Bing images stream to disk with a size cap, pruned cache entries are filtered out of the result and protected paths are normalized; frame-rust switches cancel promptly on newer requests or exit and reap the just-started worker; startup no longer captures duplicate recovery snapshots and the native window callback logs and contains exceptions.
- **Edge-Case Fixes & Resource Optimizations (v2.8.2)**: Fixes user icons whose names end with the public-desktop suffix being misclassified as public icons and impossible to remove (removal now takes explicit file name and source); config serialization retries consistently when background backups race with UI edits so icon operations are no longer cancelled; linked icon folders no longer trigger mis-detection of missing files that wiped the desktop icon list; an unwritable storage folder at startup no longer crashes the app (tray-only fallback with logging); delayed icon-position writes are skipped during desktop switches; wallpaper config dictionaries are lock-protected between UI and switch threads; recovery snapshots reuse unchanged files via hard links so adding/removing one icon no longer copies gigabyte desktop files again; log path safety checks run at most once per second, static thumbnail/icon caches are released when the settings window closes, caches evict FIFO instead of clearing entirely, transient backup-state lock contention is retried, and update redirect locations must be GitHub HTTPS URLs.
- **Real Desktop Icons & Editable Global Hotkeys (v2.8.3)**: The desktop manager and icon library now extract each file's actual shell icon via the Shell imaging factory (shortcut custom icons, UWP shortcuts, `.url` site icons and file-association icons instead of only resolving shortcut targets or extensions), refreshing automatically when the source file changes; the Settings page's Global Hotkeys section lets you click a keycap to record a new combination, restore the default, detects conflicts and occupancy, re-registers immediately on save and persists the binding (legacy `Hotkeys` configs still work), with title-bar hints, the quick-switch flyout and the desktop shortcut keycaps updating in sync. While recording, global hotkeys are suspended so pressing an already-registered combination no longer triggers its action; Enter saves and Esc cancels. Overall UX polish includes icon loading placeholders, a Bing cache loading indicator, a checked state in the tray menu, a clear degraded-mode warning when the desktop icon service fails to start, one-click scrolling from the hotkey warning bar to the shortcut list, screen-reader live announcements for status toasts, busy feedback for manual backups, "Open log folder" selecting `app.log` directly, one-click search clearing and `Ctrl+F` search focusing on the desktop and library pages. The wallpaper page now reuses unchanged wallpaper lists across desktop switches (keeping scroll position and thumbnails stable), restores the selection with a message when applying a wallpaper fails, clears the applied badge when a source sync switch is turned off, and lets the source selector scroll horizontally in narrow windows.
- **Concurrency & Reliability Fixes (v2.8.4)**: Static wallpaper writes and dynamic wallpaper scheduling now share the same serial gate and version control, fixing stale tasks overwriting a newer desktop's wallpaper during rapid desktop switches; restoring the original wallpaper when static sync is turned off also goes through that queue. Global hotkey unregistration and clearing the failure list on exit now share one lock, removing a race when reading failed hotkeys. A corrupt `undo.json` is backed up as `.corrupt` before the undo stack self-heals to empty, and backup summaries only count `Initial` / `Manual-*` desktop snapshots so `IconChanges` and other folders are not miscounted. Corrupt session, exit-sync and auto-backup state JSON files are now preserved as `.corrupt` backups before self-healing so later writes cannot overwrite the original record; deleting a custom wallpaper disables the local-image picker and handles exceptions with a list refresh so failures leave no stale ghost tile; config normalization drops null/blank wallpaper paths and null string fields, desktop-key validation rejects reserved device names such as CON/NUL/COM1, and a corrupt auto-backup state file is removed after backing up so repeated reads no longer create duplicate backups; a config file locked or unreadable at startup falls back to in-memory defaults for that session and refuses to write back over the original file; crash recovery records stale desktop icons left behind by a lock so they are not adopted into the current desktop; file-watcher callbacks racing with timer disposal at exit are handled safely.
- **Icon Operations, Security & Performance (v2.8.4)**: Moving icons back to the desktop now reports failure instead of silently succeeding when a same-name file already exists there (still never overwriting it); legacy/cross-drive folder migration supports read-only files and tolerates per-file failures so one bad file no longer aborts the batch; custom wallpaper import rejects symbolic-link files so the elevated process cannot be used as a read channel; release tag parsing for update checks re-validates path separators and control characters after URL decoding; desktop scans filter unsafe file names and adding an icon avoids same-name conflicts with public-desktop lists or stored copies; batch icon removal saves config and refreshes Explorer once after the whole batch; showing/hiding desktop icons and update/Bing download pipelines run off the UI thread (update and Bing awaits use `ConfigureAwait(false)` consistently) so large downloads, extraction and file moves no longer stall the window; null string fields in initial backup manifests are normalized; incremental list sync on the desktop manager and icon library now matches by key in O(n) instead of pairwise O(n²) comparisons, speeding up large list refreshes; button enabled states on the desktop manager are computed consistently across add/browse/drop/remove to close re-entrancy windows; multi-desktop labels in English use commas as separators, and the ISO `OEM_102` key no longer displays as a conflicting backslash.
- **Desktop-Count Sync, Dynamic Hotkeys & 17 Languages (v2.8.5)**: Listens to Windows virtual-desktop creation/destruction events so the actual desktop count is read automatically and synchronized everywhere: the desktop page and icon library desktop lists, the title-bar quick switcher, the Settings hotkey list (showing only `Switch to desktop 1..N` actions for existing desktops) and the registered global hotkeys all update immediately when a desktop is added or removed, with default `Ctrl+Alt+1~N` bindings (F-keys for the 10th desktop onward) and compaction such as `Ctrl+Alt+1~3`. The UI now ships in **17 languages** — 简体中文, 繁體中文, English, 日本語, 한국어, Español, Français, Deutsch, Português (Brasil), Русский, العربية (with full right-to-left layout), हिन्दी, Italiano, Bahasa Indonesia, Türkçe, Tiếng Việt and ไทย — selected from a language dropdown in **Settings & About → General & Appearance**; system language detection maps unsupported system locales to English, and the Windows installer now offers 16 languages and writes the matching default language for the app.
- **Automated Verification**: Includes **448 unit tests** and GitHub Actions CI / Release pipelines.

## Download (Recommended)

Download `PerDesktopIcons-Setup.exe` (installer) or `PerDesktopIcons-Win11-x64.zip` (portable archive—extract and run `PerDesktopIcons.exe`) from [GitHub Releases](https://github.com/why-lu/PerDesktopIcons/releases/latest).

**Fully self-contained since v2.0.0**: Both the .NET runtime and WinUI 3 runtime (`Microsoft.UI.Xaml.dll`, etc.) are bundled inside. **No .NET installation, no Windows App Runtime, and no developer tools required**—extract to any folder on any drive and run directly, or copy the entire folder to another PC.

A UAC prompt will appear on launch—click **Yes** (administrator privileges are required to manage Public Desktop icons).

## OS Compatibility Matrix

| OS | Build | Status |
| --- | --- | --- |
| Windows 11 25H2 | 26200 | ✅ All features verified on hardware (dynamic probe adaptation) |
| Windows 11 24H2 | 26100 | ✅ Exact library profile (`v_26100`) |
| Windows 11 23H2 | 22631 | ✅ Exact library profiles (2428 / 3155) |
| Windows 11 22H2 | 22621 | ✅ Exact library profiles (2215 / 3155) |
| Windows 11 21H2 | 22000 | ⚠️ Exact library profile, not verified on hardware |
| Windows 10 22H2 | 19045 | ⚠️ Exact library profile, not verified on hardware |
| Windows 10 20H1–21H2 | 19041–19044 | ⚠️ Declared supported by library, no exact profile |

"Exact library profile" means the dependency's source includes pre-configured COM interface IDs for that OS build; "dynamic probe adaptation" means the library inspects the actual interfaces at runtime and generates a matching assembly. See [Virtual Desktop Interface Support Matrix](docs/虚拟桌面接口支持矩阵.md) (in Chinese) for details.

**One binary covers all Windows 11 builds**: The project targets `net8.0-windows10.0.19041.0` as its baseline, and `Slions.VirtualDesktop` probes virtual desktop COM interfaces at runtime based on the OS build.

> ℹ️ Saving and restoring icon positions uses Microsoft's **publicly documented** `IFolderView` interface (available since Windows XP with a fixed IID), which is separate from the undocumented virtual desktop interfaces and unaffected by Windows build changes.

> ⚠️ **Important**: Virtual desktop management relies on **undocumented** Windows COM interfaces whose IIDs/vtables change across builds. Historically, minor Windows updates have occasionally changed these interfaces and broken third-party tools. The app probes support at startup; if the current build is unsupported, the top of the Settings page will display "Virtual Desktop Unavailable"—in which case icon/wallpaper switching will not work. Please update `Slions.VirtualDesktop` or open an issue if this happens.

## Build & Run

**Runtime Requirements**
- Windows 11 64-bit (all versions, see matrix above); Windows 10 20H1+ should theoretically work but is unverified
- Administrator privileges (click **Yes** on the UAC prompt)
- **No external dependencies required** (since v2.0.0)

**Build Requirements (Development Only)**
- .NET SDK 8 or later (project TFM is `net8.0-windows10.0.19041.0`)
- Windows 11 SDK 10.0.19041+ (or adjust `TargetFramework` in `.csproj`)
- Visual Studio 2026 / 2022 (optional; CLI builds work as well)

**Build**

Publish the self-contained build (matches the Release package):
```bash
dotnet publish src/PerDesktopIcons/PerDesktopIcons.csproj -c Release -r win-x64 --self-contained true -o <output-dir>
```
> `WindowsAppSDKSelfContained=true` is enabled in the `.csproj`, so publishing automatically bundles the WinUI native runtime into the output directory.

Debug build (since `WindowsAppSDKSelfContained=true` is enabled, `-r win-x64` is required):
```bash
dotnet restore src/PerDesktopIcons/PerDesktopIcons.csproj
dotnet build  src/PerDesktopIcons/PerDesktopIcons.csproj -c Debug -r win-x64
dotnet run    --project src/PerDesktopIcons/PerDesktopIcons.csproj -r win-x64
```

**Run**
- The app runs as Administrator (`C:\Users\Public\Desktop` is only writable by administrators); click **Yes** on the UAC prompt
- Starts minimized to the system tray with no main window; double-click the tray icon or right-click → **Settings…** to open the Settings window
- Closing the Settings window keeps the app running in the tray; use the tray menu → **Exit** to quit

**Test**
```bash
dotnet test tests/PerDesktopIcons.Tests/PerDesktopIcons.Tests.csproj
```

## Backup & Rollback

Since **v2.3.0**, **before taking over desktop icons for the first time**, the app automatically creates an exact cold backup of your User Desktop (`%USERPROFILE%\Desktop\`) and Public Desktop (`C:\Users\Public\Desktop\`) in `<exe-drive>\PerDesktopIcons\Backups\Initial` (to avoid slowing down startup with huge media files, individual files larger than 50 MB are skipped and logged in `manifest.json`). You can also create a timestamped manual snapshot or open the backup folder anytime under **Settings & About → Diagnostics & Storage → Original Desktop Backup**.

Since **v2.7.0**, icon add/remove and organization actions save a complete recovery snapshot before changing files. The snapshot includes managed desktop files and `config.json`. Explorer-side additions/deletions are detected through the file watcher and periodic scan, with a final check on app exit. Automatic snapshots are stored in `<exe-drive>\PerDesktopIcons\Backups\IconChanges`. The app retains the latest recovery snapshot plus one baseline needed to recover Explorer-side deletions, and the latest snapshot can be opened from Settings & About. These snapshots have no per-file size limit and may use substantial disk space. They cover files, not folder contents or Windows virtual desktop icons. If an automatic snapshot cannot be written, the corresponding in-app change is cancelled. Explorer changes are observed asynchronously, so an immediate shutdown or rapid add/delete sequence may occur before the watcher records it. Recovery is manual by copying files from the snapshot folder.

When the app exits normally, it restores your initial desktop icons and also copies icons still held for other virtual desktops onto the system desktop (keeping their stored copies; existing same-name files are not overwritten). On the next launch these temporary copies are returned to their previous desktop assignment, while icons you added in the meantime are adopted and modified same-name files are preserved. Accidental deletions can be undone with `Ctrl+Z` (restores an entire batch deletion at once). If the app is forcefully terminated, the next launch automatically restores icons to their proper places using the session log.

**Data Directories**:
- **Desktop icon group cache**: Stored by default in `%LOCALAPPDATA%\PerDesktopIcons\DesktopIcons` on the **same drive** as the user's Desktop (or `<desktop-drive>\PerDesktopIcons\DesktopIcons` if the Desktop folder was moved to another drive), ensuring desktop switches always use same-volume NTFS atomic renames (zero-copy). Upgrading from older versions automatically migrates files from `<exe-drive>\PerDesktopIcons\DesktopIcons`.
- **Original backups / icon-change snapshots / Undo backups / Update staging / Bing wallpaper cache**: Stored under `<exe-drive>\PerDesktopIcons` (`Backups`, `Backups\IconChanges`, `Undo`, `Update`, `Wallpapers\Bing`) so large files do not crowd your system drive.

To update, open **Settings & About → Check for Updates** and click **Download & Install**. After the app exits and the staged update is ready, a notice appears before the updater backs up and replaces program files. The app then restarts automatically, and Windows may show a UAC prompt. Select **Yes** to continue. The updater rolls back automatically if replacement fails. Online installation requires a valid `SHA256SUMS.txt` checksum asset in the release. Logs are written to `<data-dir>\Update\update.log` by default (or `D:\PerDesktopIcons.Update\update.log` if installed in `D:\PerDesktopIcons`).

## How It Works

1. **Icon Grouping**: Each virtual desktop's icon filenames are saved in config (keyed by GUID), and the actual files are moved to `DesktopIcons\<desktop-GUID>\User|Public\` on the same drive as the desktop (same-volume atomic move)
2. **Switch Detection**: `IVirtualDesktopManager` + `VirtualDesktop.CurrentChanged` event + serialized anti-drop switch queue; falls back to 5-second polling if an elevated process misses notifications
3. **Position Save / Restore**: `IFolderView::GetItemPosition` reads coordinates; `SelectAndPositionItems` batch-applies positions and frees all PIDLs; virtual items are identified across OS languages via `SIGDN_DESKTOPABSOLUTEPARSING` CLSIDs; read-back verification retries until two consecutive passes show zero diff
4. **Wallpaper Switching**: `SystemParametersInfo(SPI_SETDESKWALLPAPER)` updates only the current session; Wallpaper Engine uses official CLI `-control openWallpaper / closeWallpaper`; Lively uses official CLI `setwp / closewp`; frame-rust uses official CLI `frame-tools run-wallpaper` (worker process) and stops its worker to yield; a serialized queue prevents race conditions with automatic cross-source yielding and exit restoration
5. **Configuration**: `%LOCALAPPDATA%\PerDesktopIcons\config.json`; runtime log `app.log` (can be disabled)

## Known Limitations

- **Upgrade Note for Older Versions**: If v2.5.0 or earlier is installed directly in a `PerDesktopIcons` folder at the root of a drive, quit the app first and overwrite the folder with the v2.5.1+ installer to avoid recursive backup loops in the old updater. Manual updates are required if the app is placed directly in a drive root or in a path containing directory junctions or `%` characters.
- **Online Update Integrity**: Releases without a valid `SHA256SUMS.txt` cannot be installed through the in-app updater. Download a verified release package manually when that asset is unavailable.
- **Add to Desktop / Keep Only on This Desktop**: **Add to this desktop** copies files or shortcuts as independent copies. Confirming **Keep only on this desktop** removes corresponding copies from other desktops and cannot be undone with `Ctrl+Z`. Check your files and retry if a same-name conflict or file lock occurs.
- Windows provides no public virtual desktop management API; enumeration and switching rely on internal COM interfaces that may require updating `Slions.VirtualDesktop` after major OS updates
- Does not automatically create or delete Windows virtual desktops; only manages existing desktops
- Moving icon files on desktop switch may cause a brief Explorer refresh; system wallpapers apply immediately, while Wallpaper Engine / Lively / frame-rust wallpapers synced via external CLI may have a slight delay
- Clipboard file references copied before switching desktops can point to a path that is no longer present because icon files move between the real desktop and per-desktop storage. File dialogs show only currently exposed desktop icons; use the Icon Library to manage icons across desktops. Clipboard contents are not rewritten to preserve other formats and cut/copy semantics.
- Managing the Public Desktop requires administrator privileges, so MSIX packaging is not feasible (MSIX apps cannot elevate)
- After clicking a desktop in the Settings window to switch, the UI refreshes twice (around 0.9 s and 5 s) while waiting for icon moves to finish, so the list may briefly lag behind the actual desktop
- The self-contained package is relatively large (~121 MB), as every update bundles the full runtime
- Automatic icon snapshots cover files only, can use substantial disk space for large desktop files, and require manual file recovery. Explorer-side changes are observed asynchronously, so forced termination or very rapid consecutive changes may prevent an intermediate state from being recorded.

## Third-Party Dependencies & License

| Dependency | License | Purpose |
| --- | --- | --- |
| Microsoft.WindowsAppSDK | MIT | WinUI 3 runtime & controls (bundled) |
| Microsoft.Windows.SDK.BuildTools | MIT | Windows SDK build tools |
| Slions.VirtualDesktop | MIT | Virtual desktop enumeration / switching / events |

This project is licensed under the [GNU General Public License v3.0](LICENSE) (`GPL-3.0-only`).

Copyright (c) 2026 Shiyuan Lu (why-lu).

- **v2.8.0 and later**: GPL-3.0.
- **v2.7.2 and earlier** (and the corresponding historical tags): MIT License, retained in Git history.

The GPL-3.0 license text is bundled with distributed binaries (`LICENSE.txt`) and shown during installation. The third-party dependencies listed above are MIT-licensed and compatible with GPL-3.0.
