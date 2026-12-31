# Changelog

## 0.8.13 (service mode: permanent tray resident)
- No quit path anymore: the Quit button is now **Hide** (sends every window to the tray) and the tray menu has no Quit item. Closing windows already hid to tray; now the process lives until logoff/reboot like a service. (It worked around a real annoyance: accidental quits left the helper dead until next logon.)
- Optional watchdog (`tools/Install-LegionHelperWatchdog.ps1`, elevated once): task `LegionHelperWatchdog` checks every 5 minutes (~0.4 s PowerShell spawn per check, near-zero average CPU) and relaunches the helper via its logon task if it ever exits/crashes. Maintenance stop: end the `LegionHelper` task in Task Manager, or untick Run on startup and delete both tasks.

## 0.8.12 (Guide belongs to Game Bar)
- Corrected Guide handling: the physical Xbox Guide button is Game Bar's again — the helper no longer toggles on it (presses are only logged when observed).
- The **Guide button** shortcut action (assignable to Legion L/R) now presses Guide on a ViGEm virtual pad — the way GoTweaks opens Game Bar in Xbox mode, where Win+G is ignored — with Win+G as a desktop fallback when the ViGEmBus driver isn't installed. The 0.8.11 `guide:toggle` config id is still accepted and now means this. Opening the helper itself remains Legion L toggle / Desktop-front-button in fullscreen (TopMost overlay).

## 0.8.11 (Xbox mode opening + Guide button)
- Windows now surface over fullscreen Xbox mode / fullscreen games: when a fullscreen app is foreground, helper windows show TopMost (cleared again when hidden to the tray) instead of opening invisibly behind ORBIT. Autostart itself was already working (elevated logon task) — this makes the toggled window actually visible there.
- **Guide button** (Xbox button, XInput 0x0400) now toggles the helper from anywhere, like Legion L — Xbox mode/Game Bar prefer Guide over Win+G. Unknown XInput bits are logged for diagnosis on drivers that report Guide differently. A new **Guide button** shortcut action (Shortcuts window / Legion L/R assignment) triggers the same toggle, so a Legion button can be remapped to Guide behaviour instead of a Win+G keystroke that Xbox mode ignores.
- In fullscreen, the **Desktop front button** (whose firmware Win+G Xbox mode ignores) also toggles the helper.

## 0.8.10 (no more UAC prompts)
- Manual launches no longer prompt: the exe now starts `asInvoker` and relays to the already-elevated tray instance through its silent `HighestAvailable` logon task (asking it to show the window via a request file, since named-event signaling is blocked across integrity levels), instead of demanding administrator rights on every double-click. The classic UAC relaunch remains only as a one-time fallback when the logon task does not exist yet — tick **Run on startup** once and launches are prompt-free forever. Autostart behaviour is unchanged.

## 0.8.9 (startup apps visibility)
- Autostart is now also listed in **Settings → Apps → Startup** (and Task Manager → Startup) as "Legion Helper", via a Startup-folder launcher that triggers the existing elevated logon task hidden — no extra UAC prompt at sign-in. A second background (`-tray`) launch while the helper is already running now exits silently instead of popping the window up, so overlapping autostart triggers (logon task + Startup entry) stay invisible.

## 0.8.8 (controller navigation activation fix)
- Fix: controller navigation appeared dead because `Show()`/`Activate()` could not steal foreground from the Game Bar overlay or another app — the window was visible but unfocused, and navigation (foreground-gated for safety) stayed suppressed. Showing a window now force-activates it (Alt tap + `SetForegroundWindow`/`BringWindowToTop` + `AttachThreadInput` fallback), so D-Pad/A/B work immediately after opening via Legion L / tray / window cycling.
- Fix (found by the diagnostics above): the foreground check compared `GetWindowThreadProcessId`'s *return value* (a thread ID) against our process ID, so it rejected even our own foreground window. It now compares the out-parameter process ID.
- Fix: focus could get trapped on the power-mode combo (and sliders), because every direction sent arrow keys there. Up/Down now always move focus (arrows only navigate an open dropdown), and Left/Right adjust sliders/open dropdowns but move focus elsewhere — so the whole window is traversable and every control below the mode selector is reachable.
- Legion L now toggles by default: pressing it opens the app, pressing it again sends every window back to the tray (the hide path now covers child windows too). The Legion button watcher reads the HID stream directly, so this works the same at the desktop, in a game, and in Xbox mode next to ORBIT — the tray helper autostarts at logon and stays resident throughout.
- Diagnostics: presses that arrive while a Legion Helper window is visible but gated out (not foreground, or paddle held) are now logged as `NAV gated: …`; synthetic-key failures log the Win32 error. Per-intent and focused-control lines remain in the log for support.

