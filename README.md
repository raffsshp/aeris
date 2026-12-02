# Aeris

**Your system. Cooler.**

A lightweight Windows 11 utility for fan control, display brightness and four-zone keyboard lighting on the **Dell G15 5525**. Built with C#/.NET 10, WPF and a system tray interface. The application, installer, documentation and diagnostics are in English.

[Download the installer](https://github.com/raffsshp/aeris/releases/latest) · [Release notes](CHANGELOG.md) · [Build instructions](docs/BUILD.md)

![Thermal dashboard](docs/images/thermal.png)

## Fan control

Both fans follow the highest selected valid temperature. The primary WMI sensor and NVIDIA driver reading are shown separately. Reading the RTX can keep it awake in Optimus mode.

| Mode | Default behavior |
| --- | --- |
| **Off / BIOS** | Restores the captured firmware profile; the fans remain available. |
| **Auto** | Balanced proportional curve. BIOS control below 45 °C; 100% demand at 85 °C. |
| **Turbo** | Aggressive curve. Game Shift maximum at 75 °C, released at 72 °C after the fall delay. |
| **Max** | Continuous native Game Shift maximum cooling. |

**Configure curves** edits temperature/demand points, the Turbo threshold, hysteresis and idle threshold. Ramp-up, ramp-down and polling intervals are configurable. Demand percentage is not an exact RPM percentage. G/F9 keeps its firmware behavior and takes priority over a custom curve.

![Curve editor](docs/images/curves.png)

Independent recovery attempts to restore the previous profile after a crash or expired heartbeat. Normal exit and suspension also restore active custom control. Aeris starts in **Off / BIOS**.

## Displays

The internal panel uses Windows brightness control. Compatible external displays use DDC/CI. Changes apply live while dragging or scrolling over the slider.

**Odyssey G5 uses software dimming.** Hardware brightness commands can restart some G5 monitors, so Aeris blocks DDC/CI for that family. A temporary click-through overlay dims only the G5 image. It does not reduce the backlight, is removed on exit, and can be reset from the tray. Exclusive fullscreen games and the Windows secure desktop may bypass it.

![Display controls](docs/images/display.png)

## Keyboard

- Four-zone static colors, an English color picker, HEX and RGB 0–255 inputs.
- One **Apply** action for color, brightness and timeout, plus **On** and **Off**.
- Idle choices: Never, 30 seconds, 1/2/5/10/30 minutes, and 1/2 hours.
- Keyboard/touchpad activity restores lighting. External mouse motion does not reset the timer.
- Applied settings and manual off state survive a restart.

Firmware may require physical keyboard/touchpad activity before lighting responds. Independent BIOS AC/battery backlight timers can turn the light off sooner. Keep AWCC available until lighting and shortcuts have been checked; its components can compete for the same controller.

![Keyboard controls](docs/images/keyboard.png)

![English color picker](docs/images/color-picker.png)

## Install

1. Download `Aeris-Setup-1.4.1-x64.exe` and `SHA256SUMS.txt` from the release.
2. Run setup from your own administrator account. The .NET runtime is included.
3. Choose the optional Windows startup task and desktop shortcut.
4. Open Aeris and select a fan mode. Closing the window keeps it in the tray; **Exit and restore profile** stops it.

Upgrades request a graceful shutdown of the previous instance. Startup uses an elevated interactive task. Settings are stored in `%LOCALAPPDATA%\Aeris`; uninstall removes the program and startup task while retaining settings.

The executable and installer are not Authenticode-signed. A signed Git commit is separate from Windows publisher signing. Aeris installs no custom BIOS or kernel driver and sends no network telemetry.

## Requirements and validation

Windows 11 x64 build 22000+, Dell G15 5525, administrator access, the Alienware WMI thermal interface, AW-ELC `187C:0550` for lighting, and NVML for optional NVIDIA temperatures.

Validated with BIOS 1.28.0 and RTX 3060 Laptop GPU. Native Game Shift was confirmed in approximately 280–320 ms with peaks around 5,900/5,800 RPM; RPM readings appeared after approximately 2.5 seconds. This is not long-duration noise/temperature calibration or support for other models.

See [engineering notes](docs/INVESTIGATION.md). Tests use simulated hardware unless explicitly marked otherwise. Hardware-changing diagnostics are opt-in. Generated binaries, local diagnostics, downloaded tools and credentials are excluded from source control. The installer and checksums are GitHub release assets.

References: [AlienFX Tools](https://github.com/T-Troll/alienfx-tools), [Windows monitor configuration](https://learn.microsoft.com/en-us/windows/win32/monitor/monitor-configuration), [G5 compatibility report](https://github.com/emoacht/Monitorian/issues/707).
