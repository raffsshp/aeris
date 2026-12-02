# Aeris

**Your system. Cooler.**

A lightweight Windows 11 utility for fan control and four-zone keyboard lighting on the **Dell G15 5525**. Built with C#/.NET 10, WPF and a system tray interface. The application, installer, documentation and diagnostics are in English.

[Download the 1.5.0 preview](https://github.com/raffsshp/aeris/releases/tag/v1.5.0) · [Release notes](CHANGELOG.md) · [Build instructions](docs/BUILD.md)

![Thermal dashboard](docs/images/thermal.png)

The 1.5.0 preview includes the pre-sign-in service. Its installation and session-zero startup were checked, but the elevated live IPC/hardware test and a complete reboot are still pending. The last stable release is [1.4.1](https://github.com/raffsshp/aeris/releases/tag/v1.4.1).

## Fan control

Both fans follow the highest selected valid temperature. The primary WMI sensor and NVIDIA driver reading are shown separately. Reading the RTX can keep it awake in Optimus mode.

| Mode | Default behavior |
| --- | --- |
| **Off / BIOS** | Restores the captured firmware profile; the fans remain available. |
| **Auto** | Balanced proportional curve. BIOS control below 45 °C; 100% demand at 85 °C. |
| **Turbo** | Aggressive curve. Game Shift maximum at 75 °C, released at 72 °C after the fall delay. |
| **Max** | Continuous native Game Shift maximum cooling. |

**Settings** edits temperature/demand points, the Turbo threshold, hysteresis and idle threshold. Ramp-up, ramp-down and polling intervals are configurable. Demand percentage is not an exact RPM percentage. G/F9 keeps its firmware behavior and takes priority over a custom curve.

![Curve editor](docs/images/curves.png)

Independent recovery attempts to restore the previous profile after a crash or expired heartbeat. The last explicitly selected fan mode is restored at startup. The default on a fresh installation is **Off / BIOS**. Suspension restores BIOS control temporarily and resumes the selected mode after wake.

With the optional **Aeris Thermal Control** Windows service installed, cooling starts before sign-in and continues when the interface exits. The interface sends settings to the service; only one Aeris controller owns the fans. Without the service, exiting Aeris restores the original profile.

## Appearance

The title-bar theme icon cycles **System → Light → Dark** with a single click. System is the default and follows the Windows app theme, including changes while Aeris is running. The theme and RTX detection preference are saved.

![Light theme](docs/images/thermal-light.png)

## Displays

Monitor controls are hidden and inactive in 1.5.0. Opening Aeris does not discover displays, send brightness commands or create dimming overlays. The experimental display implementation remains in the source for future work.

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

1. Download `Aeris-Setup-1.5.0-x64.exe` and `SHA256SUMS.txt` from the release.
2. Run setup from your own administrator account. The .NET runtime is included.
3. Keep **Start fan control before sign-in** enabled to install the automatic Windows service. Choose whether to open the tray interface after sign-in and create a desktop shortcut.
4. Open Aeris and select a fan mode. Closing the window keeps it in the tray; with the service installed, **Exit** closes the interface while cooling continues. Choose **Off / BIOS** to stop custom fan control.

Upgrades request a graceful shutdown of the previous instance. Startup uses an elevated interactive task. User settings are stored in `%LOCALAPPDATA%\Aeris`; the administrator-only shared thermal configuration is in `%PROGRAMDATA%\Aeris\service.json`. Uninstall restores the thermal profile and removes the service, program and startup task while retaining settings.

The service runs as LocalSystem in session zero with automatic startup and a Windows Management Instrumentation dependency. It waits for the Dell interface to become available. It cannot apply fan settings before Windows and the required hardware interface load. A complete power-on test still requires restarting the computer.

The executable and installer are not Authenticode-signed. A signed Git commit is separate from Windows publisher signing. Aeris installs no custom BIOS or kernel driver and sends no network telemetry.

## Requirements and validation

Windows 11 x64 build 22000+, Dell G15 5525, administrator access, the Alienware WMI thermal interface, AW-ELC `187C:0550` for lighting, and NVML for optional NVIDIA temperatures.

Validated with BIOS 1.28.0 and RTX 3060 Laptop GPU. Native Game Shift was confirmed in approximately 280–320 ms with peaks around 5,900/5,800 RPM; RPM readings appeared after approximately 2.5 seconds. This is not long-duration noise/temperature calibration or support for other models.

See [engineering notes](docs/INVESTIGATION.md). Tests use simulated hardware unless explicitly marked otherwise. Hardware-changing diagnostics are opt-in. Generated binaries, local diagnostics, downloaded tools and credentials are excluded from source control. The installer and checksums are GitHub release assets.

References: [AlienFX Tools](https://github.com/T-Troll/alienfx-tools), [Windows monitor configuration](https://learn.microsoft.com/en-us/windows/win32/monitor/monitor-configuration), [G5 compatibility report](https://github.com/emoacht/Monitorian/issues/707).
