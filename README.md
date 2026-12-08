# Aeris

**Your system. Cooler.**

A lightweight Windows 11 utility for fan control and four-zone keyboard lighting on the **Dell G15 5525**. Built with C#/.NET 10, WPF and a system tray interface. The application, installer, documentation and diagnostics are in English.

**Latest release: 1.6.1 · Windows 11 x64**

[**Download the Windows installer**](https://github.com/raffsshp/aeris/releases/download/v1.6.1/Aeris-Setup-1.6.1-x64.exe) · [SHA-256 checksum](https://github.com/raffsshp/aeris/releases/download/v1.6.1/SHA256SUMS.txt) · [GitHub release](https://github.com/raffsshp/aeris/releases/tag/v1.6.1) · [Build instructions](docs/BUILD.md)

The installer includes the .NET runtime, an optional automatic fan service and the sign-in tray interface. See [what changed in 1.6.1](CHANGELOG.md#161--2026-12-03).

**Persistence and diagnostics preview: 1.8.0** — [Download preview installer](https://github.com/raffsshp/aeris/releases/download/v1.8.0/Aeris-Setup-1.8.0-x64.exe) · [Preview release and checksum](https://github.com/raffsshp/aeris/releases/tag/v1.8.0). Adds automatic fan recovery, a service-progress watchdog, persistent thermal history and GPU diagnostics alongside calibration. Other G15 models remain experimental; this is not universal PC fan control. Version 1.6.1 remains the stable release.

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

The selected mode changes only through an explicit mode choice. Baseline cooling, a protection fallback and external Game Shift are separate runtime states. External G/F9 maximum cooling can temporarily override the curve while the selected mode remains highlighted; releasing it resumes the curve. Protection pauses boost without replacing the selection with Off. In the 1.8.0 preview, fresh stable telemetry and fan checks automatically retry the saved mode with a bounded 2/5/15/30/60-second backoff. A fan-response fault waits for observed rotation, and a failed baseline restoration must complete before positive boost resumes. Explicit Off cancels recovery. Older stable versions require an explicit mode retry.

Factory curves from older releases migrate to the new zero-boost defaults. Customized points are preserved. `FirmwareBelow` in legacy JSON is retained for compatibility but no longer controls handoff; the zero-boost portion of the curve does.

![Curve editor](docs/images/curves.png)

Independent recovery attempts to restore the previous profile after a crash or expired heartbeat. The last explicitly selected fan mode is restored at startup and stays selected throughout baseline cooling, Game Shift and protection fallback. The default on a fresh installation is **Off / BIOS**. Suspension restores BIOS control temporarily and resumes the selected mode after wake.

With the optional **Aeris Thermal Control** Windows service installed, cooling starts before sign-in and continues when the interface exits. The interface sends settings to the service; only one Aeris controller owns the fans. Without the service, exiting Aeris restores the original profile.

## Persistent control and diagnostics preview

The automatic service keeps controlling fans independently of the tray. An independent recovery process restores the captured BIOS profile if its controller stops responding. A separate supervisor monitors actual service-worker progress: after 55 seconds without progress it may terminate only the verified Aeris service process, allowing the configured Windows recovery actions to restart it with saved settings. Suspend and intentional shutdown do not trigger a restart. A last-good `service.backup.json` protects selection after a damaged primary configuration. Persistent hardware failures remain protected; a watchdog cannot repair a failed fan or driver.

The thermal graph retains **five minutes of real observations** in the service and restores recent cached history when it restarts. Closing/reopening the interface does not reset it. CPU, GPU, firmware and average fan RPM use separate labeled lines; temperatures use 0–125 °C and RPM uses 0–7,000. Missing readings create gaps. CPU/GPU peak readings include timestamps; **Diagnostics → Reset peaks** starts a new maximum window without deleting the graph. A fresh installation accumulates observations rather than inventing earlier data.

Optional CPU Tctl/Tdie or Package, GPU hot spot and memory-junction readings come from an already-running HWiNFO instance with **Shared Memory Support** enabled. HWiNFO must remain open and its sharing feature may expire depending on its license. Aeris does not install HWiNFO or a sensor driver. Unavailable CPU data falls back to an explicitly labeled firmware reading; GPU memory availability depends on the hardware. Valid auxiliary temperatures participate in the highest-temperature curve input. [HWiNFO licensing](https://www.hwinfo.com/licenses/), [MIT shared-memory reader](https://github.com/Seraksab/Hwinfo.SharedMemory.Net).

**Diagnostics** shows GPU wattage, requested/effective power limits, utilization, graphics/memory clocks, P-state and reported clock-limitation flags when NVML supports them. Unsupported values say **Unavailable**. A software power-cap flag alone is not proof of an abnormal 45 W lock or its cause. **Export diagnostics** saves a JSON report with current readings, history and controller state. The service records local `diagnostics.jsonl` plus one previous file, each bounded around 4 MiB, and `history.json` in `%PROGRAMDATA%\Aeris`. Recording is asynchronous and best effort; recording failures do not pause fan control. [NVML device queries](https://docs.nvidia.com/deploy/nvml-api/latest/api/group__nvmlDeviceQueries.html).

Setup warns when AWCCService or OCControlService is enabled/configured; Diagnostics checks running or automatic services. Stop and disable the competing application's service, or uninstall AWCC/OC Controls before using custom boost. Setup does not change Dell services automatically. Preserve the required firmware/WMI drivers. Other controllers can still conflict, and detection does not establish the cause of a GPU power limit.

![Thermal history preview with simulated readings](docs/images/thermal-history.png)

The 1.8.0 candidate passed **207 application checks**. Its isolated installer verified **258 payload files**, ran **118 installed core checks** and uninstalled without altering the existing startup task or Start menu shortcut. Automatic recovery and supervisor deadlines were tested with simulated faults and virtual time; deliberate termination of a hung production service and long-duration hardware testing remain separate validation.

## Hardware calibration preview

Open **Calibration** after installing the fan service. Aeris detects the model, BIOS, CPU, GPU, fan IDs, linked sensors and firmware profiles. Intel versus AMD and RTX 3050 versus RTX 3060 are discovered automatically; the thermal protocol determines compatibility. Discovery does not change cooling, and installation never starts calibration automatically.

1. Close games, connect AC power and let the notebook cool below 65 °C on the firmware sensor and 60 °C on the GPU. Turn off external Game Shift before starting.
2. Click **Start calibration**. Allow 3–6 minutes for the BIOS baseline, boost 10–100 in steps of 10, and native Game Shift when available. Boost 0 records automatic BIOS cooling; the fans are not commanded off.
3. Inspect each fan's sustained RPM and peak RPM separately. Unstable points are marked. **Copy report** exports the detected hardware and measurements as JSON.

Calibration stops on AC loss, unavailable firmware temperature, temperatures above 75 °C (firmware) or 72 °C (GPU), profile/boost interference, or its seven-minute limit. **Cancel calibration** restores the captured automatic profile. Restoration must be confirmed before the saved fan mode resumes; a failed restoration exposes **Retry restoration** and keeps independent recovery armed. Only a complete report with stable nonzero boost-100 measurements, plus stable Game Shift when supported, replaces a previous calibration.

The report is saved in `%PROGRAMDATA%\Aeris\calibration.json` and tied to the machine, BIOS and discovered fan topology. A changed fingerprint requires recalibration on experimental models. Unknown protocols receive no fan writes. The existing G15 5525 protocol remains available without mandatory recalibration. Idle calibration measures behavior at the observed temperatures; it does not guarantee the same RPM under gaming load or replace the temperature/boost curves. Aeris does not bypass firmware RPM limits, flash the BIOS or apply boost above 100.

The 1.7.0 preview passed simulated calibration and UI tests. Read-only discovery confirmed a G15 5525 / BIOS 1.28.0 with fan IDs 50 and 51 and native Game Shift support. Physical calibration sweeps and other G15 variants still require validation. Lighting compatibility remains limited to the existing AW-ELC controller.

![Calibration tab with simulated hardware](docs/images/calibration.png)

Validation: **182 application checks passed**. The isolated preview installer verified **256 payload files**, passed **96 installed core checks** and uninstalled successfully without changing the existing startup task or Start menu shortcut. The installed production version was left running.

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
