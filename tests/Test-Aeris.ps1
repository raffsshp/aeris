[CmdletBinding()]
param([string]$ExecutablePath)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
if(-not $ExecutablePath){$project=[xml](Get-Content -LiteralPath (Join-Path $root 'src\Aeris\Aeris.csproj') -Raw);$ExecutablePath=Join-Path $root ('dist\Aeris-'+[string]$project.Project.PropertyGroup.Version+'\Aeris.exe')}
$exe=[IO.Path]::GetFullPath($ExecutablePath)
$outputDirectory=Join-Path $root 'diagnostics'
$null=New-Item -ItemType Directory -Path $outputDirectory -Force
function Run-AerisTest($Mode,$ReportName) {
    $path=Join-Path $outputDirectory $ReportName
    $start=New-Object Diagnostics.ProcessStartInfo
    $start.FileName=$exe;$start.Arguments="$Mode `"$path`"";$start.UseShellExecute=$false;$start.CreateNoWindow=$true
    $p=[Diagnostics.Process]::Start($start)
    try{if(-not $p.WaitForExit(30000)){$p.Kill($true);throw "Timeout in $Mode"};if($p.ExitCode -ne 0){throw "Failure in $Mode; see $path"}}
    finally{$p.Dispose()}
    $result=Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
    if($result.failed -ne 0){throw "Tests failed: $path"}
    Write-Output "$Mode : $($result.passed) tests passed"
}
Run-AerisTest '--self-test' 'aeris-core-tests.json'
Run-AerisTest '--ui-self-test' 'aeris-ui-tests.json'
Run-AerisTest '--startup-self-test' 'aeris-startup-tests.json'
Run-AerisTest '--service-ui-self-test' 'aeris-service-ui-tests.json'
$recoveryDirectory=Join-Path $env:LOCALAPPDATA 'Aeris'
$null=New-Item -ItemType Directory -Path $recoveryDirectory -Force
$journalPath=Join-Path $recoveryDirectory ('recovery-test-'+[guid]::NewGuid().ToString('N')+'.json')
[ordered]@{ParentId=2147483647;Original=@{Profile=160;Boosts=@{'50'=0;'51'=0}};Heartbeat=[DateTimeOffset]::Now.ToString('o');Restored=$false} | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $journalPath -Encoding utf8
$start=New-Object Diagnostics.ProcessStartInfo
$start.FileName=$exe;$start.Arguments="--watchdog-demo `"$journalPath`" 2147483647";$start.UseShellExecute=$false;$start.CreateNoWindow=$true
$p=[Diagnostics.Process]::Start($start)
try{if(-not $p.WaitForExit(10000)){$p.Kill($true);throw 'Simulated watchdog timed out'};if($p.ExitCode -ne 0){throw 'Simulated watchdog failed'}}finally{$p.Dispose()}
$restored=Get-Content -LiteralPath $journalPath -Raw | ConvertFrom-Json
if(-not $restored.Restored){throw 'Watchdog did not mark recovery complete'}
Write-Output 'Watchdog: independent process detected a missing parent and restored simulated hardware.'
$preview=Join-Path $outputDirectory 'aeris-preview.png'
$p=Start-Process -FilePath $exe -ArgumentList @('--preview',('"'+$preview+'"')) -WindowStyle Hidden -Wait -PassThru
if($p.ExitCode -ne 0 -or -not(Test-Path -LiteralPath $preview)){throw 'Could not render the preview'}
Write-Output "Preview: $preview"
$start=New-Object Diagnostics.ProcessStartInfo
$start.FileName=$exe;$start.Arguments='--demo --tray';$start.UseShellExecute=$false;$start.CreateNoWindow=$true
$running=[Diagnostics.Process]::Start($start)
try {
    Start-Sleep -Seconds 2
    $running.Refresh()
    if($running.HasExited -or $running.MainWindowHandle -ne [IntPtr]::Zero){throw 'Tray mode did not start hidden'}
    $workingSet=[Math]::Round($running.WorkingSet64/1MB,1)
    $start.Arguments='--demo'
    $second=[Diagnostics.Process]::Start($start)
    try{if(-not $second.WaitForExit(5000) -or $second.ExitCode -ne 0){throw 'Second instance did not exit'}}finally{$second.Dispose()}
    Start-Sleep -Milliseconds 1400
    $running.Refresh()
    if($running.HasExited -or $running.MainWindowHandle -eq [IntPtr]::Zero){throw 'Single-instance activation did not reopen the window'}
    $start.Arguments='--demo --quit-wait'
    $quit=[Diagnostics.Process]::Start($start)
    try{if(-not $quit.WaitForExit(18000) -or $quit.ExitCode -ne 0){throw 'Installer shutdown request failed'}}finally{$quit.Dispose()}
    if(-not $running.WaitForExit(2000)){throw 'Application did not exit'}
    [pscustomobject]@{TrayHidden=$true;SingleInstance=$true;GracefulQuit=$true;DemoTrayWorkingSetMB=$workingSet;At=[DateTimeOffset]::Now.ToString('o')} | ConvertTo-Json | Set-Content (Join-Path $outputDirectory 'aeris-integration-tests.json') -Encoding UTF8
    Write-Output "Tray, single instance and shutdown: 3 tests passed. Demo tray memory: $workingSet MB."
} finally {if(-not $running.HasExited){$running.Kill($true)};$running.Dispose()}
