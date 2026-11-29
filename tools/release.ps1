# Publishes an update of this fork: every installed Atoll offers it on its own (Services/Updater.cs -> thxplss/dynamic-island-windows).
#   .\tools\release.ps1 -Version 2.2.2 -Notes "What changed"
# Stops at the first failure: failing tests, a broken build or a failed upload publish nothing.
param(
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$Notes
)
$ErrorActionPreference = 'Stop'
$repo = 'thxplss/dynamic-island-windows'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root
$env:DOTNET_ROOT = "$env:LOCALAPPDATA\Microsoft\dotnet"; $env:DOTNET_CLI_TELEMETRY_OPTOUT = 1
$dotnet = "$env:DOTNET_ROOT\dotnet.exe"
$iscc = "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
$gh = "$env:LOCALAPPDATA\Microsoft\WinGet\Links\gh.exe"

if (-not ([version]$Version)) { throw "bad version $Version" }
if (git tag --list "v$Version") { throw "v$Version already exists" }

# the version lives in the project file
$proj = Get-Content DynamicIsland.csproj -Raw
$proj = $proj -replace '<Version>[^<]+</Version>', "<Version>$Version</Version>"
[IO.File]::WriteAllText("$root\DynamicIsland.csproj", $proj, (New-Object Text.UTF8Encoding($false)))

& $dotnet test tests/DynamicIsland.Tests -c Release -nologo
if ($LASTEXITCODE) { throw 'tests failed' }

Remove-Item publish, dist -Recurse -Force -EA 0
& $dotnet publish DynamicIsland.csproj -c Release -r win-x64 --self-contained true -o publish/DynamicIsland -nologo -v q
if ($LASTEXITCODE) { throw 'publish failed' }
& $iscc /Q "/DAppVer=$Version" installer/DynamicIsland.iss
if ($LASTEXITCODE) { throw 'installer failed' }
$setup = "dist\Atoll-$Version-setup.exe"
if (-not (Test-Path $setup)) { throw "no $setup" }

# git and gh write progress and warnings to stderr: judge them by their exit codes, not by that
$ErrorActionPreference = 'Continue'
git add -A
if ($LASTEXITCODE) { throw 'git add failed' }
git commit -q -m "Atoll $Version`n`n$Notes`n`nCo-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>"
git push -q mine HEAD:my-atoll
if ($LASTEXITCODE) { throw 'push failed' }
& $gh release create "v$Version" $setup --repo $repo --target my-atoll --title "Atoll $Version" --notes $Notes
if ($LASTEXITCODE) { throw 'release failed' }
"published v$Version"
