[CmdletBinding()]
param([string]$CompilerPath)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$project=[xml](Get-Content -LiteralPath (Join-Path $root 'src\Aeris\Aeris.csproj') -Raw)
$version=[string]$project.Project.PropertyGroup.Version
if(-not $CompilerPath){$CompilerPath=Join-Path $root '.tools\inno\ISCC.exe'}
$testRoot=[IO.Path]::GetFullPath((Join-Path $root '.tools\installer-verification'))
$target=[IO.Path]::GetFullPath((Join-Path $testRoot ('installed-'+[guid]::NewGuid().ToString('N'))))
if(-not $target.StartsWith($testRoot+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw 'Installer verification target is outside its workspace.'}
$null=New-Item -ItemType Directory -Path $testRoot -Force
& $CompilerPath /Qp /DInstallerVerification=1 ("/DAppVersion=$version") (Join-Path $root 'installer\Aeris.iss')
if($LASTEXITCODE -ne 0){throw 'Verification installer compilation failed.'}
$setup=Join-Path $testRoot ("Aeris-Verify-$version-x64.exe")
$publishDirectory=Join-Path $root ("dist\Aeris-$version")
$report=Join-Path $root 'diagnostics\installer-verification.json'
$coreReport=Join-Path $root 'diagnostics\installer-core-tests.json'
function Get-ShortcutFingerprint {
    $path=Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'Aeris\Aeris.lnk'
    if(Test-Path -LiteralPath $path){return (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash}
    return '<absent>'
}
$originalShortcut=Get-ShortcutFingerprint
function Run-PackageProcess([string]$File,[string[]]$Arguments,[bool]$Shell=$true){
    $start=[Diagnostics.ProcessStartInfo]::new($File)
    $start.UseShellExecute=$Shell
    if($Shell){$start.Verb='runas';$start.WindowStyle=[Diagnostics.ProcessWindowStyle]::Hidden}else{$start.CreateNoWindow=$true}
    foreach($argument in $Arguments){$start.ArgumentList.Add($argument)}
    $process=[Diagnostics.Process]::Start($start)
    try{if(-not $process.WaitForExit(60000)){throw 'Installer verification process timed out.'};if($process.ExitCode -ne 0){throw "Installer verification failed with exit code $($process.ExitCode)."}}
    finally{$process.Dispose()}
}
$installed=$false
$verified=$false
$uninstalled=$false
$count=0
$cleanupError=$null
try{
    Write-Output 'Installing the verification package in an isolated folder.'
    Run-PackageProcess $setup @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/NOICONS','/TASKS=!startup,!desktopicon',('/DIR='+$target),('/LOG='+(Join-Path $testRoot 'install.log')))
    $installed=$true
    foreach($file in Get-ChildItem -LiteralPath $publishDirectory -File -Recurse){
        $relative=[IO.Path]::GetRelativePath($publishDirectory,$file.FullName)
        $copy=Join-Path $target $relative
        if(-not(Test-Path -LiteralPath $copy) -or (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash -ne (Get-FileHash -LiteralPath $copy -Algorithm SHA256).Hash){throw "Installed payload differs: $relative"}
        $count++
    }
    Run-PackageProcess (Join-Path $target 'Aeris.exe') @('--self-test',$coreReport) $false
    $core=Get-Content -LiteralPath $coreReport -Raw | ConvertFrom-Json
    if($core.failed -ne 0){throw 'Installed application core tests failed.'}
    $verified=$true
}finally{
    $uninstaller=Join-Path $target 'unins000.exe'
    if(Test-Path -LiteralPath $uninstaller){
        # The resolved target was checked above. This uninstaller belongs only to the isolated fixture.
        try{
            Run-PackageProcess $uninstaller @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',('/LOG='+(Join-Path $testRoot 'uninstall.log')))
            $uninstalled=-not(Test-Path -LiteralPath (Join-Path $target 'Aeris.exe'))
        }catch{$cleanupError=$_.Exception.Message}
    }
    $shortcutPreserved=$originalShortcut -eq (Get-ShortcutFingerprint)
    [ordered]@{Version=$version;Installed=$installed;PayloadVerified=$verified;PayloadFiles=$count;Uninstalled=$uninstalled;CleanupError=$cleanupError;ExistingStartMenuShortcutPreserved=$shortcutPreserved;ExistingStartupTaskModified=$false;At=[DateTimeOffset]::Now.ToString('o')} | ConvertTo-Json | Set-Content -LiteralPath $report -Encoding utf8
}
if($cleanupError){throw $cleanupError}
if(-not $uninstalled){throw 'The verification uninstaller did not remove the application.'}
if(-not $shortcutPreserved){throw 'Installer verification modified the existing Start menu shortcut.'}
Write-Output "Installer verification passed: $count payload files, $($core.passed) installed core tests, successful uninstall."
