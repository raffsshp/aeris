# Changelog

## 1.8.0 preview — 2026-12-08

- Replaced service and standalone permanent fault latching with automatic recovery of the saved selection after fresh, stable sensor and fan checks. Retries back off through 2/5/15/30/60 seconds; stopped-fan and pending-restoration protection remain active. Explicit Off cancels boost recovery.
- Reopened the WMI/NVML connection during recovery without changing the hardware calibration fingerprint.
- Added an independent service-progress supervisor. A verified hung Aeris service can be terminated after 55 seconds without progress so Windows recovery restarts it. Intentional stop and suspend are excluded; the independent BIOS-restoration watchdog remains active.
- Added an atomic last-good thermal configuration copy for startup persistence.
- Added a five-minute, service-owned history with separate CPU, GPU, firmware and mean fan RPM lines, observed peak temperatures, timestamps and Reset peaks.
- Added optional read-only HWiNFO shared-memory CPU package/Tctl, GPU hot spot and memory-junction readings. Valid auxiliary temperatures participate in curve control; unavailable sensors are explicitly labeled.
- Added NVML GPU wattage, requested/effective limits, utilization, clocks, P-state and limitation flags, plus JSON export and bounded asynchronous diagnostic recording.
- Added AWCCService/OCControlService conflict warnings in setup and Diagnostics without changing Dell services automatically.
- Expanded simulated recovery, sensor mapping, persistence, graph, diagnostic failure and UI checks. Physical long-duration hang/restart testing remains separate from simulated watchdog deadline tests.

## 1.7.0 preview — 2026-12-03

- Added a Calibration tab with CPU, GPU, BIOS, thermal protocol, fan and sensor discovery independent of the hardcoded 5525 fan IDs.
- Added opt-in AC-only calibration: BIOS baseline, boost 10–100 in increments of 10 and optional native Game Shift, with separate peak and sustained RPM per fan.
- Added temperature limits, cancellation, independent recovery, restoration confirmation, interference detection and a bounded test duration.
- Saved complete reports against a machine/BIOS/topology fingerprint; experimental Dell G15 variants require a matching calibration before normal custom boost. Unsupported protocols remain read only.
- Preserved the selected mode across calibration and retained prior calibration on incomplete or failed runs. Curves remain temperature-to-boost settings.
- Added report copying, saved report display, dynamic fan labels and highest valid linked firmware temperature selection.
- Made service telemetry requests use the latest immutable snapshot without waiting for a hardware operation.
- Added ten calibration regression tests and UI/service integration coverage. Other G15 models and physical calibration sweeps remain experimental.

## 1.6.1 — 2026-12-03

- Fixed Windows file-sharing collisions between recovery-journal readers and atomic heartbeat updates that could pause fan boost during gaming.
- Added unique temporary files, reader sharing compatible with atomic replacement, serialized in-process access and bounded retries for transient locks. Persistent failures still trigger protection.
- Added concurrent storage regression tests and full exception/snapshot logging for thermal faults.
- Enforced a machine-wide UI instance guard with legacy activation compatibility; normal shortcuts activate the existing interface.
- Isolated automated visual tests on a private Windows desktop to avoid extra windows or tray icons during normal use.
- Added an opt-in two-minute native Game Shift probe that records RPM, temperatures and profile, then restores the prior mode.


## 1.6.0 — 2026-12-03

- Made the selected fan mode independent of actual firmware state: baseline, protection and external Game Shift no longer silently select another mode.
- Changed curves to firmware boost 0–100, with zero restoring the captured automatic profile after the fall delay. Curves may end below 100.
- Added Auto defaults with zero boost at 30/40/50 °C and boost 30 at 80 °C. Older factory defaults migrate; customized points are preserved.
- Kept native Game Shift maximum for Max and the separate Turbo threshold.
- Made protection warnings persist until explicit retry while retaining the selected mode.
- Fixed UI-thread access when applying curves and response settings through the service, and queued mode clicks instead of silently dropping busy requests.
- Removed the artificial tray startup delay; the automatic fan service and sign-in tray remain separate.
- Added regression tests for zero boost, protection, external overrides, migration and the service-backed interface.


## 1.5.0 preview — 2026-12-02

- Fixed the Auto layout to fit all fan modes without scrollbars at the minimum supported window size.
- Persisted the last selected fan mode and RTX detection setting. Temporary BIOS fallback preserves the preference.
- Added System (default), Light and Dark themes with a single-click cycling icon.
- Renamed Configure curves to Settings.
- Hid and disabled the monitor interface and tray dimming action.
- Added an optional automatic Windows fan service for control before sign-in and after the interface exits, with protected IPC, shared thermal settings, independent recovery, sleep/resume handling and graceful installer upgrades/removal.


Validation limit: the candidate service was installed as Automatic/LocalSystem and observed in session zero. Non-elevated IPC was denied. The elevated live service test was cancelled at UAC, and a complete reboot has not been tested.

## 1.4.1 — 2026-12-02

- English-only interface, color picker, installer, documentation and diagnostic messages.
- Windows 11 x64 installer with a bundled .NET runtime, graceful upgrades, optional startup task and desktop shortcut.
- Installer checksum manifest and reproducible build instructions.

Included features: Off / BIOS, Auto, Turbo and native Game Shift Max; editable fan curves and response delays; independent thermal recovery; internal/external display brightness; G5 software dimming; four-zone keyboard RGB/HEX, Apply/On/Off and idle timeouts.

Known limitations: validated G15 5525 hardware only; keyboard firmware activation and BIOS timers remain independent; G5 dimming changes image rather than backlight and may be bypassed in exclusive fullscreen; executable and installer are not Authenticode-signed; immediate demand does not imply instantaneous motor acceleration.

## 1.4.0 — 2026-12-02

Added four fan modes, editable curves, native Game Shift transitions and bounded RPM-counter grace. Native fan speed and profile restoration were verified on the development notebook.

## 1.3.2 — 2026-12-02

Blocked unsafe Odyssey G5 DDC/CI control and added per-display software dimming with a tray reset action.

## 1.3.1 — 2026-12-01

Unified keyboard commands and corrected idle tracking to exclude external mouse motion and empty touchpad reports.
