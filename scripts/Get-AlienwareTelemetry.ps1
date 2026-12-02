[CmdletBinding()]
param(
    [string]$OutputPath,
    [switch]$SkipNvidia
)

$ErrorActionPreference = 'Stop'
$scriptVersion = '0.3.0'
if ([string]::IsNullOrWhiteSpace($OutputPath)) {
    $scriptDirectory = $PSScriptRoot
    if ([string]::IsNullOrWhiteSpace($scriptDirectory)) {
        $scriptDirectory = Split-Path -Parent $MyInvocation.MyCommand.Path
    }
    $OutputPath = Join-Path $scriptDirectory '..\diagnostics\telemetry.json'
}
Write-Output "Alienware Telemetry v$scriptVersion | $([DateTimeOffset]::Now.ToString('o'))"
Write-Output "Script: $PSCommandPath"
Write-Output "Destination: $([IO.Path]::GetFullPath($OutputPath))"
$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run PowerShell as administrator to read Alienware telemetry.'
}
$computer = Get-CimInstance Win32_ComputerSystem
if ($computer.Model -ne 'Dell G15 5525') { throw 'This diagnostic supports only the Dell G15 5525.' }
$instances = @(Get-CimInstance -Namespace root\wmi -ClassName AWCCWmiMethodFunction -OperationTimeoutSec 10)
if ($instances.Count -ne 1) { throw "Expected one WMI instance; found: $($instances.Count)." }
$instance = $instances[0]
$class = Get-CimClass -Namespace root\wmi -ClassName AWCCWmiMethodFunction
if (-not $class.CimClassMethods['Thermal_Information']) { throw 'Thermal_Information interface is missing.' }

# Read-only protocol mapping reference:
# https://github.com/T-Troll/alienfx-tools/blob/master/alienfan-tools/alienfan-SDK_v2/alienfan-controls.h
# No Thermal_Control calls, GameShift toggles or generic firmware-command input.
function Read-ThermalValue {
    param(
        [ValidateSet('Enumerate','Rpm','Temperature','FanSensor','Boost','MaxRpm','PowerProfile')][string]$Query,
        [byte]$Id
    )
    $commands = @{ Enumerate = 3; Rpm = 5; Temperature = 4; FanSensor = 2; Boost = 12; MaxRpm = 9; PowerProfile = 11 }
    $method = if ($Query -eq 'FanSensor') { 'GetFanSensors' } else { 'Thermal_Information' }
    $packed = [uint32]($commands[$Query] -bor ([int]$Id -shl 8))
    $result = Invoke-CimMethod -InputObject $instance -MethodName $method -Arguments @{arg2=$packed} -OperationTimeoutSec 10
    if ($null -eq $result.argr) { throw "Missing argr response for $Query/$Id." }
    $value = [long]$result.argr
    # SDK reference enumerates until a nonpositive signed result. Preserve
    # the -1/UINT_MAX sentinel only for enumeration, never for sensor values.
    if ($Query -eq 'Enumerate' -and $value -in @(-1,4294967295)) { return -1L }
    if ($value -lt 0 -or $value -ge 2147483648) { throw "Firmware returned an error for $Query/$Id : $value" }
    return $value
}

$entries = [System.Collections.Generic.List[object]]::new()
$issues = [System.Collections.Generic.List[string]]::new()
$seen = [System.Collections.Generic.HashSet[long]]::new()
$complete = $false
$termination = 'NotFinished'
for ($index = 0; $index -lt 64; $index++) {
    try { $raw = Read-ThermalValue -Query Enumerate -Id $index }
    catch { $issues.Add($_.Exception.Message); break }
    if ($raw -in @(0,-1)) {
        $complete = $true
        $termination = if ($raw -eq 0) { 'Zero' } else { 'FirmwareMinusOneSentinel' }
        break
    }
    if (-not $seen.Add($raw)) { $issues.Add('Enumeration repeated an ID; collection stopped.'); break }
    $id = [byte]($raw -band 255)
    $kind = 'Unknown'
    if ($raw -lt 0xa0 -or $raw -eq 0x132) { $kind = 'Fan' }
    elseif ($raw -lt 0x100) { $kind = 'PowerProfile' }
    elseif ($raw -gt 0x100 -and $raw -lt 0x110) { $kind = 'Temperature' }
    $entries.Add([pscustomobject]@{ RawId=$raw; Id=$id; Kind=$kind })
}
if (-not $complete -and $issues.Count -eq 0) { $issues.Add('Enumeration limit reached.') }