## 0.8.7 (controller navigation)
- The app's windows are now fully navigable from the controller (new `Hardware/GamepadNav.cs`): **D-Pad / left stick** moves focus (with hold-to-repeat), **A** activates (opens combos, toggles checks, presses buttons), **B** goes back (closes an open dropdown, else hides the window to the tray), **LB/RB** (or X/Y) cycles windows, **Start** shows the main window, **View** hides everything to the tray.
- Navigation only acts while a Legion Helper window is in front, pauses while joystick/gyro mouse emulation is on (the sticks belong to the mouse then), and stands down while a back paddle is held so paddle chords keep priority.
- Focus is now visible: themed buttons draw a white focus border, checkboxes highlight on focus, and the custom slider joined the tab order and accepts all four arrow keys.
- Toggle in **Extra → Controller navigation** (on by default; existing configs without the setting default to on).

## 0.8.6 (cleanup, both devices kept)
- Removed dead code with no callers on either device (`QueryRaw`, `Send`, `GetGyroMode`, `UseRgbProfile`, `IsGoS`, `HIDP_OK` and unused LampArray HID imports).
- Consolidated the duplicated SetupDi HID enumeration in `ControllerState` onto the shared `HidEnum` (Go S state path now resolves through `HidEnum.Devices()`); behaviour on Go S and Go 2 is unchanged.
- Fixed the Go 2 `SetFeature` value cache to use the same keys the getters read (`rgb`/`touchpad`/`imu`/…), so cached fallbacks actually hit.
- Controller window: the polling-rate row is now hidden on the Legion Go 2 (no firmware command there) instead of showing a disabled control; it is unchanged on the Go S.
- No functionality dropped: Legion Go S and Legion Go 2 support are both retained. Verified with `-probe-write` on 83N0/8ASP2.

## 0.8.5 (Legion Go 2 port)
- Added support for the **Legion Go 2** (83N0 / 8ASP2, Ryzen Z2 Extreme, `17EF:61EB`..`61EE`), detected automatically; the Go S path is unchanged.
- Shared HID enumeration (`Hardware/HidEnum.cs`) so the vendor command, state-stream and LampArray readers open the correct interface (mi_02 / mi_03 / mi_06).
- Go 2 `05`-prefixed 64-byte command protocol for status, lighting, vibration, touchpad, button remapping, deadzones, gyro and auto-sleep, replacing the Go S `[cmd, sub]` protocol.
- State stream now parses Legion L/R, Y1/Y2/Y3/M1/M2/M3 and Desktop/Page on the Go 2; back-paddle chords read the paddles from the stream instead of remapping them in firmware, so Legion Space's mappings are untouched.
- Legion Space coexistence: XInput + vendor-stream registers (`04/0F=01`, `04/10`, `04/11`, `06/6A`) and a 3 s keep-alive, written on connect by the always-on state watcher.
- LampArray supports 18 lamps with merged range updates; live RGB effects and the ring preview are device-aware.
- WMI: verified the same Gaming Zone calls on the Go 2; fan curves are left to the firmware's per-mode tables unless the user explicitly sets one; charge limit is re-applied at startup.
- Go 2-only buttons in the controller window; unsupported calls (polling rate, media-key remaps) are hidden rather than issued.
- New `-probe` and `-probe-write` diagnostic modes logging every hardware call to `%AppData%\LegionHelper\log.txt`.

## 0.8.4
- The app has its own icon instead of the default exe icon: the tray icon's ring and dot, split into the four mode colours (Quiet green, Balanced blue, Performance red, Custom orange). It is generated by `app/Assets/make-icon.ps1`.
- Fix: after unplugging the charger while the console was asleep, the stick lights could stay frozen on the charging display (e.g. red). Waking up, the controller didn't answer yet, so it was left in per-LED (Dynamic Lighting) mode with nothing driving it. Leaving per-LED mode now checks that the switch worked and retries for up to ~15 s.
- Fix: in that stuck state, every mode change flipped the controller into Dynamic Lighting and back. The mode flash no longer switches the controller's lighting mode at all: with a live effect it flashes in the live engine, otherwise it only rewrites the static profile. If the controller is found stuck in per-LED mode, the next flash switches it back once and re-applies your effect.
- Fix: every mode change made the controller reconnect ("Controller reopen" in the log), which could cut a flash short and leave its colour in the stored lighting profile. That colour then blinked briefly when going from a live effect to Off. Choosing a built-in effect or Off no longer rewrites the lighting mode either, "Off" now also resets the stored profile, a flash that loses the controller still restores your lighting, and leaving a live effect turns the lights off before switching.

