# Aeris

**Your system. Cooler.**

A lightweight Windows 11 utility for fan control and four-zone keyboard lighting on the **Dell G15 5525**. Built with C#/.NET 10, WPF and a system tray interface. The application, installer, documentation and diagnostics are in English.

**Latest release: 1.6.1 · Windows 11 x64**

[**Download the Windows installer**](https://github.com/raffsshp/aeris/releases/download/v1.6.1/Aeris-Setup-1.6.1-x64.exe) · [SHA-256 checksum](https://github.com/raffsshp/aeris/releases/download/v1.6.1/SHA256SUMS.txt) · [GitHub release](https://github.com/raffsshp/aeris/releases/tag/v1.6.1) · [Build instructions](docs/BUILD.md)

The installer includes the .NET runtime, an optional automatic fan service and the sign-in tray interface. See [what changed in 1.6.1](CHANGELOG.md#161--2026-12-03).

![Thermal dashboard](docs/images/thermal.png)

Version 1.6.1 fixes recovery-journal file-sharing failures that could pause boost during gaming, and enforces a single production interface across versions and sessions. It includes the pre-sign-in service. A complete power-on before sign-in still requires a manual reboot check. Firmware boost-to-RPM behavior is hardware dependent.

## Fan control

Only one production interface is allowed. Reopening Aeris activates the existing window; service and recovery remain separate background processes. Automated visual tests run on a private Windows desktop and do not create extra windows or tray icons on the user desktop.

Both fans follow the highest selected valid temperature. The primary WMI sensor and NVIDIA driver reading are shown separately. Reading the RTX can keep it awake in Optimus mode.

| Mode | Default behavior |
| --- | --- |
| **Off / BIOS** | Restores the captured firmware profile; the fans remain available. |
| **Auto** | Zero additional boost through 50 °C; boost 10 at 60 °C, 20 at 70 °C, 30 at 80 °C, 50 at 85 °C and 100 at 90 °C. |
| **Turbo** | Aggressive curve. Game Shift maximum at 75 °C, released at 72 °C after the fall delay. |
| **Max** | Continuous native Game Shift maximum cooling. |

**Settings** edits temperature/boost points from **0 to 100**, the separate Turbo maximum threshold and hysteresis. Ramp-up, ramp-down and polling intervals are configurable. A user curve may finish below 100; its last value remains the ceiling above its last point.

Boost is an additional firmware request, not a direct percentage of RPM. A boost of 30 may result in a different measured speed depending on temperature, firmware and the fan. Aeris does not calculate RPM as baseline plus a fixed percentage. Positive boost uses the firmware manual-control path required by the Dell interface; **boost 0 restores the captured automatic BIOS profile** and never means turn the fans off.

The selected mode changes only through an explicit mode choice. Baseline cooling, a protection fallback and external Game Shift are separate runtime states. External G/F9 maximum cooling can temporarily override the curve while the selected mode remains highlighted; releasing it resumes the curve. Protection pauses boost and displays a persistent warning without replacing the mode with Off. Select that mode again to retry after resolving the fault.

Factory curves from older releases migrate to the new zero-boost defaults. Customized points are preserved. `FirmwareBelow` in legacy JSON is retained for compatibility but no longer controls handoff; the zero-boost portion of the curve does.

![Curve editor](docs/images/curves.png)

Independent recovery attempts to restore the previous profile after a crash or expired heartbeat. The last explicitly selected fan mode is restored at startup and stays selected throughout baseline cooling, Game Shift and protection fallback. The default on a fresh installation is **Off / BIOS**. Suspension restores BIOS control temporarily and resumes the selected mode after wake.

With the optional **Aeris Thermal Control** Windows service installed, cooling starts before sign-in and continues when the interface exits. The interface sends settings to the service; only one Aeris controller owns the fans. Without the service, exiting Aeris restores the original profile.

## Appearance

The title-bar theme icon cycles **System → Light → Dark** with a single click. System is the default and follows the Windows app theme, including changes while Aeris is running. The theme and RTX detection preference are saved.

![Light theme](docs/images/thermal-light.png)

## Displays

Monitor controls are hidden and inactive in 1.6.1. Opening Aeris does not discover displays, send brightness commands or create dimming overlays. The experimental display implementation remains in the source for future work.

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

1. Download [Aeris-Setup-1.6.1-x64.exe](https://github.com/raffsshp/aeris/releases/download/v1.6.1/Aeris-Setup-1.6.1-x64.exe) and [SHA256SUMS.txt](https://github.com/raffsshp/aeris/releases/download/v1.6.1/SHA256SUMS.txt).
2. Run setup from your own administrator account. The .NET runtime is included.
3. Keep **Start fan control before sign-in** enabled to install the automatic Windows service. Choose whether to open the tray interface after sign-in and create a desktop shortcut.
4. Open Aeris and select a fan mode. Closing the window keeps it in the tray; with the service installed, **Exit** closes the interface while cooling continues. Choose **Off / BIOS** to stop custom fan control.

Upgrades request a graceful shutdown of the previous instance. Startup uses an elevated interactive task. User settings are stored in `%LOCALAPPDATA%\Aeris`; the administrator-only shared thermal configuration is in `%PROGRAMDATA%\Aeris\service.json`. Uninstall restores the thermal profile and removes the service, program and startup task while retaining settings.

The service runs as LocalSystem in session zero with automatic startup and a Windows Management Instrumentation dependency. It waits for the Dell interface to become available. It cannot apply fan settings before Windows and the required hardware interface load. A complete power-on test still requires restarting the computer.

The executable and installer are not Authenticode-signed. A signed Git commit is separate from Windows publisher signing. Aeris installs no custom BIOS or kernel driver and sends no network telemetry.

## Requirements and validation

Windows 11 x64 build 22000+, Dell G15 5525, administrator access, the Alienware WMI thermal interface, AW-ELC `187C:0550` for lighting, and NVML for optional NVIDIA temperatures.

Version 1.6.1 passed **165 application checks**. The isolated installer verified **256 payload files**, passed **86 installed core checks** and uninstalled successfully while preserving the existing Start menu shortcut.

The 1.6.1 local upgrade preserved Turbo and verified one interface after two duplicate launch attempts. Under Minecraft load, 30 consecutive read-only samples showed 88–91 °C on the primary sensor, 56 °C on the GPU, profile 171/Game Shift, and roughly 5,000 RPM on both fans without control errors. A separate native capture observed a 5,700 RPM peak followed by about 5,000 RPM; a diagnostic-client timeout ended that capture after approximately 107 seconds and the previous Turbo setting was restored. A complete reboot and long-duration thermal testing remain separate checks.

Validated with BIOS 1.28.0 and RTX 3060 Laptop GPU. Native Game Shift was confirmed in approximately 280–320 ms with peaks around 5,900/5,800 RPM; RPM readings appeared after approximately 2.5 seconds. This is not long-duration noise/temperature calibration or support for other models.

See [engineering notes](docs/INVESTIGATION.md). Tests use simulated hardware unless explicitly marked otherwise. Hardware-changing diagnostics are opt-in. Generated binaries, local diagnostics, downloaded tools and credentials are excluded from source control. The installer and checksums are GitHub release assets.

References: [AlienFX Tools](https://github.com/T-Troll/alienfx-tools), [Windows monitor configuration](https://learn.microsoft.com/en-us/windows/win32/monitor/monitor-configuration), [G5 compatibility report](https://github.com/emoacht/Monitorian/issues/707).
