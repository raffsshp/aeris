[CmdletBinding()]
param([string]$CompilerPath,[switch]$SkipTests)
$ErrorActionPreference='Stop'
$env:DOTNET_CLI_UI_LANGUAGE='en-US'
$root=Split-Path -Parent $PSScriptRoot
$project=Join-Path $root 'src\Aeris\Aeris.csproj'
$projectXml=[xml](Get-Content -LiteralPath $project -Raw)
$version=[string]$projectXml.Project.PropertyGroup.Version
$publishDirectory=Join-Path $root ("dist\Aeris-$version")
& (Join-Path $PSScriptRoot 'Build-Brand.ps1')
& dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o $publishDirectory
if($LASTEXITCODE -ne 0){throw 'Failed to publish Aeris.'}
# Include the licenses distributed with the exact bundled runtime packs.
$runtime=Get-Content -LiteralPath (Join-Path $publishDirectory 'Aeris.runtimeconfig.json') -Raw | ConvertFrom-Json
$assets=Get-Content -LiteralPath (Join-Path $root 'src\Aeris\obj\project.assets.json') -Raw | ConvertFrom-Json
$packageRoot=$assets.packageFolders.PSObject.Properties.Name | Select-Object -First 1
$licenseDirectory=Join-Path $publishDirectory 'licenses'
$null=New-Item -ItemType Directory -Path $licenseDirectory -Force
foreach($framework in $runtime.runtimeOptions.includedFrameworks){
    $package=($framework.name+'.Runtime.win-x64').ToLowerInvariant()
    $directory=Join-Path $packageRoot ($package+'/'+$framework.version)
    foreach($notice in @('LICENSE.TXT','THIRD-PARTY-NOTICES.TXT','THIRDPARTYNOTICES.TXT')){
        $source=Join-Path $directory $notice
        if(Test-Path -LiteralPath $source){Copy-Item -LiteralPath $source -Destination (Join-Path $licenseDirectory ($framework.name+'-'+$notice)) -Force}
    }
}
Copy-Item -LiteralPath (Join-Path $root 'installer\Install-notes.txt') -Destination (Join-Path $publishDirectory 'README.txt') -Force
Copy-Item -LiteralPath (Join-Path $root 'licenses\Hwinfo.SharedMemory.Net-LICENSE.txt') -Destination $licenseDirectory -Force
if(-not $SkipTests){& (Join-Path $root 'tests\Test-Aeris.ps1') -ExecutablePath (Join-Path $publishDirectory 'Aeris.exe')}
if(-not $CompilerPath){$CompilerPath=Join-Path $root '.tools\inno\ISCC.exe'}
if(-not(Test-Path -LiteralPath $CompilerPath)){throw 'Specify -CompilerPath with the ISCC.exe from Inno Setup 6.7 or newer.'}
& $CompilerPath /Qp ("/DAppVersion=$version") (Join-Path $root 'installer\Aeris.iss')
if($LASTEXITCODE -ne 0){throw 'Failed to compile the installer.'}
$setup=Join-Path $root ("dist\Aeris-Setup-$version-x64.exe")
$hash=(Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  Aeris-Setup-$version-x64.exe" | Set-Content -LiteralPath (Join-Path $root 'dist\SHA256SUMS.txt') -Encoding ascii
Write-Output "Installer ready: $setup"
