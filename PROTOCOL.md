# OfficeSight wire protocol (v1, app version 1.3)

Every admin app (Windows, Mac) talks to every employee agent (Windows, Mac) with this protocol.
Anything here that changes must change in `src/Common/*.cs` **and** `mac/Sources/OfficeSightCore/*.swift`.

## Ports

| Port | Use |
|---|---|
| TCP 47810 | Encrypted connection, admin → agent |
| UDP 47811 | Discovery, admin broadcasts, agent answers |
| TCP 47812 | Computers on other networks connect out to the admin app (callback, 1.3) |
| UDP 9 | Wake-on-LAN magic packets (admin sends only) |

## Primitive encodings (same as .NET `BinaryWriter`, little-endian)

- `int32` / `int64`: little-endian two's complement.
- `bool`: one byte, 0 or 1.
- `string`: length in bytes of the UTF-8 text as a 7-bit variable-length integer (low 7 bits first, high bit = more), then the UTF-8 bytes.
- .NET ticks: 100 ns units since 0001-01-01 00:00 **local time**. Unix seconds → ticks: `(unix + 62135596800) * 10_000_000`, after adding the local UTC offset.

## Message (`Msg`)

```
int32 count            (0..1000)
count × { string key, string value }
int32 bodyLength
bodyLength bytes
```

Values are text. Numbers use invariant culture (`1234`, `0.5`). Booleans are `"1"` / `"0"`.
Requests carry `op` and `id`. The reply copies `id`. A failure reply has `err` (text for the admin).

## Key

`key = PBKDF2-HMAC-SHA256(password UTF-8, salt = "HCL-OfficeConnect/v1/office-password", 200000 iterations, 32 bytes)`.
The salt is fixed for compatibility; do not rename it.

## Handshake

