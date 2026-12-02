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

Outputs for 1.4.1:

- `dist/Aeris-1.4.1/`: self-contained application.
- `dist/Aeris-Setup-1.4.1-x64.exe`: installer.
- `dist/SHA256SUMS.txt`: installer checksum.

Use `-SkipTests` only when packaging an already-validated build. Interactive UI tests require an available Windows desktop.

Application-only build:

```powershell
dotnet publish src/Aeris/Aeris.csproj -c Release -r win-x64 --self-contained true -o dist/Aeris-1.4.1
```

`./scripts/Start-Aeris.ps1` launches the current release and gracefully replaces an older instance.

## Application tests

```powershell
./tests/Test-Aeris.ps1 -ExecutablePath ./dist/Aeris-1.4.1/Aeris.exe
```

This runs domain tests, WPF UI tests, independent recovery and tray/single-instance/shutdown checks using simulated hardware and a separate demo instance namespace. It does not change live cooling or lighting.

Core tests on a Windows build agent:

```powershell
$process = Start-Process ./dist/Aeris-1.4.1/Aeris.exe -ArgumentList '--self-test diagnostics/core.json' -Wait -PassThru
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

This compiles an isolated verification variant from the same installer source and payload. It uses a separate application ID and test directory, skips production shortcuts/startup actions, checks all installed file hashes, runs the installed core tests and uninstalls the fixture. The existing Start menu shortcut is fingerprinted before and after. Windows elevation may be requested for setup and uninstall.
