<#
.SYNOPSIS
    Reproducibly publishes the self-contained Windows x64 MeetingAssistant.exe
    and compiles the zero-manual-runtime Inno Setup 6 installer.
#>
param(
    [string]$DotnetExe = "$env:LOCALAPPDATA\MeetingAssistant\dotnet\dotnet.exe",
    [string]$IsccExe = "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$pubDir = Join-Path $repoRoot 'artifacts\release-v1.0.0-sc\publish'
$redistDir = Join-Path $repoRoot '.tmp\redist'
$vcRedist = Join-Path $redistDir 'vc_redist.x64.exe'

if (-not (Test-Path $DotnetExe)) { $DotnetExe = 'dotnet' }
if (-not (Test-Path $IsccExe)) { $IsccExe = 'C:\Program Files (x86)\Inno Setup 6\ISCC.exe' }
if (-not (Test-Path $IsccExe)) { throw "Inno Setup 6 ISCC.exe not found. Install JRSoftware.InnoSetup." }

New-Item -ItemType Directory -Force -Path $redistDir | Out-Null
if (-not (Test-Path $vcRedist)) {
    Write-Output "Downloading official Microsoft VC++ 2015-2022 Redistributable (x64)..."
    curl.exe -L --fail --silent --show-error -o $vcRedist 'https://aka.ms/vs/17/release/vc_redist.x64.exe'
    if ($LASTEXITCODE -ne 0) { throw "Failed to download vc_redist.x64.exe" }
}
$sig = Get-AuthenticodeSignature -FilePath $vcRedist
if ($sig.Status -ne 'Valid') { throw "vc_redist.x64.exe Authenticode signature invalid: $($sig.Status)" }

if (Test-Path $pubDir) { Remove-Item -Recurse -Force $pubDir }
& $DotnetExe publish (Join-Path $repoRoot 'src\MeetingAssistant.Wpf\MeetingAssistant.Wpf.csproj') `
    -c Release -r win-x64 --self-contained true -p:PublishTrimmed=false -p:PublishSingleFile=false -o $pubDir
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

& $IsccExe (Join-Path $PSScriptRoot 'MeetingAssistant.iss')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$installer = Join-Path $repoRoot 'artifacts\release-v1.0.0-sc\MeetingAssistant-Setup-1.0.0-win-x64.exe'
$fi = Get-Item $installer
$sha = (Get-FileHash -Algorithm SHA256 -Path $installer).Hash.ToLowerInvariant()
Write-Output "Built: $($fi.FullName) | $($fi.Length) bytes | SHA-256: $sha"