$powerProfile = $null
try { $powerProfile = Read-ThermalValue -Query PowerProfile -Id 0 }
catch { $issues.Add($_.Exception.Message) }
$fanDetails = @(foreach ($fan in $entries) {
    if ($fan.Kind -ne 'Fan') { continue }
    $details = [ordered]@{ FanId=$fan.Id; SensorId=$null; Boost=$null; MaxRpm=$null }
    foreach ($query in @('FanSensor','Boost','MaxRpm')) {
        try {
            $value = Read-ThermalValue -Query $query -Id $fan.Id
            if ($query -eq 'FanSensor') {
                if ($value -gt 255) { throw "Unexpected sensor association: $value" }
                $details.SensorId=$value
            } elseif ($query -eq 'Boost') {
                if ($value -gt 255) { throw "Reported boost is out of range: $value" }
                $details.Boost=$value
            } else {
                if ($value -le 0 -or $value -gt 20000) { throw "Reported maximum RPM is out of range: $value" }
                $details.MaxRpm=$value
            }
        } catch { $issues.Add("Fan $($fan.Id), $query : $($_.Exception.Message)") }
    }
    [pscustomobject]$details
})

$readings = foreach ($entry in $entries) {
    if ($entry.Kind -notin @('Fan','Temperature')) { continue }
    $query = if ($entry.Kind -eq 'Fan') { 'Rpm' } else { 'Temperature' }
    $value = $null
    $errorText = $null
    $quality = 'PlausibleUnidentified'
    try {
        $value = Read-ThermalValue -Query $query -Id $entry.Id
        if ($query -eq 'Temperature' -and ($value -le 0 -or $value -gt 125)) {
            throw "Temperature is outside the validated range: $value"
        }
        if ($query -eq 'Rpm' -and $value -gt 20000) { throw "RPM is outside the validated range: $value" }
        if ($query -eq 'Temperature' -and $value -lt 10) {
            $quality = 'SuspectLowValue'
            $issues.Add("Sensor $($entry.Id): suspicious low reading ($value C); do not use in a curve without validation.")
        }
    } catch { $errorText = $_.Exception.Message; $issues.Add($errorText); $value = $null; $quality = 'Invalid' }
    [pscustomobject]@{
        Id=$entry.Id; Kind=$entry.Kind; Value=$value
        Unit=$(if ($entry.Kind -eq 'Fan') { 'RPM' } else { 'C' })
        Quality=$quality
        EligibleForControl=$false # Identification and cross-validation still pending.
        CapturedAt=[DateTimeOffset]::Now.ToString('o'); Error=$errorText
    }
}
$nvidia = @()
$nvidiaCommand = Get-Command nvidia-smi -ErrorAction SilentlyContinue
if (-not $SkipNvidia -and $nvidiaCommand) {
    try {
        $nvidiaLines = @(& $nvidiaCommand.Source '--query-gpu=name,temperature.gpu,utilization.gpu,pstate' '--format=csv,noheader,nounits' 2>$null)
        if ($LASTEXITCODE -ne 0) { throw "nvidia-smi returned exit code $LASTEXITCODE" }
        $nvidia = @($nvidiaLines | ConvertFrom-Csv -Header Name,TemperatureC,UtilizationPercent,PState)
    } catch { $issues.Add("NVIDIA: $($_.Exception.Message)") }
}
$report = [ordered]@{
    ScriptVersion=$scriptVersion
    CapturedAt=[DateTimeOffset]::Now.ToString('o')
    Model=$computer.Model
    Mode='ReadOnly: Thermal_Information and GetFanSensors getters only; no firmware writes'
    PowerProfileId=$powerProfile
    FanDetails=$fanDetails
    EnumerationComplete=$complete
    EnumerationTermination=$termination
    Entries=@($entries.ToArray())
    Readings=@($readings)
    NvidiaReadings=$nvidia
    Issues=@($issues.ToArray())
    Notes='WMI IDs are not yet conclusively associated with CPU/GPU. Low temperature may indicate an unavailable reading from a suspended GPU; this hypothesis is unconfirmed. NVIDIA is queried after WMI and may affect power state. Samples are not simultaneous. Sentinel -1 ends discovery according to the reference SDK without guaranteeing support for all sensors.'
}
$destination = [IO.Path]::GetFullPath($OutputPath)
$null = New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force
$report | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $destination -Encoding utf8
$readings | Format-Table Id,Kind,Value,Unit,Quality,Error -AutoSize
Write-Output "Current thermal profile (raw ID): $powerProfile"
if ($fanDetails.Count) { $fanDetails | Format-Table FanId,SensorId,Boost,MaxRpm -AutoSize }
if ($nvidia.Count) { $nvidia | Format-Table Name,TemperatureC,UtilizationPercent,PState -AutoSize }
Write-Output "Telemetry saved to: $destination"
if ($issues.Count) { Write-Warning ($issues -join [Environment]::NewLine) }
