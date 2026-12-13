# OfficeSight for Mac — design

The Mac apps do everything the Windows apps do and talk the same protocol (`../PROTOCOL.md`), so a Windows admin
can watch Macs and a Mac admin can watch Windows PCs. The shared Swift code is `Sources/OfficeSightCore`
(Msg, Crypto, SecureChannel, AgentClient, Discovery, Policy, DayReport, RemotePath, KnownPc, WakeOnLan,
LocalNet, NetworkScanner). Its tests (`Tests/OfficeSightCoreTests`) check it against bytes made by the Windows code.

## Build constraints

- Swift Package, `swift-tools-version:5.7`, deployment target **macOS 13**. Built on GitHub Actions `macos-15`
  (Xcode 15, Swift 5.9, macOS 14 SDK) by `build-mac.sh`, which wraps the two executables in `.app` bundles,
  signs them ad hoc and zips them.
- No third-party packages. Only Apple frameworks: Foundation, AppKit, SwiftUI, CoreGraphics, ImageIO,
  ScreenCaptureKit (macOS 14+ only, behind `if #available(macOS 14, *)`), IOKit, DiskArbitration, ServiceManagement.
- Nobody can compile on a Mac while writing this code: write conservative Swift 5.9 that compiles with
  `-strict-concurrency=minimal` (the default). Avoid APIs newer than macOS 13 unless guarded. Avoid `@Observable`
  (14+): use `ObservableObject` + `@Published`. `NavigationSplitView`, `Table`, `Grid` are fine (13+).
- `CGDisplayCreateImage` is unavailable in the macOS 15 SDK: on macOS 13 load it with `dlsym`
  (`dlsym(UnsafeMutableRawPointer(bitPattern: -2), "CGDisplayCreateImage")`, RTLD_DEFAULT); on 14+ use
  `SCScreenshotManager.captureImage(contentFilter:configuration:)`.

## Employee app: `OfficeSight Agent.app` (target `OfficeSightAgent`)

One executable, three roles chosen by the first argument:

