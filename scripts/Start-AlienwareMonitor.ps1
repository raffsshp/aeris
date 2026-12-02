[CmdletBinding()]
param(
    [string]$PreviewReportPath,
    [string]$RenderPreviewPath
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
[Windows.Forms.Application]::EnableVisualStyles()
if ($RenderPreviewPath -and -not $PreviewReportPath) { throw 'RenderPreviewPath requires PreviewReportPath.' }
if (-not $PreviewReportPath) {
    $principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Run the monitor from an administrator PowerShell session.'
    }
}
$collector = Join-Path $PSScriptRoot 'Get-AlienwareTelemetry.ps1'
$sessionDirectory = Join-Path $PSScriptRoot ('..\diagnostics\monitor-' + [guid]::NewGuid().ToString('N'))
if (-not $PreviewReportPath) { $null = New-Item -ItemType Directory -Path $sessionDirectory -Force }
$state = @{ Process=$null; Started=$null; Next=[DateTime]::MinValue; Paused=$false; Last=$null; Report=$null; Log=$null }

$form = New-Object Windows.Forms.Form
$form.Text = 'Alienware Control | Monitor 0.1'
$form.ClientSize = New-Object Drawing.Size(740,580)
$form.MinimumSize = New-Object Drawing.Size(756,619)
$form.StartPosition = 'CenterScreen'
$form.BackColor = [Drawing.Color]::FromArgb(20,25,34)
$form.ForeColor = [Drawing.Color]::FromArgb(230,237,245)
$form.Font = New-Object Drawing.Font('Segoe UI',11)

function Add-MonitorLabel($text, $x, $y, $width, $height, $fontSize=11) {
    $label = New-Object Windows.Forms.Label
    $label.Text=$text; $label.Location=New-Object Drawing.Point($x,$y)
    $label.Size=New-Object Drawing.Size($width,$height)
    $label.Font=New-Object Drawing.Font('Segoe UI',$fontSize)
    $form.Controls.Add($label)
    return $label
}
$null=Add-MonitorLabel 'ALIENWARE CONTROL' 24 20 690 36 22
$null=Add-MonitorLabel 'Monitoring | No fan control commands' 26 65 690 30
$sensorLabel=Add-MonitorLabel 'WMI sensor 1 (identity unconfirmed): --' 26 115 690 35 17
$gpuLabel=Add-MonitorLabel 'RTX through NVIDIA driver: --' 26 160 690 35 17
$fan50=Add-MonitorLabel 'Fan 50: --' 26 215 690 30 15
$fan51=Add-MonitorLabel 'Fan 51: --' 26 255 690 30 15
$profileLabel=Add-MonitorLabel 'Thermal profile: --' 26 300 690 26
$statusLabel=Add-MonitorLabel 'Waiting for the first reading...' 26 335 690 27
$statusLabel.ForeColor=[Drawing.Color]::LightSkyBlue
$nvidiaCheck=New-Object Windows.Forms.CheckBox
$nvidiaCheck.Text='Read RTX (may keep the dedicated GPU awake)'
$nvidiaCheck.Checked=$true; $nvidiaCheck.Location=New-Object Drawing.Point(26,375)
$nvidiaCheck.Size=New-Object Drawing.Size(530,30)
$form.Controls.Add($nvidiaCheck)
$pause=New-Object Windows.Forms.Button
$pause.Text='Pause'; $pause.Location=New-Object Drawing.Point(580,373)
$pause.Size=New-Object Drawing.Size(130,32); $pause.ForeColor=[Drawing.Color]::Black
$form.Controls.Add($pause)
$details=New-Object Windows.Forms.TextBox
$details.Multiline=$true; $details.ReadOnly=$true; $details.ScrollBars='Vertical'
$details.Location=New-Object Drawing.Point(26,420); $details.Size=New-Object Drawing.Size(684,135)
$details.BackColor=[Drawing.Color]::FromArgb(30,37,48); $details.ForeColor=$form.ForeColor
$details.Anchor='Top,Bottom,Left,Right'
$form.Controls.Add($details)

