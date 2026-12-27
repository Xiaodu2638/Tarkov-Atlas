<#
    Tarkov Atlas build script.

    Publishes a self-contained win-x64 build into dist\TarkovAtlas-win-x64 and
    prints the EXE path. NativeAOT is attempted first; if the ILCompiler step
    fails it retries without AOT so the output folder is always runnable.
#>
param(
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64",
    [string]$OutputRoot = "",
    [switch]$NoAot
)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutputRoot)) { $OutputRoot = Join-Path $root "dist" }

$project = Join-Path $root "TarkovAtlas\TarkovAtlas.csproj"
$target  = Join-Path $OutputRoot "TarkovAtlas-$Runtime"

$env:NUGET_PACKAGES = Join-Path $root ".nuget-packages"
$env:DOTNET_CLI_HOME = Join-Path $root ".dotnet-home"
$env:AVALONIA_TELEMETRY_OPTOUT = "1"
# keep dotnet/MSBuild scratch inside the repo instead of %TEMP%
$env:TEMP = Join-Path $root ".tmp"
$env:TMP = $env:TEMP
New-Item -ItemType Directory -Force -Path $env:TEMP | Out-Null

function Invoke-Publish([bool]$aot) {
    $staging = Join-Path $root ("obj\_publish_" + $(if ($aot) { "aot" } else { "nonaot" }))
    Remove-Item $staging -Recurse -Force -ErrorAction SilentlyContinue
    $publishArgs = @(
        "publish", $project,
        "-c", $Configuration,
        "-r", $Runtime,
        "--self-contained", "true",
        "--nologo",
        "-p:PublishDir=$staging\"
    )
    if (-not $aot) { $publishArgs += @("-p:PublishAot=false", "-p:PublishTrimmed=false") }
    Write-Host "  publishing (AOT=$aot) ..." -ForegroundColor DarkGray
    & dotnet @publishArgs | Out-Null
    $ok = ($LASTEXITCODE -eq 0)
    # A successful AOT publish has no CoreCLR runtime beside the exe. If it is
    # there, MSBuild quietly produced a self-contained build; treat it as a
    # failed AOT attempt instead of shipping it as "native".
    if ($aot -and $ok -and (Test-Path (Join-Path $staging "coreclr.dll"))) {
        $ok = $false
    }
    return @{ Ok = $ok; Dir = $staging; Aot = $aot }
}

Write-Host "Tarkov Atlas publish" -ForegroundColor Cyan
Write-Host "  project: $project"

$result = $null
if (-not $NoAot) {
    $result = Invoke-Publish $true
    if (-not $result.Ok) {
        Write-Host "  NativeAOT failed, retrying as self-contained (no AOT)" -ForegroundColor Yellow
        $result = $null
    }
}
if ($null -eq $result) { $result = Invoke-Publish $false }
if (-not $result.Ok) { throw "dotnet publish failed" }

if (Test-Path $target) { Remove-Item $target -Recurse -Force }
New-Item -ItemType Directory -Force -Path $target | Out-Null
Get-ChildItem $result.Dir -File | Where-Object { $_.Extension -ne ".pdb" } |
    Copy-Item -Destination $target -Force
# docs/ holds repository screenshots, not runtime data.
Copy-Item (Join-Path $result.Dir "Assets") $target -Recurse -Force
# The licence and third-party notice must travel with the binary: the map art is
# CC BY-NC-SA 4.0 and attribution is a condition of redistribution.
foreach ($doc in @("LICENSE", "THIRD-PARTY-NOTICES.md")) {
    $src = Join-Path $root $doc
    if (Test-Path $src) { Copy-Item $src $target -Force }
}

$exe = Join-Path $target "TarkovAtlas.exe"
$required = @(
    "Assets\quests.json",
    "Assets\maps\mapdata.json",
    "Assets\maps\hazards.json",
    "Assets\maps\layers\index.json",
    "Assets\maps\site-markers.json",
    # Guide pictures live in a content-addressed store; without the index the
    # app still starts but every 任务地点图 button silently disables.
    "Assets\guides\index.json"
)
$missing = @($required | Where-Object { -not (Test-Path (Join-Path $target $_)) })
if (-not (Test-Path $exe)) { throw "publish produced no EXE in $target" }
if ($missing.Count -gt 0) { throw ("missing assets in output: " + ($missing -join ", ")) }

# The guide store must also carry its blobs: an index whose files are absent
# looks fine from the file list above and fails only when a player clicks a
# task pin, so check the count instead of trusting the folder's existence.
$guideBlobs = @(Get-ChildItem (Join-Path $target "Assets\guides\_blobs") -File -Filter "*.webp" -ErrorAction SilentlyContinue)
if ($guideBlobs.Count -lt 1000) {
    throw ("guide store carries only $($guideBlobs.Count) images; expected >=1000")
}

# The real category markers need both their bundled icons and their photo
# previews. An incomplete copy would leave rows invisible or clicks empty.
$siteIcons = @(Get-ChildItem (Join-Path $target "Assets\mapicons") -File -ErrorAction SilentlyContinue | Where-Object { $_.Extension -eq ".png" -or $_.Extension -eq ".webp" })
if ($siteIcons.Count -lt 48) {
    throw ("site icon bundle carries only $($siteIcons.Count) images; expected >=48")
}
$sitePhotos = @(Get-ChildItem (Join-Path $target "Assets\sitemedia") -File -Filter "*.webp" -ErrorAction SilentlyContinue)
if ($sitePhotos.Count -lt 1330) {
    throw ("photo bundle carries only $($sitePhotos.Count) images; expected >=1330")
}

# Personal state must never ship: the author's task checklist and settings live
# in %APPDATA%, but a stray copy in the publish tree would hand the player
# someone else's progress (and a local screenshots path).
$personal = @(Get-ChildItem $target -Recurse -File -Include "quest-progress*.json","settings.json","crash.log" -ErrorAction SilentlyContinue)
if ($personal.Count -gt 0) {
    throw ("refusing to package personal state: " + (($personal | ForEach-Object { $_.FullName.Substring($target.Length) }) -join ", "))
}

$sizeMb = [Math]::Round((Get-ChildItem $target -Recurse -File | Measure-Object Length -Sum).Sum / 1MB, 1)
$zip = Join-Path $OutputRoot "TarkovAtlas-$Runtime.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $target "*") -DestinationPath $zip -CompressionLevel Optimal

Write-Host ""
Write-Host "Done." -ForegroundColor Green
Write-Host "  folder: $target ($sizeMb MB)"
Write-Host "  mode:   $(if ($result.Aot) { 'NativeAOT (no coreclr.dll)' } else { 'self-contained (no AOT)' })"
Write-Host "  EXE:    $exe" -ForegroundColor Green
