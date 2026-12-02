[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$project=[xml](Get-Content -LiteralPath (Join-Path $root 'src\Aeris\Aeris.csproj') -Raw)
$version=[string]$project.Project.PropertyGroup.Version
$exe=Join-Path $root ("dist\Aeris-$version\Aeris.exe")
if(-not(Test-Path -LiteralPath $exe)){throw 'Build the release distribution before starting Aeris.'}
# The application requests UAC, then closes the old instance gracefully.
Start-Process -FilePath $exe -ArgumentList '--replace-running' -WindowStyle Hidden