## 0.8.3
- New RGB option: **Show charge level while plugged in**. When the charger is connected, the sticks switch to a charging display, even if the lights are set to Off or the controller's master switch is off:
  - Filled segments show the charge level (red / yellow / green, like the Battery gauge).
  - The segment being filled right now pulses between 7% and full brightness, one cycle every 2 s.
  - Full, or held at the charge limit: the pulse stops and the gauge turns solid green.
  - Unplugging the charger restores your effect (or Off).
  - It needs the app running, so it stops while the console sleeps. On the Legion Go S, turning the screen off (power button or the idle timeout) also enters Modern Standby, so set "When plugged in, turn my screen off after" to Never if you want it to keep showing.
- Live effects start at 7 o'clock on the left stick, the first LED after the gap at the bottom, instead of 9 o'clock. Gauges (charge level, Battery gauge, CPU load) now fill sector by sector: the bottom-left sector at 33%, the top one at 67%, the right one at 100%. This applies to every live effect.

## 0.8.2
- New shortcut action: **Touch keyboard show / hide**. It toggles the Windows touch keyboard (the one used on tablets), which has no hotkey of its own. It works on back-paddle combos and on Legion L / Legion R.
- Fix: closing the app with a plain close request (e.g. `taskkill` without `/f`) left the process running without a window or tray icon, and the next launch crashed it. It now exits cleanly.
- Closing the main window to the tray also hides the RGB and Shortcuts windows.

## 0.8.1
- **Legion L / Legion R** can run actions (confirmed on the device) (Shortcuts window → Legion buttons). They can't be remapped, but their presses are read from the controller's state stream (mi_06, byte 1).
- New actions: **Joystick mouse on / off**, **Gyro mouse on / off**, **Open Legion Helper**.

## 0.8.0
- **Mode cycle shortcut** supports keyboard combinations: Ctrl / Alt / Shift / Win + F1-F22, A-Z or 0-9. Normal keys require a modifier so they aren't stolen from other apps, and combinations already used by another app are reported. F13-F22 still work alone (e.g. on a back paddle). Paddle shortcuts (F23/F24) are independent and work alongside.

## 0.7.7
- RGB window: the status line only appears while switching modes or on errors (no more permanent "Live").

## 0.7.6
- RGB window warns when Windows Dynamic Lighting ("Use Dynamic Lighting on my devices") is on while a live effect is selected, with an **Open settings** button that jumps to Settings → Personalization → Dynamic Lighting.

## 0.7.5
- Low-battery warning pulses between 7% and 100% (not fully black) and ignores the Brightness slider, so it is always clearly visible.

## 0.7.4
- Low-battery warning pulse is 3× slower (one cycle every 3 s) and fades fully to black between pulses.

## 0.7.3
- Battery gauge preview: dragging to 15% or below with "Low battery warning" enabled shows the red warning pulse.
  CPU temperature and CPU load previews don't affect it. Outside of preview, the warning still follows the real
  battery in every live effect.

## 0.7.2
- Live effects reordered: informative effects (CPU temperature, CPU load, Battery gauge) on the left, decorative ones
  (Color wheel, Spinning comet, Mode color) on the right.
- **Preview slider** for the informative effects replaces the unused Speed slider.
  - Hold and drag to simulate a value (temperature 30-100 °C, load or battery 0-100%) on the real rings and in the
    on-screen preview.
  - Let go to return to live data.
  - At rest, the thumb follows the live value.

## 0.7.1
- Spinning comet fades in as well as out, so it reads as a smooth spinning glow.
- CPU load and battery gauges: empty segments are fully off. They used to glow dimly in yellow/red, because the LEDs
  are visible even at 5-10%.

## 0.7.0
- **New RGB window**, opened with the RGB button on the main window or from the tray. Lighting moved here from the
  Controller window.
  - **Built-in firmware effects:** off, solid, breathe, chroma and rainbow, with colour, brightness and speed.
  - **Live per-LED effects:** CPU temperature, battery gauge, CPU load, spinning comet, colour wheel and mode colour.
    They use the controller's HID LampArray mode (6 lamps) at about 30 fps, costing about 1% of one CPU core.
  - **Live preview** of both rings.
  - **Low-battery warning** overlay.
  - **Mode flash:** in per-LED mode it plays on the lamps.
  - **Hand-back:** returns the LEDs to the firmware on Off or Quit, and re-enters per-LED mode after sleep.
