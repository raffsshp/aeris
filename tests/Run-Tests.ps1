[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$testDirectory=Join-Path $root ('diagnostics\tests-' + [guid]::NewGuid().ToString('N'))
$null=New-Item -ItemType Directory -Path $testDirectory -Force
$results=New-Object 'System.Collections.Generic.List[object]'
function Assert($Condition,$Message) { if (-not $Condition) { throw $Message } }
function Test($Name,[scriptblock]$Body) {
    try { & $Body; $results.Add([pscustomobject]@{Name=$Name;Passed=$true;Error=$null}); Write-Output "PASS $Name" }
    catch { $results.Add([pscustomobject]@{Name=$Name;Passed=$false;Error=$_.Exception.Message}); Write-Output "FAIL $Name : $($_.Exception.Message)" }
}
function New-Report {
    $report=[pscustomobject]@{
        CapturedAt=[DateTimeOffset]::Now.ToString('o'); PowerProfileId=160
        Readings=@(
            [pscustomobject]@{Id=50;Kind='Fan';Value=2200;Quality='PlausibleUnidentified';Error=$null},
            [pscustomobject]@{Id=51;Kind='Fan';Value=2500;Quality='PlausibleUnidentified';Error=$null},
            [pscustomobject]@{Id=1;Kind='Temperature';Value=54;Quality='PlausibleUnidentified';Error=$null},
            [pscustomobject]@{Id=6;Kind='Temperature';Value=2;Quality='SuspectLowValue';Error=$null}
        )
        FanDetails=@([pscustomobject]@{FanId=50;SensorId=1;Boost=0;MaxRpm=5000},[pscustomobject]@{FanId=51;SensorId=6;Boost=0;MaxRpm=5000})
        NvidiaReadings=@([pscustomobject]@{Name='Simulated RTX';TemperatureC='44';UtilizationPercent='0';PState='P3'})
        Issues=@('Sensor 6 suspect')
    }
    foreach($reading in $report.Readings){$reading | Add-Member NoteProperty CapturedAt ([DateTimeOffset]::Now.ToString('o'))}
    return $report
}

$collectorPath=Join-Path $root 'scripts\Get-AlienwareTelemetry.ps1'
$monitorPath=Join-Path $root 'scripts\Start-AlienwareMonitor.ps1'
$collectorText=Get-Content -LiteralPath $collectorPath -Raw
$monitorText=Get-Content -LiteralPath $monitorPath -Raw
Test 'PowerShell scripts parse successfully' {
    foreach($path in @(Get-ChildItem (Join-Path $root 'scripts') -Filter '*.ps1')) {
        $tokens=$null; $errors=$null
        $null=[Management.Automation.Language.Parser]::ParseFile($path.FullName,[ref]$tokens,[ref]$errors)
        Assert ($errors.Count -eq 0) ($errors | Out-String)
    }
}

# Run the actual collector body with OS privilege/bootstrap replaced by test
# fixtures. Production privilege checks are never changed or disabled.
$bodyStart=$collectorText.IndexOf('$computer = Get-CimInstance')
Assert ($bodyStart -gt 0) 'Collector body boundary missing'
$collectorBody=[scriptblock]::Create($collectorText.Substring($bodyStart))
function Invoke-CollectorFixture {
    param([string]$Scenario='Normal',[switch]$WithNvidia,[switch]$DisableNvidia)
    $script:fixtureScenario=$Scenario
    $script:calls=New-Object 'System.Collections.Generic.List[object]'
    $script:nvidiaCalled=$false
    function Get-CimInstance {
        param($ClassName,$Namespace,$OperationTimeoutSec)
        if($ClassName -eq 'Win32_ComputerSystem') {
            return [pscustomobject]@{Model=$(if($Scenario -eq 'WrongModel'){'Other model'}else{'Dell G15 5525'})}
        }
        if($Scenario -eq 'NoInstance'){return}
        if($Scenario -eq 'TwoInstances'){return @([pscustomobject]@{},[pscustomobject]@{})}
        return [pscustomobject]@{FakeInstance=$true}
    }
    function Get-CimClass {
        param($Namespace,$ClassName)
        return [pscustomobject]@{CimClassMethods=$(if($Scenario -eq 'NoMethod'){@{}}else{@{Thermal_Information=$true}})}
    }
    function Invoke-CimMethod {
        param($InputObject,$MethodName,$Arguments,$OperationTimeoutSec)
        $command=[int]$Arguments.arg2 -band 255
        $id=([int]$Arguments.arg2 -shr 8) -band 255
        $script:calls.Add([pscustomobject]@{Method=$MethodName;Command=$command;Id=$id;Packed=$Arguments.arg2})
        if($Scenario -eq 'Timeout' -and $MethodName -eq 'Thermal_Information' -and $command -eq 5){throw 'Simulated timeout'}
        if($MethodName -eq 'GetFanSensors'){return [pscustomobject]@{argr=$(if($id -eq 50){1}else{6})}}
        Assert ($MethodName -eq 'Thermal_Information') "Unexpected method $MethodName"
        $value=switch($command){
            3 {
                if($Scenario -eq 'Repeated'){50}
                elseif($Scenario -eq 'Bounded'){160+$id}
                elseif($id -lt 5){@(50,51,257,262,160)[$id]}
                elseif($Scenario -eq 'ZeroEnd'){0}
                else{[long]4294967295}
            }
            5 {if($Scenario -eq 'InvalidRpm'){25000}elseif($Scenario -eq 'ZeroRpm'){0}else{2200}}
            4 {if($Scenario -eq 'InvalidTemp'){[long]4294967295}elseif($id -eq 6){2}else{54}}
            11 {160}
            12 {0}
            9 {5000}
            default {throw "Unexpected command $command"}
        }
        [pscustomobject]@{argr=$value}
    }
    function Get-Command {
        param($Name,$ErrorAction)
        if($WithNvidia){[pscustomobject]@{Source=$script:fakeNvidiaPath}}
    }
    $OutputPath=Join-Path $testDirectory ('collector-' + [guid]::NewGuid().ToString('N') + '.json')
    $scriptVersion='test'; $SkipNvidia=[bool]$DisableNvidia
    $null=. $collectorBody 3>$null
    return (Get-Content -LiteralPath $OutputPath -Raw | ConvertFrom-Json)
}
$script:fakeNvidiaPath=Join-Path $testDirectory 'nvidia-fixture.ps1'
@'
$script:nvidiaCalled=$true
$global:LASTEXITCODE=0
'RTX fixture, 44, 0, P3'
'@ | Set-Content -LiteralPath $script:fakeNvidiaPath -Encoding UTF8

Test 'Complete collection includes fan profile and associations' {
    $r=Invoke-CollectorFixture
    Assert ($r.Readings.Count -eq 4 -and $r.PowerProfileId -eq 160) 'Missing readings/profile'
    Assert ($r.FanDetails[0].SensorId -eq 1 -and $r.FanDetails[1].SensorId -eq 6) 'Wrong mapping'
    Assert ($r.FanDetails[0].MaxRpm -eq 5000 -and $r.FanDetails[0].Boost -eq 0) 'Wrong fan metadata'
}
Test 'Two-degree reading remains suspect and ineligible for control' {
    $r=Invoke-CollectorFixture
    $low=@($r.Readings | Where-Object Id -eq 6)[0]
    Assert ($low.Value -eq 2 -and $low.Quality -eq 'SuspectLowValue' -and -not $low.EligibleForControl) 'Low sensor accepted'
}
Test 'Enumeration supports zero and UINT_MAX sentinels' {
    foreach($scenario in @('Normal','ZeroEnd')) {
        $r=Invoke-CollectorFixture $scenario
        Assert $r.EnumerationComplete 'Enumeration failed to finish'
        Assert (-not (@($r.Issues) -match 'Enumerate/')) 'Sentinel incorrectly reported as sensor failure'
    }
}
Test 'Zero RPM is valid and out-of-range RPM is rejected' {
    $r=Invoke-CollectorFixture ZeroRpm
    Assert ($r.Readings[0].Value -eq 0 -and -not $r.Readings[0].Error) 'Zero RPM rejected'
    $r=Invoke-CollectorFixture InvalidRpm
    Assert ($null -eq $r.Readings[0].Value -and $r.Readings[0].Quality -eq 'Invalid') 'Invalid RPM accepted'
}
Test 'Temperature errors do not become zero degrees' {
    $r=Invoke-CollectorFixture InvalidTemp
    $temps=@($r.Readings | Where-Object Kind -eq 'Temperature')
    Assert ($null -eq $temps[0].Value -and $temps[0].Error) 'Error became valid temperature'
}
Test 'Partial RPM failure preserves temperatures' {
    $r=Invoke-CollectorFixture Timeout
    Assert ($null -eq $r.Readings[0].Value -and $r.Readings[2].Value -eq 54) 'Partial failure not isolated'
}
Test 'Repeated enumeration and the 64-query limit are handled' {
    $r=Invoke-CollectorFixture Repeated
    Assert (-not $r.EnumerationComplete -and $r.Entries.Count -eq 1) 'Duplicate not rejected'
    $r=Invoke-CollectorFixture Bounded
    Assert (-not $r.EnumerationComplete) 'Unbounded discovery accepted'
    Assert (@($script:calls | Where-Object Command -eq 3).Count -eq 64) 'Wrong enumeration limit'
}
Test 'Unsupported models instances and methods are rejected' {
    foreach($scenario in @('WrongModel','NoInstance','TwoInstances','NoMethod')) {
        $failed=$false
        try {$null=Invoke-CollectorFixture $scenario}catch{$failed=$true}
        Assert $failed "Accepted invalid bootstrap: $scenario"
        Assert ($script:calls.Count -eq 0) 'Firmware queried before bootstrap validation'
    }
}
Test 'Only getters are allowed and arguments are packed correctly' {
    $null=Invoke-CollectorFixture
    foreach($call in $script:calls) {
        Assert (($call.Method -eq 'GetFanSensors' -and $call.Command -eq 2) -or ($call.Method -eq 'Thermal_Information' -and $call.Command -in @(3,4,5,9,11,12))) 'Write command found'
    }
    Assert (@($script:calls | Where-Object {$_.Method -eq 'GetFanSensors' -and $_.Packed -eq 12802}).Count -eq 1) 'Wrong packed sensor lookup'
}
Test 'NVIDIA reading supports SkipNvidia' {
    $r=Invoke-CollectorFixture -WithNvidia
    Assert ($r.NvidiaReadings[0].TemperatureC.Trim() -eq '44') 'NVIDIA fixture not parsed'
    $r=Invoke-CollectorFixture -WithNvidia -DisableNvidia
    Assert ($r.NvidiaReadings.Count -eq 0) 'SkipNvidia ignored'
}

# Construct the real form/functions/events without entering its modal loop.
# Preview setup skips live hardware access. The timer remains stopped.
$prefixEnd=$monitorText.IndexOf('if ($PreviewReportPath) {')
Assert ($prefixEnd -gt 0) 'Monitor initialization boundary missing'
$initializePath=Join-Path $testDirectory 'monitor-initialization.ps1'
$monitorText.Substring(0,$prefixEnd) | Set-Content -LiteralPath $initializePath -Encoding UTF8
. $initializePath -PreviewReportPath 'fixture'
$sessionDirectory=$testDirectory
$state.Paused=$true
function Reset-Monitor {
    $state.Process=$null; $state.Started=[DateTime]::Now.AddSeconds(-1)
    $state.Next=[DateTime]::MaxValue; $state.Paused=$false; $state.Last=$null
    $state.Report=Join-Path $testDirectory 'monitor-fixture.json'
    $state.Log=Join-Path $testDirectory 'monitor-fixture.log'
}
function New-FakeProcess([bool]$Exited=$true,[int]$Code=0) {
    $p=[pscustomobject]@{HasExited=$Exited;ExitCode=$Code;Killed=$false;Disposed=$false}
    $p | Add-Member ScriptMethod Kill {$this.Killed=$true;$this.HasExited=$true}
    $p | Add-Member ScriptMethod Dispose {$this.Disposed=$true}
    return $p
}
Test 'Monitor shows temperatures RPM and sensor associations' {
    Show-Report (New-Report)
    Assert ($sensorLabel.Text -like '*54 C' -and $gpuLabel.Text -like '*44 C') 'Wrong temperatures'
    Assert ($fan50.Text -like '*2200 RPM*Sensor 1*' -and $fan51.Text -like '*2500 RPM*Sensor 6*') 'Wrong fan labels'
}
Test 'Monitor handles missing readings and NVIDIA N/A' {
    $r=New-Report; $r.NvidiaReadings[0].TemperatureC='N/A'
    $r.Readings[0].Value=$null; $r.Readings[2].Quality='SuspectLowValue'
    Show-Report $r
    Assert ($gpuLabel.Text -like '*no reading*' -and $fan50.Text -like '*unavailable*' -and $sensorLabel.Text -like '*suspect*') 'Missing data shown as valid'
}
Test 'Monitor rejects temperature errors and negative RPM' {
    $r=New-Report; $r.Readings[2].Error='failure'; $r.Readings[0].Value=-100
    Show-Report $r
    Assert ($sensorLabel.Text -like '*unavailable*' -and $fan50.Text -like '*unavailable*') 'Invalid values shown'
}
Test 'ISO DateTime and DateTimeOffset retain the same instant' {
    $expected=[DateTimeOffset]::Now
    foreach($value in @($expected.ToString('o'),$expected,$expected.UtcDateTime,$expected.LocalDateTime)) {
        $parsed=ConvertTo-MonitorTimestamp $value
        Assert ([Math]::Abs(($parsed-$expected).TotalMilliseconds) -lt 1) 'Timestamp lost precision or timezone'
    }
}
Test 'Old WMI timestamps are not refreshed by the report timestamp' {
    $r=New-Report
    $r.Readings[0].CapturedAt=[DateTimeOffset]::Now.AddSeconds(-20).ToString('o')
    $r.Readings[2].CapturedAt=[DateTimeOffset]::Now.AddSeconds(-20).ToString('o')
    Show-Report $r -Live
    Assert ($sensorLabel.Text -like '*unavailable*' -and $fan50.Text -like '*unavailable*' -and $fan51.Text -like '*2500 RPM*') 'Old individual readings shown as current'
}
Test 'Completed collection consumes the snapshot and releases the process' {
    Reset-Monitor; New-Report | ConvertTo-Json -Depth 8 | Set-Content $state.Report -Encoding UTF8
    $p=New-FakeProcess; $state.Process=$p
    Update-Monitor
    Assert ($p.Disposed -and $null -eq $state.Process -and $state.Last) "Completed process not consumed: $($details.Text)"
    Assert ($statusLabel.Text -like 'Last reading*') 'Snapshot not shown'
}
Test 'Collector failure hides stale values and shows its log' {
    Reset-Monitor; Show-Report (New-Report)
    'simulated error' | Set-Content $state.Log
    $state.Process=New-FakeProcess $true 1
    Update-Monitor
    Assert ($fan50.Text -like '*--' -and $details.Text -match 'simulated error' -and -not $state.Last) 'Failure preserved stale values'
}
Test 'Invalid JSON and old or future dates are rejected' {
    foreach($mode in @('Broken','Old','Future')) {
        Reset-Monitor
        if($mode -eq 'Broken'){'{' | Set-Content $state.Report}
        else{
            $r=New-Report
            $r.CapturedAt=if($mode -eq 'Old'){[DateTimeOffset]::Now.AddMinutes(-1).ToString('o')}else{[DateTimeOffset]::Now.AddHours(1).ToString('o')}
            $r | ConvertTo-Json -Depth 8 | Set-Content $state.Report -Encoding UTF8
        }
        $state.Process=New-FakeProcess
        Update-Monitor
        Assert ($statusLabel.Text -like 'Monitoring error*' -and -not $state.Last) "Invalid snapshot accepted: $mode"
    }
}
Test 'Readings expire after fifteen seconds' {
    Reset-Monitor; Show-Report (New-Report)
    $state.Last=[DateTimeOffset]::Now.AddSeconds(-16)
    Update-Monitor
    Assert ($statusLabel.Text -like 'Stale data*' -and $fan50.Text -like '*--') 'Stale readings still displayed'
}
Test 'Timeout stops collection without blocking the interface' {
    Reset-Monitor; $p=New-FakeProcess $false; $state.Process=$p
    $state.Started=[DateTime]::Now.AddSeconds(-31)
    Update-Monitor
    Assert ($p.Killed -and $p.Disposed -and -not $state.Process) 'Timed-out process still running'
    Assert ($statusLabel.Text -like '*30 seconds*') 'Timeout not shown'
}
Test 'Pause and resume prevent overlapping collection' {
    Reset-Monitor; $state.Next=[DateTime]::MinValue
    $script:launchCount=0
    function Start-MonitorProcess($StartInfo){$script:launchCount++;New-FakeProcess $false}
    $form.Show(); $pause.PerformClick()
    Update-Monitor
    Assert ($state.Paused -and $script:launchCount -eq 0) 'Pause launched collection'
    $pause.PerformClick(); Update-Monitor; Update-Monitor
    Assert (-not $state.Paused -and $script:launchCount -eq 1) 'Resume missing or overlapping collection'
    $form.Hide()
}
Test 'NVIDIA options reach the hidden child process' {
    Reset-Monitor; $state.Next=[DateTime]::MinValue; $nvidiaCheck.Checked=$false
    $captured=New-Object 'System.Collections.Generic.List[object]'
    function Start-MonitorProcess($StartInfo){$captured.Add($StartInfo);New-FakeProcess $false}
    Update-Monitor
    $start=$captured[0]
    $encoded=($start.Arguments -split ' ')[-1]
    $command=[Text.Encoding]::Unicode.GetString([Convert]::FromBase64String($encoded))
    Assert ($command -match '-SkipNvidia' -and $start.CreateNoWindow -and -not $start.UseShellExecute) 'Incorrect child options'
}
Test 'Real background process delivers a fresh snapshot' {
    Reset-Monitor; $state.Next=[DateTime]::MinValue; $nvidiaCheck.Checked=$true
    $collector=Join-Path $testDirectory "collector fixture's script.ps1"
    $fixtureJson=New-Report | ConvertTo-Json -Depth 8 -Compress
    $code="param([string]`$OutputPath,[switch]`$SkipNvidia)`r`n`$report='"+$fixtureJson.Replace("'","''")+"' | ConvertFrom-Json`r`n`$report.CapturedAt=[DateTimeOffset]::Now.ToString('o')`r`n`$report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath `$OutputPath -Encoding UTF8"
    $code | Set-Content -LiteralPath $collector -Encoding UTF8
    function Start-MonitorProcess($StartInfo){[Diagnostics.Process]::Start($StartInfo)}
    Update-Monitor
    $deadline=[DateTime]::Now.AddSeconds(15)
    while($state.Process -and [DateTime]::Now -lt $deadline){Start-Sleep -Milliseconds 50;Update-Monitor}
    Assert ($state.Last -and $statusLabel.Text -like 'Last reading*') "Real background process did not produce a fresh report: $($details.Text)"
    Assert ($gpuLabel.Text -like '*44 C' -and $fan50.Text -like '*2200 RPM*') 'Real pipeline did not update labels'
}
Test 'Closing the monitor terminates active collection' {
    Reset-Monitor; $p=New-FakeProcess $false; $state.Process=$p
    $form.Show(); $form.Close()
    Assert ($p.Killed -and $p.Disposed) 'Active collector survived closing'
}
$form.Dispose(); $timer.Dispose()
$summary=[ordered]@{PowerShell=$PSVersionTable.PSVersion.ToString();CapturedAt=[DateTimeOffset]::Now.ToString('o');Passed=@($results | Where-Object Passed).Count;Failed=@($results | Where-Object {-not $_.Passed}).Count;Results=@($results.ToArray());HardwareMode='Simulated WMI/NVIDIA. Real child-process and Windows Forms exercised; no live firmware writes.'}
$resultPath=Join-Path $root ('diagnostics\test-results-' + $PSVersionTable.PSVersion.Major + '.json')
$summary | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $resultPath -Encoding UTF8
Write-Output "RESULT: $($summary.Passed) passed; $($summary.Failed) failed. Report: $resultPath"
if($summary.Failed){exit 1}
