# Engineering notes

## Validated system

Hardware checks used a Dell G15 5525, BIOS 1.28.0, integrated Radeon graphics and NVIDIA GeForce RTX 3060 Laptop GPU. AWCC 6.14.20.0 was installed. This does not establish support for other models.

The hardware layer checks the model before using `root\wmi:AWCCWmiMethodFunction`. Fans 50/51 and automatic profiles including 160 and Game Shift 171 were enumerated. Both fans reported a 5,000 RPM metadata maximum, while Game Shift produced higher measured RPM.

## Temperature validity

- WMI sensor 1 is displayed as the primary sensor; its exact component identity is not conclusively established.
- Sensor 6 repeatedly returned 2 °C while NVIDIA reported around 44–45 °C. Sensor 6 is excluded from curve control.
- A suspended GPU might explain the low reading, but that hypothesis is unconfirmed.
- NVML queries can keep the dedicated GPU awake in Optimus mode.
- Missing, stale, future-dated and implausible readings are rejected. Auto/Turbo sensor failures return control to firmware. Max can maintain full cooling without temperature data.
- The same demand is applied to both fans; their RPM can differ.

## Thermal control

Auto is a moderate editable curve. Turbo adds an aggressive curve, a native maximum threshold, hysteresis and delayed descent. Max maintains native Game Shift. G/F9 is not remapped.

The profile-171 / GameShiftStatus path was verified on this notebook. The controller captures the original profile and boosts and arms independent recovery before writing. Manual transitions preload positive demand. Recovery stays armed until restoration is confirmed. An independent process handles parent termination or an expired heartbeat and attempts firmware restoration.

The firmware reported temporary zero RPM during native transitions. A bounded four-second transition grace precedes the normal stopped-fan check. A continuously missing fan still returns control to firmware.

Native tests confirmed Game Shift in approximately 280–320 ms, recorded peaks of 5,900/5,800 RPM, exited to Auto and restored profile 160 and original boosts. At 500 ms polling intervals, RPM readings appeared after about 2.5 seconds. Sustained-load temperatures, noise and exact demand/RPM mapping are not calibrated.

## Keyboard

The four-zone keyboard uses AW-ELC `187C:0550`, usage page FF00, 34-byte reports, firmware 1.1.12 and platform 0E06. Installed Dell metadata confirmed zone IDs 0–3: left, center-left, center-right and right.

Temporary scenes define zone series, color actions and playback. Persistent-scene saves, controller reset and flash commands are prohibited. Request echoes are distinguished from execution acknowledgments where the firmware provides them.

Physical keyboard/touchpad activity may be required before lighting responds. Pending settings can be retried after activity; immediate waking of the firmware gate is not guaranteed. Independent BIOS AC/battery timers can turn lighting off before the chosen application timeout.

Raw Input monitoring counts keyboard activity, relevant touchpad movement/buttons and digitizer contact counts. Empty periodic reports and external mouse motion do not reset the idle clock. Key codes and typed text are neither read nor stored.

AWCC can overwrite the same controller. Dell TechHub also hosts unrelated updates and diagnostics and is not stopped by Aeris. Keep vendor functionality available until shortcuts and lighting have been verified.

## Displays

The AUO internal panel uses typed WMI brightness parameters. External hardware brightness runs in a bounded child process to keep thermal monitoring responsive if a monitor fails to respond.

Odyssey G5 SAM7489 restarted and displayed its logo after hardware brightness commands. Similar reports exist in Monitorian and ddcutil. Aeris blocks DDC/CI reads and writes for that family, including the direct diagnostic path.

The G5 alternative is an image-only overlay restricted to the identified display. It ignores clicks, never activates, is removed on exit and is resettable from the tray. Layout changes are rechecked to avoid dimming the wrong monitor. Exclusive fullscreen applications and the secure desktop may bypass it. Acer KG273 keeps hardware brightness control.

## References