- Documented the per-LED interface and the physical LED map (`docs/controller-protocol.md`, `docs/images/led-map.png`).

## 0.6.0
- **Battery charge target slider:** 80 / 85 / 90 / 95%.
  - 80% uses the firmware limit.
  - Higher targets are managed by the app: the limit turns on at the target, with 2% hysteresis.
- Verified on device: charging stops at the target and the level holds, without discharging to 80%.
- Investigated `0x03010002` on AC. It has no effect on charging, so targets below 80% aren't possible.
- Sliders support a step size, so the charge slider snaps to 5%.

## 0.5.6
- Viewing Quiet / Balanced / Performance (with "Use in all modes" off) shows that mode's factory fan curve,
  read-only and without points, titled "Factory fan curve for …". The custom-curve controls are hidden there.

## 0.5.5
- **Fix:** the firmware shares one fan table across all modes, so a custom fan curve used to stay active in
  Quiet / Balanced / Performance. Presets now get the factory fan table again, including when switching with the
  Legion button.
- New **"Use in all modes"** option keeps your fan curve active everywhere, for those who want that.

## 0.5.4
- Fans + Power has **Custom / Quiet / Balanced / Perf.** tabs. The firmware presets are shown read-only, and
  viewing a tab never changes the mode.
- The mode buttons on the main window have tooltips with each mode's SPL / SPPT / FPPT.

## 0.5.3
- While back-paddle shortcuts are on, Y1/Y2 are locked in the Controller window ("Reserved for shortcuts").
  Reset all buttons leaves them alone.
- F23/F24 are no longer offered as mapping targets; they're reserved internally for the paddles.
- The vibration-strength test rumble is cut short, to about 0.2 s.

## 0.5.2
- The mode flash uses saturated LED colours that are easy to tell apart on the stick rings: pure green, deep blue,
  pure red and LED orange. The on-screen colours are unchanged.

## 0.5.1
- The stick-light mode flash now handles rapid switching. A new mode change interrupts the running animation and
  shows the latest mode's colour. Your lighting is saved once per burst and restored at the end.

## 0.5.0
- **Back-paddle shortcuts:** hold Y1 or Y2 and press D-pad or A/B/X/Y, for 16 combinations. Each one can run:
  - mode changes
  - lights, mouse mode, screen refresh rate, show/hide app, charge limit
  - keyboard presets or keys
- New **Shortcuts** button on the main window and in the tray menu.
- The mode-cycle hotkey is limited to F13-F22, because F23/F24 are reserved for the paddles.

## 0.4.3
- **Gyro mouse rebuilt in software.** It uses the Windows Sensor API, removes the IMU bias automatically, and
  doesn't drift.
- New gyro options: yaw/roll for left-right, Invert X/Y, and a Calibrate button.
- Gyro and joystick mouse modes share the same click buttons: RT/LT, or RB/LB.
- The custom power-limit ranges now update when switching between AC and battery.
- Release builds no longer contain debug symbols or local paths.

## 0.4.0
- **New UI controls:** themed dropdowns and checkboxes.
- Sub-windows are owned by the main window, so they stay on top and come back with it from the taskbar.
- New **Extra** window:
  - on-screen mode pop-up
  - optional mode-colour flash of the stick lights
  - F13-F24 mode-cycle hotkey
- **Controller:**
  - key combinations (Ctrl/Shift/Alt/Win + key)
  - joystick mouse (stick choice and sensitivity; RT/LT or RB/LB to click)
- **Start hidden in tray** option for Run on startup.
- The Controller window now uses three columns.

## 0.3.1
- F13-F24 added as mapping targets.
- Key tester in the Controller window.

## 0.3.0
- Controller button remapping: gamepad, keyboard, mouse and media targets, and reset to defaults.

## 0.2.0
- Automatic mode switching between AC and battery.
- Working 80% battery charge limit.
- Controller window:
  - RGB lighting
  - vibration
  - polling rate
  - touchpad and gyro toggles
  - stick and trigger deadzones

## 0.1.0
- First release:
  - performance modes
  - custom SPL/SPPT/FPPT
  - fan curve and full-speed fans
  - refresh rate
  - Windows power mode
  - tray icon
  - run on startup
