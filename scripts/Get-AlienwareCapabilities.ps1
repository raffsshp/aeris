[CmdletBinding()]
param(
    [string]$OutputPath
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($OutputPath)) {
    $scriptDirectory = $PSScriptRoot
    if ([string]::IsNullOrWhiteSpace($scriptDirectory)) {
        $scriptDirectory = Split-Path -Parent $MyInvocation.MyCommand.Path
    }
    $OutputPath = Join-Path $scriptDirectory '..\diagnostics\capabilities.json'
}
$issues = [System.Collections.Generic.List[string]]::new()
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
$isAdmin = $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
$computer = Get-CimInstance Win32_ComputerSystem
$bios = Get-CimInstance Win32_BIOS
$methods = @()
$instanceAvailable = $false
try {
    $class = Get-CimClass -Namespace root\wmi -ClassName AWCCWmiMethodFunction
    $methods = @($class.CimClassMethods | ForEach-Object {
        [pscustomobject]@{
            Name = $_.Name
            Parameters = @($_.Parameters | ForEach-Object {
                [pscustomobject]@{ Name = $_.Name; Type = [string]$_.CimType }
            })
        }
    })
    $instanceAvailable = @(Get-CimInstance -Namespace root\wmi -ClassName AWCCWmiMethodFunction).Count -gt 0
} catch {
    $issues.Add("AWCC WMI: $($_.Exception.Message)")
}

$awccRoot = Join-Path $env:ProgramFiles 'Alienware\Alienware Command Center'
$exe = Join-Path $awccRoot 'AWCC\AWCC.exe'
$version = if (Test-Path -LiteralPath $exe) { (Get-Item -LiteralPath $exe).VersionInfo.ProductVersion } else { $null }
$devices = @()
try {
    $devices = @(Get-PnpDevice -PresentOnly | Where-Object {
        $_.InstanceId -match 'VID_187C|VID_0D62' -or $_.FriendlyName -match 'Alienware|AWCC'
    } | ForEach-Object {
        # Omit device serial numbers and instance-specific suffixes.
        $hardware = [regex]::Match($_.InstanceId, 'VID_[0-9A-F]{4}&PID_[0-9A-F]{4}', 'IgnoreCase').Value
        [pscustomobject]@{ Class = $_.Class; Name = $_.FriendlyName; UsbId = $hardware }
    })
} catch { $issues.Add("PnP: $($_.Exception.Message)") }

$report = [ordered]@{
    CapturedAt = [DateTimeOffset]::Now.ToString('o')
    Mode = 'InventoryOnly: no firmware methods invoked'
    IsAdministrator = $isAdmin
    Computer = [ordered]@{ Manufacturer = $computer.Manufacturer; Model = $computer.Model; Bios = $bios.SMBIOSBIOSVersion }
    Gpus = @(Get-CimInstance Win32_VideoController | Select-Object Name)
    AwccVersion = $version
    RelatedServices = @(Get-CimInstance Win32_Service | Where-Object {
        $_.Name -match 'AWCC|Alien|Dell' -or $_.DisplayName -match 'Alienware|Command Center'
    } | Select-Object Name,DisplayName,State)
    RelatedProcesses = @(Get-Process | Where-Object { $_.ProcessName -match 'AWCC|AlienFX|OCControl' } | Select-Object -ExpandProperty ProcessName)
    WmiInstanceAvailable = $instanceAvailable
    WmiMethods = $methods
    CandidateDevices = $devices
    Issues = @($issues.ToArray())
}
$destination = [IO.Path]::GetFullPath($OutputPath)
$null = New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force
$report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $destination -Encoding utf8
Write-Output "Diagnostic report saved to: $destination"
if ($issues.Count) { Write-Warning ($issues -join [Environment]::NewLine) }