- [AlienFX thermal mapping](https://github.com/T-Troll/alienfx-tools/blob/master/alienfan-tools/alienfan-SDK_v2/alienfan-controls.h)
- [AlienFX SDK](https://github.com/T-Troll/alienfx-tools/blob/master/alienfan-tools/alienfan-SDK_v2/alienfan-SDK.cpp)
- [Microsoft WMI brightness methods](https://learn.microsoft.com/en-us/windows/win32/wmicoreprov/wmimonitorbrightnessmethods)
- [Monitorian G5 restart report](https://github.com/emoacht/Monitorian/issues/707)
- [ddcutil G5 restart report](https://github.com/rockowitz/ddcutil/issues/466)

Local reports and third-party investigation downloads are excluded from the repository and installer.

## 1.5.0 service and interface changes

Fan mode, theme and RTX preference are persisted. Temporary thermal fallback does not overwrite the user's desired mode. The UI no longer instantiates a display panel; display discovery, brightness writes and software overlays are inactive in normal application use.

AerisThermal is an optional automatic LocalSystem Windows service depending on Winmgmt. It owns a global thermal mutex, shared validated configuration, protected local IPC, the existing thermal controller and independent recovery. It waits for hardware readiness, latches BIOS fallback after a runtime control failure, and restores on service stop, shutdown and suspend. Resume reapplies the saved mode. The elevated interface becomes a client when the service is installed and does not silently take direct hardware ownership if the service is offline.

A candidate was installed successfully as Automatic/LocalSystem and observed running in session zero. A non-elevated IPC connection was denied as expected. The elevated live hardware/IPC/restart test was cancelled at the UAC prompt and was not completed. A full boot before sign-in has not been tested; verify it after a manual restart. Simulated controller, persistence, sleep/resume, theme and layout tests are separate from that remaining hardware validation.

## 1.6.0 boost and persistent selection

The firmware interface accepts fan boost values independently of measured RPM. AlienFX documents boost above the BIOS level and requires manual power mode for writes. Dell also documents differences between requested offset and displayed speed, but that article lists newer models and is not a G15 5525 calibration. No linear boost-to-RPM conversion is claimed here.

Zero curve output restores the captured automatic profile rather than writing manual zero. The selected mode stays Auto/Turbo while BIOS baseline cooling is active. Positive output arms recovery, preloads boost and enters manual profile 0. The final curve value is retained above its final temperature; a final boost of 100 is no longer required. Native Game Shift remains the Max path and the separate Turbo maximum action.

Mode selection is independent of baseline, external Game Shift and protection state. Faults preserve the mode and latch a warning until explicit retry. External Game Shift retains priority temporarily and returns to the selected curve when released. Settings and response writes now capture all WPF values on the UI thread before invoking the service transport. Mode clicks wait for the I/O lock instead of being discarded during polling.

Sources: [AlienFX CLI](https://github.com/T-Troll/alien-tools/blob/master/Doc/alienfan-cli.md?plain=1), [AlienFX fan GUI](https://github.com/T-Troll/alien-tools/blob/master/Doc/alienfan-gui.md?plain=1), [Dell offset explanation](https://www.dell.com/support/kbdoc/en-ms/000221917/fan-speed-offset-configuration-on-performance-page-in-alienware-command-center).

Validation: 160 application checks passed, including six simulated service-backed UI checks. The isolated installer verified 256 files, passed 81 installed core checks and uninstalled while preserving the Start menu shortcut. The 1.6.0 production upgrade is awaiting Windows UAC approval; a complete reboot test remains pending.

## Post-release deployment verification — 2026-12-03

The pending local 1.6.0 deployment completed at 14:37 BRT. The installed product reports 1.6.0; AerisThermal is Running/Automatic as LocalSystem in session zero. The saved Turbo mode (3) was preserved before/after the upgrade and across five read-only service samples. The samples reported active boost 34 without errors. The tray task was enabled with PT0S delay and the tray process was running. This verifies the local upgrade and read-only service state, not a complete reboot, maximum-speed service probe or long-duration thermal calibration.

## Gaming fallback and duplicate-interface investigation — 1.6.1

The service log recorded `Access to the path is denied` at 15:46:36 while its recovery journal was marked restored at the same time. SYSTEM and administrators had FullControl, so there was no persistent ACL denial. Holding a legacy read handle reproduced the exact exception from the old File.Move overwrite operation. Even a delete-sharing reader blocked that move; Windows File.Replace succeeded with a compatible reader.

State persistence now uses coherent shared-read snapshots, File.Replace for existing destinations, unique temporary files, serialized in-process access and bounded retries for Windows sharing/replace conflicts. Regression checks hold readers open, release temporary locks, retain persistent locks and stress four readers with four writers. Genuine persistent storage failures still pause boost; independent recovery and its timeout remain enabled. Thermal faults now log their full exception and the associated temperature/profile/fan snapshot.

Visual tests previously used a separate demo namespace and could appear alongside the live interface with the same brand icon. They now launch on a private Windows desktop using CreateProcess startup desktop selection. Production uses a machine-wide UI mutex and activation events, while retaining the prior per-user signals for older versions. Normal shortcuts activate the existing interface; service and recovery processes retain their separate roles.

The reported 5900-to-5000 RPM behavior must be assessed using sustained samples of profile 171, native state and measured RPM. The firmware's nominal MaxRpm value (5000) is not evidence that software imposed a cap, and a transition peak is not evidence of a sustainable fixed RPM. A two-minute service probe records that behavior without introducing another fan controller or changing firmware limits.

## 1.6.1 installed gaming measurements

The upgrade completed on 2026-12-03 at 16:30 BRT. The automatic LocalSystem service ran in session zero, retained configured Turbo, and the tray task remained enabled without delay. Two additional tray launches exited successfully; the elevated process inventory contained exactly one production interface.

The native probe recorded 103 snapshots through 106.6 seconds. The initial snapshot preceded firmware entry; all subsequent 102 snapshots reported profile 171 and native maximum. Both fans peaked at 5700 RPM. From 15 seconds onward fan 50 stayed at 5000 RPM and fan 51 stayed between 4900 and 5100 RPM. No snapshot reported a control fault. The primary sensor ranged from 45 to 74 C in this phase. A diagnostics-client timeout ended the probe early; restoration of the prior Turbo configuration succeeded. This was a client/query timeout, not a recorded native-control or recovery-journal failure.

After restoring Turbo, a separate 30-sample read-only capture ran from 16:35:46 to 16:36:18 BRT while the game was loaded. Every sample retained mode 3/Turbo and profile 171/Game Shift, with no missed queries or control errors. The primary sensor ranged from 88 to 91 C, the GPU was 56 C, and both fans were approximately 5000 RPM. The earlier 92–98 C readings were not reproduced in these samples.

These observations distinguish the native RPM settling from the earlier access-denied fallback: the native profile stayed engaged during RPM settling, while the old storage error explicitly restored profile 160. The data are consistent with native firmware regulation and do not establish that 5700–5900 RPM is a sustainable fixed target. No firmware limits or BIOS settings were changed. Validation totals: 165 application checks; 256 installed payload hashes and 86 installed core checks; successful isolated uninstall.

## Persistent recovery and diagnostic preview — 1.8.0

On 2026-12-08 the user reported that reselecting the same mode immediately restored control after an unexplained fallback. The installed 1.7.0 state captured after that retry showed Turbo, active manual boost 38, valid 62 C firmware / 44 C GPU readings and no current fault. The initiating hardware/firmware fault was not captured in that state. Code review confirmed that any controller fault or independent-watchdog restoration latched protection until an explicit selection; later healthy telemetry alone could not recover it.

The service and standalone controller now preserve selection and schedule recovery after three fresh samples spanning at least one second. Retry waits increase through 2/5/15/30/60 seconds. A prior fan-response fault requires both fans to report rotation. Restoration failures must clear before another positive boost. Connection refresh reopens WMI/NVML while retaining the original inventory fingerprint. Explicit Off cancels boost recovery; external Game Shift is still an override. A last-good configuration copy protects startup loading without requiring a new mode click.

The existing independent BIOS-restoration watchdog remains separate. A new supervisor follows actual service-worker progress using named events and a monotonic deadline. After 55 seconds without progress it may terminate the service only after matching the SCM process ID, creation time, executable path and session zero. Windows recovery then performs the configured restart. Intentional stop and suspend suppress this action. Tests exercise virtual deadlines and fault recovery; the production service was not deliberately hung or terminated to manufacture a test result.

Optional HWiNFO shared-memory CPU Tctl/Tdie / Package, NVIDIA GPU hot spot and memory junction are read-only. The source's original labels determine sensor identity; a GPU model suffix is normalized and ambiguous GPU groups are rejected. Poll age is validated; unavailable fields remain null. Curves include valid auxiliary temperatures. Diagnostic data comes from NVML read APIs, not power-limit writes. History is service-owned, five minutes / 300 points, and recorded peaks retain source identity. A separate bounded asynchronous writer retains current and previous JSONL logs around 4 MiB each, so diagnostic storage errors cannot latch cooling protection.

The Dec 3 read-only Minecraft capture contained 120 samples, all firmware profile 171, with no control errors. Observed CPU Tctl/Tdie peaked at 96.25 C, GPU core at 71 C and reported GPU power at 132.035 W. Requested power limit was unsupported while effective limits varied. Software power-cap flags were observed; this did not reproduce a persistent 45 W lock or establish its cause. A separate shared-memory read identified GPU hot spot. No VRAM-junction sensor was exposed by that device's shared-memory set.

Validation: 207 application checks; isolated installer verified 258 payload files and 118 installed core checks, then uninstalled while preserving production startup and shortcut state. The package includes the MIT license for Hwinfo.SharedMemory.Net 4.0.0. Setup and runtime warn about configured/running AWCCService and OCControlService without automatically changing Dell services. Long-duration production recovery, deliberate service-hang restart and a complete reboot remain manual validation.
