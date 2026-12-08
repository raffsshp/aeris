#ifndef AppVersion
#define AppVersion "1.8.0"
#endif
[Setup]
#ifdef InstallerVerification
AppId={{266CB0C0-029E-4A05-90E2-2B408A70B911}
AppName=Aeris Installer Verification
DefaultGroupName=Aeris Installer Verification
CreateUninstallRegKey=no
OutputDir=..\.tools\installer-verification
OutputBaseFilename=Aeris-Verify-{#AppVersion}-x64
#else
AppId={{CE3E0250-A378-4D9C-9E91-B2C02C8D112A}
AppName=Aeris
DefaultGroupName=Aeris
OutputDir=..\dist
OutputBaseFilename=Aeris-Setup-{#AppVersion}-x64
#endif
AppVersion={#AppVersion}
AppPublisher=Aeris · Personal Tools
AppComments=Thermal calibration and lighting control for compatible Dell G15 systems
DefaultDirName={autopf}\Aeris
DisableProgramGroupPage=yes
SetupIconFile=..\src\Aeris\Assets\aeris.ico
WizardImageFile=..\src\Aeris\Assets\installer-banner.bmp
WizardSmallImageFile=..\src\Aeris\Assets\aeris.png
UninstallDisplayIcon={app}\Aeris.exe
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22000
#ifdef InstallerVerification
PrivilegesRequired=lowest
#else
PrivilegesRequired=admin
#endif
WizardStyle=modern dark includetitlebar hidebevels
WizardBackColor=#0C1216
WizardSizePercent=110
Compression=lzma2
SolidCompression=yes
CloseApplications=yes
RestartApplications=no
SetupLogging=yes
VersionInfoDescription=Aeris Installer
VersionInfoProductName=Aeris
InfoBeforeFile=Install-notes.txt

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "startup"; Description: "Start Aeris in the system tray when signing in to Windows"; Flags: checkedonce
Name: "bootcontrol"; Description: "Start fan control before sign-in (Windows service)"; Flags: checkedonce
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked

[Files]
Source: "..\dist\Aeris-{#AppVersion}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
#ifndef InstallerVerification
Name: "{group}\Aeris"; Filename: "{app}\Aeris.exe"
Name: "{autodesktop}\Aeris"; Filename: "{app}\Aeris.exe"; Tasks: desktopicon
#endif

[Run]
#ifndef InstallerVerification

Filename: "{app}\Aeris.exe"; Parameters: "--startup-enable"; Tasks: startup; Flags: runhidden waituntilterminated
Filename: "{app}\Aeris.exe"; Parameters: "--startup-disable"; Check: not WizardIsTaskSelected('startup'); Flags: runhidden waituntilterminated
#endif
Filename: "{app}\Aeris.exe"; Parameters: "--replace-running"; Description: "Launch Aeris"; Flags: nowait postinstall skipifsilent

#ifndef InstallerVerification
[UninstallRun]
Filename: "{app}\Aeris.exe"; Parameters: "--startup-disable"; Flags: runhidden waituntilterminated; RunOnceId: "DisableStartup"
Filename: "{app}\Aeris.exe"; Parameters: "--quit-wait"; Flags: runhidden waituntilterminated; RunOnceId: "StopAeris"
Filename: "{app}\Aeris.exe"; Parameters: "--service-remove"; Flags: runhidden waituntilterminated; RunOnceId: "RemoveService"
#endif

[Code]
var ConflictPage: TOutputMsgWizardPage;
    ConflictingServices: String;

procedure InitializeWizard;
var StartValue: Cardinal; ServiceName: String; Index: Integer;
begin
  ConflictingServices := '';
#ifndef InstallerVerification
  for Index := 0 to 1 do begin
    if Index = 0 then ServiceName := 'AWCCService' else ServiceName := 'OCControlService';
    if RegQueryDWordValue(HKLM, 'SYSTEM\CurrentControlSet\Services\' + ServiceName, 'Start', StartValue) then
      if StartValue <> 4 then ConflictingServices := ConflictingServices + ServiceName + #13#10;
  end;
#endif
  ConflictPage := CreateOutputMsgPage(wpInfoBefore, 'Avoid competing thermal controllers',
    'Configured Alienware application services were detected.',
    ConflictingServices + #13#10 + 'Before using custom fan boost, stop these services and disable their automatic startup, or uninstall the competing Alienware Command Center / OC Controls application.' + #13#10#13#10 +
    'Setup does not change Dell services automatically. Keep the firmware/WMI drivers required by your notebook. Aeris also checks for running or automatic AWCC/OC Controls services and displays a warning in Diagnostics.' + #13#10#13#10 +
    'This identifies a potential conflict; it does not prove the cause of a GPU power limit.');
  if ConflictingServices <> '' then Log('Potential thermal-controller conflicts: ' + ConflictingServices);
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := (PageID = ConflictPage.ID) and (ConflictingServices = '');
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var ResultCode: Integer;
begin
  Result := '';
#ifndef InstallerVerification
  if RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\AerisThermal') then begin
    if not Exec(ExpandConstant('{app}\Aeris.exe'), '--service-stop', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
      Result := 'Could not stop the Aeris fan service. Restart Windows and try again.'
    else if ResultCode <> 0 then
      Result := 'The fan service is still stopping. Wait and try again.';
    if Result <> '' then Exit;
  end;
  if FileExists(ExpandConstant('{app}\Aeris.exe')) then begin
    if not Exec(ExpandConstant('{app}\Aeris.exe'), '--quit-wait', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
      Result := 'Could not close Aeris. Exit from its system tray icon and try again.'
    else if ResultCode <> 0 then
      Result := 'Aeris is still stopping fan control. Wait and try again.';
  end;
#endif
end;

#ifndef InstallerVerification
procedure CurStepChanged(CurStep: TSetupStep);
var ResultCode: Integer; ServiceArguments: String;
begin
  if CurStep = ssPostInstall then begin
    if WizardIsTaskSelected('bootcontrol') then ServiceArguments := '--service-install'
    else ServiceArguments := '--service-remove';
    if not Exec(ExpandConstant('{app}\Aeris.exe'), ServiceArguments, '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
      RaiseException('Could not configure the Aeris fan service.')
    else if ResultCode <> 0 then
      RaiseException('Fan service configuration failed. See the Aeris log and run setup again.');
  end;
end;
#endif
