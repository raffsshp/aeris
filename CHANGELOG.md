# Changelog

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
