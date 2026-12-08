# Build a JwSteel release (Velopack): publish -> pack (full + delta + Setup.exe) -> optional upload.
#
#   tools\release.ps1 -Version 1.2.0 -ServerUrl https://update.example.com
#   tools\release.ps1 -Version 1.2.0 -ServerUrl https://update.example.com -Upload -Token jwu_...
#
# The uploaded version is a draft on the management server; publish it there (beta -> stable).
# This file is ASCII only on purpose: Windows PowerShell 5.1 misreads UTF-8 scripts without a BOM.
param(
    [Parameter(Mandatory = $true)][string]$Version,
    # Management server. It is compiled into JwSteel.exe (update feed and machine check-in).
    [Parameter(Mandatory = $true)][string]$ServerUrl,
    # Upload the packages to the server after packing.
    [switch]$Upload,
    # Upload token (management server > upload tokens). Defaults to the JWSTEEL_UPLOAD_TOKEN environment variable.
    [string]$Token = $env:JWSTEEL_UPLOAD_TOKEN,
    # Optional: a .jww drawing. When given, the published build runs its smoke test before packing.
    [string]$SmokeDrawing = ""
)

$ErrorActionPreference = "Stop"
$PackId = "JwSteelApp"      # must match Update:PackageId on the server; not "JwSteel" (that folder holds user data)
$PackChannel = "stable"     # file-name suffix only; who receives a version is decided on the server
$Root = Split-Path -Parent $PSScriptRoot
$Out = Join-Path $Root "artifacts"
$PublishDir = Join-Path $Out "publish"
$ReleaseDir = Join-Path $Out "releases"
$ServerUrl = $ServerUrl.TrimEnd("/")

function Invoke-Step([string]$Name, [scriptblock]$Action) {
    Write-Host "== $Name" -ForegroundColor Cyan
    & $Action
    if ($LASTEXITCODE -ne 0) { throw "$Name failed (exit code $LASTEXITCODE)" }
}

if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') { throw "Version must look like 1.2.0 or 1.2.0-beta.1" }
if ($Upload -and -not $Token) { throw "-Upload needs -Token (or the JWSTEEL_UPLOAD_TOKEN environment variable)" }

Set-Location $Root
foreach ($dir in @($PublishDir, $ReleaseDir)) {
    if (Test-Path $dir) { Remove-Item -Recurse -Force $dir }
    New-Item -ItemType Directory -Force $dir | Out-Null
}

Invoke-Step "Restore tools" { dotnet tool restore }

Invoke-Step "Publish $Version" {
    dotnet publish src/JwSteel.App/JwSteel.App.csproj -c Release -r win-x64 --self-contained true `
        -p:Version=$Version -p:UpdateServerUrl=$ServerUrl -o $PublishDir -v minimal
}

if ($SmokeDrawing) {
    Invoke-Step "Smoke test" {
        $smokeOut = Join-Path $Out "smoke"
        $p = Start-Process -FilePath (Join-Path $PublishDir "JwSteel.exe") -ArgumentList @("--smoke", "`"$SmokeDrawing`"", "`"$smokeOut`"") -PassThru -Wait
        $global:LASTEXITCODE = $p.ExitCode
    }
}

# The previous full package is needed to build a delta. The beta feed lists every published version.
Write-Host "== Download the previous release (for the delta package)" -ForegroundColor Cyan
dotnet tool run vpk -- download http --url "$ServerUrl/feed/beta" --channel $PackChannel --outputDir $ReleaseDir
if ($LASTEXITCODE -ne 0) {
    Write-Warning "No previous release was downloaded. This is expected for the first release; otherwise there will be no delta package."
    $global:LASTEXITCODE = 0
}

Invoke-Step "Pack" {
    dotnet tool run vpk -- pack --packId $PackId --packVersion $Version --packDir $PublishDir --mainExe JwSteel.exe `
        --packTitle JwSteel --runtime win-x64 --channel $PackChannel --outputDir $ReleaseDir
}

$files = @(
    (Join-Path $ReleaseDir "$PackId-$Version-$PackChannel-full.nupkg"),
    (Join-Path $ReleaseDir "$PackId-$Version-$PackChannel-delta.nupkg"),
    (Join-Path $ReleaseDir "$PackId-$PackChannel-Setup.exe")
) | Where-Object { Test-Path $_ }
Write-Host "Packages:" -ForegroundColor Green
$files | ForEach-Object { "  {0}  ({1:N1} MB)" -f $_, ((Get-Item $_).Length / 1MB) }

if (-not $Upload) {
    Write-Host "Not uploaded. Upload these files on the management server, or run again with -Upload." -ForegroundColor Yellow
    return
}

Invoke-Step "Upload to $ServerUrl" {
    $form = @()
    foreach ($f in $files) { $form += @("-F", "files=@$f") }
    curl.exe --fail-with-body -sS -X POST "$ServerUrl/api/admin/releases" -H "Authorization: Bearer $Token" @form
    Write-Host ""
}
Write-Host "Uploaded as a draft. Publish version $Version on the management server." -ForegroundColor Green
