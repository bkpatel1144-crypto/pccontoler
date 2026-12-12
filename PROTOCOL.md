# OfficeSight wire protocol (v1, app version 1.3)

Every admin app (Windows, Mac) talks to every employee agent (Windows, Mac) with this protocol.
Anything here that changes must change in `src/Common/*.cs` **and** `mac/Sources/OfficeSightCore/*.swift`.

## Ports

| Port | Use |
|---|---|
| TCP 47810 | Encrypted connection, admin → agent |
| UDP 47811 | Discovery, admin broadcasts, agent answers |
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
4. Client sends `auth` (`v` = version). If the server can't verify it, the server sends `denied` under its own keys and closes; the client fails to verify that frame and reports "wrong password".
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
| platform | `windows` or `macos` (new in 1.3; missing = windows) |
| mac | Primary MAC address `aa:bb:cc:dd:ee:ff` for Wake-on-LAN (1.3) |
| v | App version |
| sw, sh | Screen size in pixels (all monitors) |
| pv | Rules version the agent has |

## Requests (admin → agent)

| op | Fields | Reply |
|---|---|---|
| ping | | pong |
| frame | w (160–3840), q (10–95) | `frame`: w, h, idle (s), app, title, signedIn, user, inbox (count), alerts (count, 1.3); body = JPEG |
| status | | same as frame, no picture, w=h=0 |
| inbox | | body = lines `HH:mm\ttext`; clears the queue. `[HELP] ` prefix = help request |
| alerts (1.3) | | body = lines `yyyy-MM-dd HH:mm\tkind\ttext`; clears the queue. kind = `app`, `usb`, `tamper` |
| info (1.3) | | `info`: platform, os, osBuild, model, cpu, cores, ramMB, diskGB, diskFreeGB, uptimeMin, ips (comma list), macs (comma list), battery (% or -1), user, machine, v |
| open (1.3) | url (http/https only) | ok; opens in the employee's default browser |
| report | date `yyyy-MM-dd` | `report`: date, first, last, active, idle, hours (24 comma-separated minutes), user; body = 2 × { int32 n, n × { string name, int32 minutes } } (apps, then sites) |
| shots | date | body = lines `HHmmss` |
| shot | date, name | body = JPEG |
| getpolicy | | `policy` (fields below) |
| setpolicy | policy fields | ok |
| power | a = restart / shutdown / cancel / logoff | ok |
| mode | m = view / control / none | ok (drives the blue/red notice) |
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

## Discovery

Admin sends the ASCII text `OCDISCOVER1` to UDP 47811 (broadcast and each subnet's broadcast).
Agent answers `OCAGENT1|machine|user|tcpPort|version|platform` (platform added in 1.3).

## Network scan (admin, finds computers without OfficeSight)

For each local IPv4 subnet (up to /22): TCP connect to ports 445, 3389, 22, 548, 5900, 62078, 80, 443, 47810
with a 400 ms timeout, at most 64 at a time. Then read the ARP table. Guess: 445/3389 → Windows; 548/5900/22 →
Mac or Linux; 62078 → iPhone/iPad; only 80/443 → printer, camera or router; 47810 open → OfficeSight agent.
Name from reverse DNS.