1. Client → server: `"OCv1"` + 32 random bytes `cn`.
2. Server → client: `"OCv1"` + 32 random bytes `sn`.
3. Keys: `HMAC-SHA256(key, ascii(label) ‖ cn ‖ sn)` for the labels `c2s-enc`, `c2s-mac`, `s2c-enc`, `s2c-mac`.
4. Client sends `auth` (`v` = version). If the server can't verify it, the server **closes the connection without
   answering**; the client reports "wrong password" when the connection closes (or, from an older agent, when it gets a
   `denied` frame it can't verify). Never answer an unproven peer with anything sealed under the office key: a frame
   made with the key lets whoever connected test password guesses offline.
   An agent shuts out an address for 15 minutes after 5 wrong passwords within 10 minutes, and accepts at most 16
   connections from one address at a time.
5. Server sends `hello`.

## Frame

```
int32 len  (= 16 + ciphertext + 32; 64 ≤ len ≤ 32 MiB, (len−48) % 16 == 0; 64 KiB during the handshake)
16 bytes IV (random)
ciphertext = AES-256-CBC-PKCS7(sendEnc, IV, Msg bytes)
32 bytes MAC = HMAC-SHA256(sendMac, int64 seq ‖ IV ‖ ciphertext)
```

`seq` starts at 0 per direction and increases by one per frame.

## hello (agent → admin)

| Field | Meaning |
|---|---|
| machine, user | Computer name, signed-in person ("" or "Nobody signed in") |
| os | Human OS text |
| platform | `windows`, `macos` or `android` (new in 1.3; missing or unknown = windows) |
| mac | Primary MAC address `aa:bb:cc:dd:ee:ff` for Wake-on-LAN (1.3) |
| v | App version |
| sw, sh | Screen size in pixels (all monitors) |
| pv | Rules version the agent has |
| aid | The computer's own id, stays the same on every network: `w-<MachineGuid>-<8 hex>` (Windows), `m-<IOPlatformUUID>-<8 hex>` (Mac), `a-<ANDROID_ID>-<8 hex>` (Android). Letters, digits, `_ . : -`, at most 64 |
| ip, net, wifi | Its address, its network key and Wi-Fi name (see Networks below). `frame` and `status` replies carry them too |
| via | `direct` (admin connected) or `callback` (the agent connected to the admin) |

## Requests (admin → agent)

| op | Fields | Reply |
|---|---|---|
| ping | | pong |
| frame | w (160–3840; at most 640 unless this connection's `mode` is view or control, so a sharp picture always comes with the viewing notice), q (10–95) | `frame`: w, h, idle (s), app, title, signedIn, user, inbox (count), alerts (count, 1.3); body = JPEG |
| status | | same as frame, no picture, w=h=0 |
| inbox | | body = lines `HH:mm\ttext`; clears the queue. `[HELP] ` prefix = help request |
| alerts (1.3) | | body = lines `yyyy-MM-dd HH:mm\tkind\ttext`; clears the queue. kind = `app`, `usb`, `tamper`, `health` (1.4) |
| info (1.3) | | `info`: platform, os, osBuild, model, cpu, cores, ramMB, diskGB, diskFreeGB, uptimeMin, ips (comma list), macs (comma list), battery (% or -1), user, machine, v, ack (1.4: `yyyy-MM-dd HH:mm` the employee read the current monitoring notice, empty if not) |
| open (1.3) | url (http/https only) | ok; opens in the employee's default browser |
| report | date `yyyy-MM-dd` | `report`: date, first, last, active, idle, hours (24 comma-separated minutes), user, offpc (1.4, only when > 0: minutes away from the PC that the employee said were work), away (1.4, only when set: lines `HH:mm\tHH:mm\treason`); body = 2 × { int32 n, n × { string name, int32 minutes } } (apps, then sites) |
| days (1.4) | from, to (`yyyy-MM-dd`, at most 62 days, not in the future) | `days`; body = UTF-8 lines `date\tfirst\tlast\tactive\tidle\toffpc` (one per day, first/last empty when unused). Used for attendance |
| shots | date | body = lines `HHmmss` |
| shot | date, name | body = JPEG |
| getpolicy | | `policy` (fields below) |
| setpolicy | policy fields | ok |
| power | a = restart / shutdown / cancel / logoff | ok |
| mode | m = view / control / none | ok (drives the black/red notice) |
| mouse | x, y (0–1 over all screens), a = move/down/up, b = left/right/middle | none (fire and forget) |
| wheel | d (Windows units, 120 = one notch, + = up) | none |
| key | vk (Windows virtual-key code), down, ext | none |
| lock | on | ok |
| msg | text (≤ 2000) | ok |
| paths | | `paths`: user, signedIn, desktop, fromAdmin, outbox, sep (`\` or `/`, 1.3) |
| ls | path ("" = drives/volumes), user | `list`; body = int32 n, n × { string name, bool isDir, int64 size, int64 ticks } |
| get | path, off, len (≤ 1 MiB), user | `data`: size; body = bytes |
| put | path, off, final, user; body | ok: saved (final path, made unique: `name (2).ext`) |
| outdone | name | ok; moves `Send to Admin/name` into `Send to Admin/Sent/` |
| hubs | list (comma list of `host:port`) | ok: n. The agent saves the admin's addresses in `hubs.txt` (newest first, at most 8) |
| dial | token | ok. Callback connections only: the agent opens one more connection to the same admin with that token |
| bye | retry (10–900 s) | none. Callback connections only: the admin reaches this computer directly, so it waits before calling again |
| wol | mac, ip | ok. The agent sends Wake-on-LAN on its own network (to wake a computer the admin can't reach) |
| health (1.4, Windows) | | `health`: diskFreeGB, diskGB, av (name), avOn (1/0/-1), avCurrent (1/0/-1), fw (1/0/-1), reboot, uptimeMin, ram (% used), ramMB, issues (count); body = TSV rows `kind\ttext` (kind = disk, antivirus, firewall, restart, memory) |
| procs (1.4, Windows) | | `procs`; body = TSV rows `pid\tname\tcpu%\tmemMB\tsession\ttitle` |
| kill (1.4, Windows) | pid | ok. System processes and OfficeSight itself are refused. Logged; the employee gets a short notice |
| services (1.4, Windows) | | `services`; body = TSV rows `name\tdisplay\tstatus\tstartType` |
| svc (1.4, Windows) | name, a = start / stop / restart | ok. The OfficeSight service is refused. Logged; notice |
| apps (1.4, Windows) | | `apps`; body = TSV rows `name\tversion\tpublisher\tinstallDate\tMB` |
| run (1.4, Windows) | cmd, t (5–60 s) | `run`: exit, timedOut; body = output (UTF-8, ≤ 256 KB). Runs `cmd.exe /d /c` hidden as the agent's account. Logged; notice |

TSV rows (1.4): fields separated by tab, rows by `\n`; tabs and line breaks inside a field are replaced by spaces.
Older agents answer the 1.4 requests with an error (`Unknown command`); the admin then falls back (attendance reads
`report` day by day) or says the PC needs 1.4.

Employee messages starting `[FIX] ` (1.4) are requests to correct a day: `[FIX] yyyy-MM-dd|HH:mm|HH:mm|reason`.

Paths are the agent's own: `C:\Users\…` on Windows, `/Users/…` on Mac. The admin joins remote
paths with the agent's separator (`paths.sep`, or `/` when the path starts with `/`).

### Keys on a Mac agent

The admin always sends Windows virtual-key codes. Mac agent mapping: VK_LWIN/VK_RWIN (0x5B/0x5C) → Command,
VK_CONTROL (0x11, 0xA2, 0xA3) → Control, VK_MENU (0x12, 0xA4, 0xA5) → Option.
Windows admin controlling a Mac: Ctrl is sent as 0x5B (Command) and the Windows key as Control, so Ctrl+C copies.
Mac admin controlling Windows: Command is sent as Ctrl (0x11).

## Rules (policy fields)

| Field | Meaning |
|---|---|
| apps | Lines of app names (Windows: process name without .exe; Mac: app name or bundle id, lowercase) |
| sites | Lines of domains |
| usb | Block USB storage |
| shotMin | Screenshot every N minutes (0 = off) |
| keepDays | Keep screenshots N days |
| pv | Version (UTC ticks when saved) |
| hoursOn (1.3) | 1 = app and site blocks apply only in work hours |
| from, to (1.3) | `HH:mm` |
| days (1.3) | Comma list, 1 = Monday … 7 = Sunday |
| askAway (1.4) | Ask the employee what they were doing after N minutes away (5–120). Sent only when on |
| private (1.4) | Lines of app names or title words whose screenshots and previews are blurred. Sent only when set. Banking and password-manager apps are always blurred |

New fields are only sent when they are not the default, so a 1.3 policy is byte-for-byte the same (Mac test vectors).

## Computers on other networks (callback)

Offices often chain routers: each router is its own network and the admin app can't connect into the others.
The agent connects out instead, to every admin address it knows (from setup's *Other Wi-Fi…*, `--install --admin ADDRESS`,
or a `hubs` request), on TCP 47812:

1. Agent sends one plain line: `OCREV1 <aid> <token>\n`. Token `-` = its main connection, else the token of a `dial`.
2. Then the normal handshake runs **with the roles turned round**: the admin sends `OCv1` + nonce and `auth` (it
   still has to prove the office password), the agent answers and sends `hello`. The admin checks `hello.aid` = the line's id.
3. From then on it is an ordinary connection: the admin sends requests, the agent answers.

In step 2 the admin sends `auth` first, which would let anyone who dials the admin collect a frame to test password
guesses against. So the admin runs the handshake only for an `aid` it already knows, for the token of a `dial` it
is waiting for, or while the admin has opened *Computers on other Wi-Fi…* (*Add by address* on Android) in the last
30 minutes. Anything else is closed after the first line. (An `aid` is not secret, so this narrows the exposure; it
doesn't remove it. See *Known limits*.)

The agent retries 3 s after a connection that worked and 5, 10, 20, 40, then every 60 s while the admin can't be reached.
The admin lists such a computer under the key `id:<aid>`.

### Networks

`net` is the network's range, `192.168.0.x` for /24 (else `10.1.0.0/16`), followed by `#` and a router code when the
computer can read its router's hardware address: the first 3 bytes, as hex, of HMAC-SHA256(key = `officesight-router`,
data = the 12 lowercase hex digits of the router's MAC). Two routers that both hand out 192.168.0.x then still count as
two networks. Apps show only the part before `#`.

## Discovery

Admin sends the ASCII text `OCDISCOVER1` to UDP 47811 (broadcast and each subnet's broadcast).
Agent answers `OCAGENT1|machine|user|tcpPort|version|platform` (platform added in 1.3). `user` is left empty:
anyone on the network can ask, so the signed-in person's name is only given after the password is proved (`hello`).

## Network scan (admin, finds computers without OfficeSight)

For each local IPv4 subnet (up to /22): TCP connect to ports 445, 3389, 22, 548, 5900, 62078, 80, 443, 47810
with a 400 ms timeout, at most 64 at a time. Then read the ARP table. Guess: 445/3389 → Windows; 548/5900/22 →
Mac or Linux; 62078 → iPhone/iPad; only 80/443 → printer, camera or router; 47810 open → OfficeSight agent.
Name from reverse DNS.

## Android phones (1.3)

The Android employee app speaks this protocol unchanged (shared Kotlin core in `android/core`, tested against the same vectors). What differs:

- `frame` with no picture and `note=screen-sharing-off`: Android asks the employee to allow screen viewing after every restart. The phone shows a notification; the admin shows the reason.
- `mouse`: a left press, moves and release become one tap, long press or swipe. Right button = Back, middle = Home. `wheel` scrolls. Only in control mode, as everywhere.
- `key`: letters, digits and symbols are typed into the focused field; Esc = Back, Home = Home, Menu (0x5D) = Recent apps, Enter, Backspace, Delete, arrows; Ctrl+A/C/V/X.
- `power`: `restart` and `shutdown` are refused with a clear error (not possible without a factory-reset device-owner setup). `logoff` locks the screen. `wol` is not offered.
- Files: the employee folders are `Download/OfficeSight/From Admin` and `Download/OfficeSight/Send to Admin`; paths use `/`.
- `alerts` kind `tamper` is also sent when control, lock protection or the app is turned off on the phone.

## Known limits

These come from the design and are not fixed by the hardening above. Tell customers about them plainly.

- **One shared office password.** Every device uses a key derived from the same password with a fixed salt, and
  the stored key (`agent.key` on Windows, the app's settings on Android) works directly as the credential. Anyone
  who learns the password, or copies the key from one employee device with administrator or root rights, can reach
  every device in the office. Passwords for new offices must have at least 12 characters.
- **Offline guessing is still possible for someone who records traffic.** The handshake proves the password with
  an HMAC-keyed exchange, so a recorded handshake (or a callback that reaches an admin while *accept new computers*
  is open) can be checked against guesses offline, at the cost of PBKDF2 (200,000 rounds) per guess.
- **No forward secrecy.** Session keys come only from the office key and the two nonces; whoever later learns the
  password can decrypt traffic they recorded earlier.
- **The lock screen is a full-screen window, not a Windows lock.** It stops casual use; it does not stop someone
  who signs out, uses another account or the security screen (Ctrl+Alt+Del).
- **Apps are blocked by process name.** A renamed program gets through. Use Windows' own app control (AppLocker or
  Smart App Control) where it matters.

Fixing the first three needs protocol v2: a password-authenticated key exchange (for example CPace or OPAQUE) or
per-device keys enrolled once, plus an ephemeral Diffie-Hellman exchange per connection. That has to ship in the
Windows, Mac and Android apps together.