function Show-Unavailable($message) {
    $sensorLabel.Text='WMI sensor 1 (identity unconfirmed): --'
    $gpuLabel.Text='RTX through NVIDIA driver: --'
    $fan50.Text='Fan 50: --'; $fan51.Text='Fan 51: --'
    $profileLabel.Text='Thermal profile: --'
    $statusLabel.Text=$message
}
function ConvertTo-MonitorTimestamp($Value) {
    if ($Value -is [DateTimeOffset]) { return $Value }
    if ($Value -is [DateTime]) { return [DateTimeOffset]$Value }
    return [DateTimeOffset]::Parse([string]$Value,[Globalization.CultureInfo]::InvariantCulture)
}
function Test-MonitorReadingFresh($Reading) {
    if (-not $Reading.CapturedAt) { return $false }
    try {
        $age=([DateTimeOffset]::Now-(ConvertTo-MonitorTimestamp $Reading.CapturedAt)).TotalSeconds
        return ($age -ge -5 -and $age -le 15)
    } catch { return $false }
}
function Show-Report($report,[switch]$Live) {
    $sensor = @($report.Readings | Where-Object { $_.Kind -eq 'Temperature' -and $_.Id -eq 1 })
    if ($Live) { $sensor=@($sensor | Where-Object { Test-MonitorReadingFresh $_ }) }
    if ($sensor.Count -eq 1 -and $null -ne $sensor[0].Value -and -not $sensor[0].Error -and $sensor[0].Quality -eq 'PlausibleUnidentified' -and $sensor[0].Value -ge 10 -and $sensor[0].Value -le 125) {
        $sensorLabel.Text="WMI sensor 1 (identity unconfirmed): $($sensor[0].Value) C"
    } else { $sensorLabel.Text='WMI sensor 1: unavailable or suspect' }
    $gpu = @($report.NvidiaReadings)
    $temperatures = @($gpu | ForEach-Object {
        $temp=0.0
        if ([double]::TryParse([string]$_.TemperatureC,[Globalization.NumberStyles]::Float,[Globalization.CultureInfo]::InvariantCulture,[ref]$temp) -and $temp -ge 10 -and $temp -le 125) { $temp }
    })
    if ($temperatures.Count) {
        $gpuLabel.Text="RTX through NVIDIA driver: $(($temperatures | Measure-Object -Maximum).Maximum) C"
    } else { $gpuLabel.Text='RTX through NVIDIA driver: no reading in this sample' }
    foreach ($pair in @(@(50,$fan50),@(51,$fan51))) {
        $reading=@($report.Readings | Where-Object { $_.Kind -eq 'Fan' -and $_.Id -eq $pair[0] })
        if ($Live) { $reading=@($reading | Where-Object { Test-MonitorReadingFresh $_ }) }
        $mapping=@($report.FanDetails | Where-Object { $_.FanId -eq $pair[0] })
        $text="Fan $($pair[0]): unavailable"
        if ($reading.Count -eq 1 -and $null -ne $reading[0].Value -and -not $reading[0].Error -and $reading[0].Value -ge 0 -and $reading[0].Value -le 20000) {
            $text="Fan $($pair[0]): $($reading[0].Value) RPM"
            if ($mapping.Count -eq 1) { $text += " | Sensor $($mapping[0].SensorId) | Boost $($mapping[0].Boost)" }
        }
        $pair[1].Text=$text
    }
    $profileLabel.Text="Thermal profile (ID): $($report.PowerProfileId) | Updated every 5 seconds after collection"
    $details.Text="Sensor 6 excluded from control: reading not validated.`r`n" + (@($report.Issues) -join "`r`n")
}

function Start-MonitorProcess($StartInfo) {
    return [Diagnostics.Process]::Start($StartInfo)
}

