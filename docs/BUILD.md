# Building and testing Aeris

## Tools

- Windows 11 x64 and the .NET 10 SDK.
- Inno Setup 6.7 or newer for the installer.
- PowerShell 7 recommended. Legacy collector scripts also support Windows PowerShell 5.1.

## Build

From the repository root:

```powershell
./scripts/Build-Release.ps1 -CompilerPath 'C:\Program Files (x86)\Inno Setup 6\ISCC.exe'
```

The script reads the project version, regenerates branding, publishes a self-contained win-x64 application, copies runtime license notices, runs application tests, compiles the English installer and writes checksums.

Outputs for 1.8.0:

- `dist/Aeris-1.8.0/`: self-contained application.
- `dist/Aeris-Setup-1.8.0-x64.exe`: installer.
- `dist/SHA256SUMS.txt`: installer checksum.

Use `-SkipTests` only when packaging an already-validated build. Interactive UI tests require an available Windows desktop.

Application-only build:

```powershell
dotnet publish src/Aeris/Aeris.csproj -c Release -r win-x64 --self-contained true -o dist/Aeris-1.8.0
```

`./scripts/Start-Aeris.ps1` launches the current release and gracefully replaces an older instance.

## Application tests

```powershell
./tests/Test-Aeris.ps1 -ExecutablePath ./dist/Aeris-1.8.0/Aeris.exe
```

This runs domain tests, WPF UI tests, independent recovery and tray/single-instance/shutdown checks using simulated hardware and a separate demo instance namespace. It does not change live cooling or lighting.

Core tests on a Windows build agent:

```powershell
$process = Start-Process ./dist/Aeris-1.8.0/Aeris.exe -ArgumentList '--self-test diagnostics/core.json' -Wait -PassThru
if ($process.ExitCode -ne 0) { throw 'Core tests failed.' }
```

## Legacy collector tests

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -STA -File ./tests/Run-Tests.ps1
pwsh.exe -NoProfile -STA -File ./tests/Run-Tests.ps1
```

These exercise simulated WMI/NVIDIA responses, a real hidden child process and the original Windows Forms monitoring prototype.

## Diagnostics

Run read-only inventory and telemetry from an administrator PowerShell session:

```powershell
./scripts/Get-AlienwareCapabilities.ps1
./scripts/Get-AlienwareTelemetry.ps1
```

Reports go to the ignored `diagnostics/` directory. Explicit display software-dimming and native fan probes are also available. The fan hardware probe temporarily changes cooling, arms recovery and attempts to restore the original state; avoid concurrent active fan controllers.

Read-only discovery for the calibration preview:

```powershell
$process = Start-Process ./dist/Aeris-1.8.0/Aeris.exe -ArgumentList '--hardware-discovery diagnostics/device.json' -Verb RunAs -WindowStyle Hidden -Wait -PassThru
Get-Content ./diagnostics/device.json
```

Elevation is needed to enumerate the Dell thermal instance on the tested G15. Discovery sends no fan writes. Use the installed service and Calibration tab for the explicit physical sweep; do not run it during a game. Core calibration tests use virtual time and simulated dynamic fan IDs; UI tests cover preflight, service start/cancel and saved-mode preservation.

## Release checklist

1. Update the version, changelog and installation notes.
2. Build and pass the appropriate tests.
3. Inspect English UI, curve editor, color picker and setup assets.
4. Exclude generated binaries, diagnostics and credentials from the source commit.
5. Commit and tag the tested source.
6. Upload the installer and checksum manifest to a draft GitHub release, verify them, then publish.
## Installer verification

```powershell
./tests/Test-Installer.ps1 -CompilerPath 'C:\Program Files (x86)\Inno Setup 6\ISCC.exe'
```

This compiles an isolated verification variant from the same installer source and payload. It uses a separate application ID and test directory, skips production shortcuts/startup actions, checks all installed file hashes, runs the installed core tests and uninstalls the fixture. The existing Start menu shortcut is fingerprinted before and after. The fixture runs without elevation in its own workspace folder. Production setup still requires administrator access.

## Windows service validation

The installer registers `AerisThermal` as an automatic LocalSystem service depending on `Winmgmt`. The optional tray task remains a separate sign-in action. Service IPC and `%PROGRAMDATA%\Aeris` thermal settings are restricted to SYSTEM and administrators. The service accepts only typed read/configure requests; no shell commands or user paths are accepted over IPC.

From an elevated shell, with the installed service running and the main interface closed:

```powershell
& 'C:\Program Files\Aeris\Aeris.exe' --service-integration-test "$PWD\diagnostics\service-integration.json"
```

This opt-in hardware test temporarily selects Max, restarts the service to check persistence, opens/closes the tray interface to check ownership and restores the original shared preference in a finally block. It changes live cooling. Stop conflicting fan controllers first. A service restart checks session-zero operation, not the complete power-on sequence; verify pre-sign-in behavior after a manual reboot.

Service state can be collected without changing cooling:

```powershell
& 'C:\Program Files\Aeris\Aeris.exe' --service-state "$PWD\diagnostics\service-state.json"
```

Application tests also run a simulated service-backed window to exercise Settings, response controls, RTX selection and fallback highlighting across the asynchronous transport boundary. The normal hardware-free test suite does not connect to the installed fan service.

To record native Game Shift under a running game, from an elevated shell:

```powershell
& 'C:\Program Files\Aeris\Aeris.exe' --service-native-probe "$PWD\diagnostics\native-sustain.json"
```

This opt-in hardware probe temporarily selects Max for two minutes, records service state each second and restores the previous configuration. It stops if a control fault occurs. If the user changes configuration while sampling, the probe yields and does not overwrite that change. It does not start or stop the game or change firmware limits.

Visual/demo tests and previews are launched on a private Windows desktop. The normal desktop is never switched. This prevents diagnostic windows and tray icons from overlapping the production interface. The isolated UI integration test queries that private desktop to verify activation and shutdown rather than enumerating normal-desktop windows.