| Role | Runs as | Started by | Does |
|---|---|---|---|
| `service` | root | LaunchDaemon `/Library/LaunchDaemons/app.officesight.agent.plist` (RunAtLoad, KeepAlive) | Holds the office key (`/Library/Application Support/OfficeSight/key`, root 0600). TCP 47810 listener + handshake for every admin. UDP 47811 discovery replies. Routes requests: answers itself or forwards to the helper. Rules that need root: blocked websites (`/etc/hosts` block between `# BEGIN OfficeSight` / `# END OfficeSight`, then `dscacheutil -flushcache; killall -HUP mDNSResponder`), USB storage (eject external USB volumes found with DiskArbitration, alert `usb`). Power (restart/shutdown via `/sbin/shutdown -r/-h +1`, cancel by killing that process; logoff via `launchctl bootout user/<uid>`). Stores the activity log, screenshots, audit log and policy under `/Library/Application Support/OfficeSight/` (root only, so the employee can't delete them). PC details (`info`). Watches the helper: if no helper is connected while a user is at the console for 20 s, re-bootstraps it with `launchctl bootstrap gui/<uid> /Library/LaunchAgents/app.officesight.helper.plist` and raises a `tamper` alert. |
| `helper` | the signed-in user | LaunchAgent `/Library/LaunchAgents/app.officesight.helper.plist` (RunAtLoad, KeepAlive, LimitLoadToSessionType Aqua) | Connects to the service over the unix socket `/var/run/officesight.sock`. Screen capture (all displays composited, JPEG via ImageIO), mouse/keyboard (CGEvent, needs Accessibility), black "being viewed" / red "being controlled" notice window on top of every screen, lock screen (borderless window above everything on each screen, `NSApp.presentationOptions` hiding Dock/menu and disabling process switching), admin message windows, menu-bar icon (always visible: "OfficeSight is on", "Message the administrator…", "Ask for help…", "What is shared"), file operations as the user (ls/get/put/outdone/paths — macOS privacy rules protect Desktop/Documents even from root, so these run here), opening a website (`NSWorkspace.open`, http/https only), blocked apps (terminate `NSRunningApplication` whose name or bundle id matches, in work hours, alert `app`), activity sampling every 5 s (frontmost app, window title from `CGWindowListCopyWindowInfo`, idle seconds from `CGEventSource.secondsSinceLastEventType`) sent to the service once a minute, screenshot history capture when the service asks. |
| `setup` (default when double-clicked) | the user | Finder | One window: office password (twice) → **Install** runs the install script with administrator rights (`NSAppleScript` `do shell script … with administrator privileges`, the user types their Mac password). Then shows a checklist for Screen Recording and Accessibility with buttons that open those System Settings panes (`x-apple.systempreferences:com.apple.preference.security?Privacy_ScreenCapture` / `?Privacy_Accessibility`) and live ticks (`CGPreflightScreenCaptureAccess()`, `AXIsProcessTrusted()`). If already installed: Change password / Uninstall (both need the office password and administrator rights). The window states plainly what the admin can see. |

Install script (run as root): copy the app to `/Applications/OfficeSight Agent.app`, write the key file (0600 root),
write both plists, `launchctl bootstrap system <daemon plist>`, `launchctl bootstrap gui/<uid> <agent plist>`, add a
firewall exception (`/usr/libexec/ApplicationFirewall/socketfilterfw --add` and `--unblockapp`). Uninstall reverses it
and removes the hosts block.

Helper ↔ service protocol: `LocalChannel` (int32 length + Msg bytes, no encryption, local only). The service checks
the peer with `getpeereid` (uid = console user) and `LOCAL_PEERPID` → `proc_pidpath` = the installed app's executable.
The service forwards admin requests with a service-assigned `rid` and waits for the helper's reply with the same `rid`
(timeout 15 s; 60 s for file ops). Helper events have op `ev.activity`, `ev.shot`, `ev.inbox`, `ev.alert`, `ev.status`
and need no reply.

Which side answers each admin op:

| Service (root) | Helper (user) |
|---|---|
| ping, report, shots, shot, getpolicy, setpolicy (then pushes `policy` to the helper), power, info, alerts, inbox | frame, status, mouse, wheel, key, mode, lock, msg, paths, ls, get, put, outdone, open |

When no helper is connected (nobody signed in, or still starting): `frame`/`status` answer with `signedIn=0`, user "",
empty body (the admin shows "At the Mac login window"); file ops and input answer `err` "Nobody is signed in on this Mac right now."

`hello` from a Mac: `platform=macos`, `mac` = first `en` hardware address, `os` = "macOS 14.5", machine = the
computer name (`scutil --get ComputerName` / `Host.current().localizedName`), `sw`/`sh` = size of all displays.

Keys: the admin sends Windows virtual-key codes. Map them to macOS key codes (full table for letters, digits,
F1–F12, arrows, Return, Tab, Space, Delete/Backspace, Escape, Home/End/PageUp/PageDown, punctuation). Modifiers:
0x5B/0x5C → Command, 0x11/0xA2/0xA3 → Control, 0x12/0xA4/0xA5 → Option, 0x10/0xA0/0xA1 → Shift. Track held
modifiers and set `CGEventFlags` on every event. Mouse x/y are 0–1 over the union of all displays (global
coordinates, top-left origin, as CGEvent uses).

`ls ""` on a Mac returns full paths as names: `/`, the user's home (`/Users/anna`), and each `/Volumes/*` that
isn't the boot volume. `paths`: desktop `/Users/anna/Desktop`, fromAdmin `…/Desktop/From Admin`, outbox
`…/Desktop/Send to Admin`, sep `/`.

Honesty rules (same as Windows, not optional): the menu-bar icon is always shown; viewing shows the black notice and
control shows the red notice on every screen; no keystroke logging, no passwords, no hidden mode; the setup window
lists what the admin can see.

## Admin app: `OfficeSight Admin.app` (target `OfficeSightAdmin`)

SwiftUI, macOS 13+, one main window plus secondary windows/sheets. Same features as the Windows admin
(`../src/Admin/*.cs`), with Mac conventions (toolbar, sidebar, sheets, menu commands, ⌘ shortcuts):

- First run: create the office password (twice). Stored key: `~/Library/Application Support/OfficeSight Admin/key`
  (0600), settings beside it. Same files as Windows where it makes sense: `computers.txt` (KnownPc lines),
  `hosts.txt` (manual addresses), `policy.txt` (Policy.save), `activity.log`.
- **Sidebar tree** (`List` with `DisclosureGroup`s): All computers (online/total) → Windows PCs / Macs → computers;
  Groups → group → computers; "Without OfficeSight" → devices from the network scan. Status dot per computer.
  Selecting a heading filters the grid; selecting a computer selects its card; double-click opens the viewer.
  "Scan network" button at the bottom with progress.
- **Grid of cards** (`LazyVGrid`): live thumbnail (refreshed every ~2 s while visible, `status` op otherwise),
  name, status chip (Working / Away 12m / Signed out / Offline / Wrong password / Connecting), user · address ·
  "Mac", current app – title. Buttons: View screen, Control, more menu (Details, Send file…, Browse files,
  Collect files, Send message, Open a website…, Lock / Unlock, Screenshot history, Today's report, Restart / Shut down
  / Sign out, Wake up, Put in a group…, Remove).
- Viewer window: live screen (as fast as the agent answers; quality menu), View/Control toggle, keyboard and mouse
  forwarding when controlling (send Windows VK codes; for a Windows target map Command → Ctrl 0x11, for a Mac
  target send Command as 0x5B and Control as 0x11), special keys menu, screenshot save.
- File browser window: path bar, Up, list (name, size, date, kind), download selected, upload (open panel or drag
  and drop), new transfers show progress. Use `RemotePath` for every remote path.
- Reports (all computers for a day, working/idle minutes, first/last), report detail (hours chart, top apps, top
  pages), screenshot history (day picker, thumbnails, full view), Rules (blocked apps, sites with quick-add sets,
  USB, screenshot interval, keep days, work hours with days), Everyone menu (message all, lock all, unlock all,
  send rules, wake all), Alerts list, PC details, device details, change password, activity log, settings
  (start at login via `SMAppService.mainApp`, received files folder).
- Discovery every 5 s (DiscoveryClient), manual "Add computer by address", remembered computers shown as offline
  cards on start, re-keyed when the address changes. Employee messages ([HELP] prefix = urgent) and alerts appear as
  notifications (UserNotifications) and in-app banners.
- Received files: `~/Documents/OfficeSight/Received/<computer>/`.
- Look: native macOS, system font, black accent `#18181B` (mid grey in dark mode), semantic colors (works in light and dark), 8-pt spacing,
  rounded cards (12 pt), SF Symbols (`desktopcomputer`, `laptopcomputer`, `iphone`, `printer`, `wifi`,
  `bell`, `tag`, `lock`, `eye`, `cursorarrow.click`, `folder`, `doc.text.magnifyingglass`, `shield`).
