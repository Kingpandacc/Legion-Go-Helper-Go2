# Legion Go 2 support (83N0 / 8ASP2, Ryzen Z2 Extreme)

Legion Helper was written for the Legion Go S (83L3/8ARP1, controller `1A86:E310/E311`).
This port adds the **Legion Go 2** (`17EF:61EB`..`61EE`, `6182`..`6185`) and keeps the Go S
path intact. Device selection happens once at startup in `Hardware/LegionDevice.cs` (SMBIOS
`Win32_ComputerSystemProduct` + HID VID/PID fallback), and every hardware reader takes its
parameters from there.

## What was different on the Go 2

| Area | Go S | Go 2 |
|---|---|---|
| WMI | `root\WMI` Gaming Zone | **identical** (verified live: mode, feature IDs, capability ranges, fan table) |
| Fan curves | one shared 10-point table | per-mode curves; only Custom / "all modes" is written, presets are left to firmware |
| Vendor HID | mi_03, page `0xFFA0`, 65-byte reports `[0, cmd, sub, ...]` | mi_02, page `0xFFA0`, report id `0x05` out / `0x04` in, **64-byte** reports |
| Commands | getter/setter pairs (`03/04`, `0F/10`, `11/12`, ...) | literal Legion Space commands (`05 00 B0 01 00`, `05 06 70 02 ...`, `05 00 12 0A ...`, ...) |
| State stream | mi_06, 33 bytes, Legion L/R = byte 1 bits 0/1 | mi_02, 64-byte `04 00 A1` / `04 3C 74`; L=0x80, R=0x40 at byte 16/18; paddles at +2; front buttons at 19 / +3 |
| Back paddles | remapped to F23/F24 + keyboard hook | read straight from the state stream (Y1 0x80, Y2 0x40) — no firmware mapping changes |
| LampArray | mi_04, 6 lamps | mi_03, **18 lamps**, 51-byte feature reports, report 5 = range update, 6 = control |
| Gyrometer | Windows Sensor API, prefer `VID_1A86` | same, prefer `VID_17EF` |

## Coexistence with Legion Space and the Legion buttons

`Hardware/Go2Vendor.cs` writes the same coexistence registers Legion Space uses when it starts:

```
05 00 01 04                 init / keep-alive (every 3 s, Legion Space uses 5 s)
05 00 04 11 00 02           report format 04:00:A1
05 00 04 0F 00 01          XInput ON alongside the vendor stream (global)
05 00 04 0F 03 01          ... left half
05 00 04 0F 04 01          ... right half
05 00 04 10 03 01 / 04 01  gyro HID reporting per half
05 06 6A 02/07 ...         high-quality IMU power + mode
```

`04/0F = 01` (XInput ON) is deliberately used instead of `02` (vendor-exclusive), so the
physical gamepad, Legion Space, and the vendor state stream all stay active. Nothing is killed,
disabled, or cloaked, and no Legion Space remaps are overwritten: on the Go 2, back-paddle
chords are detected from the state stream rather than by remapping Y1/Y2 in firmware.

`ControllerState` parses Legion L/R, Y1/Y2/Y3/M1/M2/M3 and Desktop/Page from the stream;
`MainForm` wires Legion L/R to the configured shortcuts and `PaddleChords` to the 16 chords.

## Command mapping (typed API -> Go 2 wire)

| Feature | Command |
|---|---|
| Status (RGB, brightness, mode, speed, vibration, touchpad, battery) | `05 00 B0 01 00` -> `04 00 B0 01 00` |
| Lighting enable | `05 06 70 02 [03\|04] [0/1] 01` |
| Lighting profile | `05 0C 72 01 [03\|04] [mode] R G B [brightness] [100-speed] [profile] 01` |
| Load profile | `05 06 73 02 [03\|04] [profile] 01` |
| Vibration | `05 06 67 02 [03\|04] [0..3] 01`, plus `05 00 06 06 00 [1..4]` haptics |
| Touchpad | `05 06 6B 02 04 [0/1] 01` |
| Button remap | `05 00 12 0A [ctrl] 01 11 01 [btn] [type] [codes...]` (type 1 gamepad, 2 keyboard, 3 mouse) |
| Stick deadzone | `05 06 3F 06 [ctrl] [0..50] 01` |
| Trigger travel | `05 00 0A 02 [ctrl] [start%] [end%]` |
| Gyro target off (software gyro mouse) | `05 00 0E 02 04 00` |
| Auto-sleep (per half) | `05 00 04 09 [03\|04] [minutes]` |
| Gamepad mode | `05 00 04 0E 03 [1=XInput\|2=DInput]` |

Polling rate and media-key remaps have no Go 2 firmware command; the UI hides them instead of
issuing invalid calls.

## Verification

```
LegionHelper.exe -probe         # read-only: WMI, HID enumeration, status, stream, getters
LegionHelper.exe -probe-write   # also re-applies current values + exercises LampArray
```

Output is appended to `%AppData%\LegionHelper\log.txt`. On 83N0/8ASP2 the expected result is:
`Device: Legion Go 2`, 9 enumerated HID interfaces, `Vendor command interface: open`,
`State stream: connected=True`, `LampArray: open, count=18`, and every setter `= True`.