$timer=New-Object Windows.Forms.Timer
$timer.Interval=500
function Update-Monitor {
    try {
        if ($state.Process) {
            if ($state.Process.HasExited) {
                $exitCode=$state.Process.ExitCode
                $state.Process.Dispose(); $state.Process=$null
                if ($exitCode -ne 0 -or -not (Test-Path -LiteralPath $state.Report)) {
                    Show-Unavailable 'Collection failed. See details.'
                    $details.Text=if(Test-Path -LiteralPath $state.Log){Get-Content -LiteralPath $state.Log -Raw}else{'The collector did not produce a report.'}
                    $state.Last=$null
                } else {
                    $report=Get-Content -LiteralPath $state.Report -Raw | ConvertFrom-Json
                    $state.Last=ConvertTo-MonitorTimestamp $report.CapturedAt
                    if ($state.Last.LocalDateTime -lt $state.Started) { throw 'The report predates the current collection.' }
                    if ($state.Last -gt [DateTimeOffset]::Now.AddSeconds(5)) { throw 'The report has a future timestamp.' }
                    Show-Report $report -Live
                    $statusLabel.Text="Last reading: $($state.Last.ToLocalTime().ToString('HH:mm:ss'))"
                }
                $state.Next=[DateTime]::Now.AddSeconds(5)
            } elseif (([DateTime]::Now-$state.Started).TotalSeconds -gt 30) {
                $state.Process.Kill(); $state.Process.Dispose(); $state.Process=$null
                $state.Last=$null; $state.Next=[DateTime]::Now.AddSeconds(5)
                Show-Unavailable 'Collection exceeded 30 seconds; data unavailable.'
            }
        }
        if ($state.Last -and ([DateTimeOffset]::Now-$state.Last).TotalSeconds -gt 15) {
            Show-Unavailable 'Stale data (over 15 seconds); waiting for a new reading.'
        }
        if ($state.Paused) { Show-Unavailable 'Monitoring paused'; return }
        if (-not $state.Process -and [DateTime]::Now -ge $state.Next) {
            $state.Report=Join-Path $sessionDirectory 'snapshot.json'
            $state.Log=Join-Path $sessionDirectory 'collector.log'
            $command="& '" + $collector.Replace("'","''") + "' -OutputPath '" + $state.Report.Replace("'","''") + "'"
            if (-not $nvidiaCheck.Checked) { $command += ' -SkipNvidia' }
            $command += " *> '" + $state.Log.Replace("'","''") + "'"
            $encoded=[Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($command))
            $start=New-Object Diagnostics.ProcessStartInfo
            $start.FileName=Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
            $start.Arguments="-NoProfile -ExecutionPolicy Bypass -EncodedCommand $encoded"
            $start.UseShellExecute=$false; $start.CreateNoWindow=$true
            $state.Started=[DateTime]::Now
            $state.Process=Start-MonitorProcess $start
        }
    } catch {
        Show-Unavailable 'Monitoring error. See details.'
        $details.Text=$_.Exception.Message
        $state.Last=$null; $state.Next=[DateTime]::Now.AddSeconds(5)
    }
}
$timer.Add_Tick({ Update-Monitor })
$pause.Add_Click({
    $state.Paused=-not $state.Paused
    $pause.Text=if($state.Paused){'Resume'}else{'Pause'}
    if($state.Paused){Show-Unavailable 'Monitoring paused'}else{$state.Next=[DateTime]::MinValue}
})
$form.Add_FormClosed({
    $timer.Stop()
    if($state.Process){if(-not $state.Process.HasExited){$state.Process.Kill()};$state.Process.Dispose()}
    $timer.Dispose()
})
if ($PreviewReportPath) {
    $report=Get-Content -LiteralPath $PreviewReportPath -Raw | ConvertFrom-Json
    Show-Report $report
    $statusLabel.Text="FILE PREVIEW | $($report.CapturedAt) | No live collection"
    $nvidiaCheck.Enabled=$false; $pause.Enabled=$false
} else { $timer.Start() }
try {
    if ($RenderPreviewPath) {
        $form.Show(); $form.Refresh()
        $bitmap=New-Object Drawing.Bitmap($form.Width,$form.Height)
        try { $form.DrawToBitmap($bitmap,(New-Object Drawing.Rectangle(0,0,$bitmap.Width,$bitmap.Height))); $bitmap.Save([IO.Path]::GetFullPath($RenderPreviewPath)) }
        finally { $bitmap.Dispose(); $form.Close() }
    } else { $null=$form.ShowDialog() }
} finally { $form.Dispose(); $timer.Dispose() }
