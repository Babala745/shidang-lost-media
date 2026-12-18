[CmdletBinding()]
param(
  [string]$Version = "",
  [string]$Notes = "",
  [string]$NotesFile = "",
  [switch]$NoBuild,
  [switch]$NoPush
)

$ErrorActionPreference = "Continue"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $root

function Fail($m) { Write-Host "ERROR: $m" -ForegroundColor Red; exit 1 }
function Info($m) { Write-Host "== $m" -ForegroundColor Cyan }

$cs = Join-Path $root "src\IASearch.cs"
if (-not (Test-Path $cs)) { Fail "src\IASearch.cs not found (run from repo root)" }
$txt = [IO.File]::ReadAllText($cs)

# ---- version ----
$m = [regex]::Match($txt, 'AssemblyVersion\("(\d+\.\d+\.\d+)\.\d+"\)')
if (-not $m.Success) { Fail "cannot read AssemblyVersion from src\IASearch.cs" }
$current = $m.Groups[1].Value
if (-not $Version) { $Version = $current }
if ($Version -notmatch '^\d+\.\d+\.\d+$') { Fail "version must look like 1.2.3 (got '$Version')" }

if ($current -ne $Version) {
  Info "bumping version $current -> $Version"
  $v4 = "$($Version).0"
  $txt = $txt -replace 'AssemblyVersion\("\d+\.\d+\.\d+\.\d+"\)', "AssemblyVersion(""$v4"")"
  $txt = $txt -replace 'AssemblyFileVersion\("\d+\.\d+\.\d+\.\d+"\)', "AssemblyFileVersion(""$v4"")"
  [IO.File]::WriteAllText($cs, $txt, (New-Object Text.UTF8Encoding($false)))
}

# ---- build ----
$setup = Join-Path $root "dist\ShiDangSetup.exe"
if (-not $NoBuild) {
  Info "building"
  $t0 = Get-Date
  & powershell -ExecutionPolicy Bypass -File (Join-Path $root "build.ps1")
  if (-not (Test-Path $setup)) { Fail "build produced no dist\ShiDangSetup.exe" }
  if ((Get-Item $setup).LastWriteTime -lt $t0.AddSeconds(-5)) { Fail "dist\ShiDangSetup.exe was not rebuilt" }
}
if (-not (Test-Path $setup)) { Fail "dist\ShiDangSetup.exe missing" }

# ---- hash ----
$sha = (Get-FileHash $setup -Algorithm SHA256).Hash.ToLowerInvariant()
$size = (Get-Item $setup).Length
Info "installer $size bytes  sha256 $sha"

# ---- repo ----
$nwo = (& gh repo view --json nameWithOwner --jq .nameWithOwner 2>$null)
if (-not $nwo) { Fail "gh repo view failed; is the repo created and gh logged in?" }
$nwo = $nwo.Trim()
$tag = "v$Version"
$url = "https://github.com/$nwo/releases/download/$tag/ShiDangSetup.exe"

# ---- notes ----
if ($NotesFile) {
  if (-not (Test-Path $NotesFile)) { Fail "notes file not found: $NotesFile" }
  $Notes = [IO.File]::ReadAllText($NotesFile, [Text.Encoding]::UTF8)
}
if (-not $Notes) { $Notes = "ShiDang $Version" }

# ---- manifest ----
$updDir = Join-Path $root "update"
New-Item -ItemType Directory -Force -Path $updDir | Out-Null
$manifestPath = Join-Path $updDir "latest.json"
$obj = [ordered]@{ version = $Version; url = $url; notes = $Notes; sha256 = $sha }
$json = ($obj | ConvertTo-Json -Depth 4) + "`n"
[IO.File]::WriteAllText($manifestPath, $json, (New-Object Text.UTF8Encoding($false)))
Info "wrote update\latest.json"

# ---- git ----
if (-not $NoPush) {
  & git add -A *>$null
  & git commit -m "release v$Version" *>$null

  $proxyArgs = @()
  $ie = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings' -ErrorAction SilentlyContinue
  if ($ie -and $ie.ProxyEnable -eq 1 -and $ie.ProxyServer) {
    $p = "$($ie.ProxyServer)"
    if ($p -match 'https?=([^;]+)') { $p = $Matches[1] }
    if ($p -notmatch '^[a-z]+://') { $p = "http://$p" }
    $proxyArgs = @("-c", "http.proxy=$p", "-c", "https.proxy=$p")
    Info "push via proxy $p"
  }

  Info "pushing"
  & git @proxyArgs push 2>&1 | ForEach-Object { "   $_" }
  if ($LASTEXITCODE -ne 0) {
    Fail "git push failed (network/proxy). manifest is written locally; push manually then re-run with -NoPush."
  }

  # ---- release ----
  Info "publishing release $tag"
  & gh release view $tag *>$null
  if ($LASTEXITCODE -eq 0) {
    & gh release upload $tag $setup --clobber 2>&1 | ForEach-Object { "   $_" }
  } else {
    & gh release create $tag $setup --title "ShiDang v$Version" --notes $Notes 2>&1 | ForEach-Object { "   $_" }
  }
  if ($LASTEXITCODE -ne 0) { Fail "gh release failed" }
}

# ---- summary ----
$branch = (& git rev-parse --abbrev-ref HEAD).Trim()
$manifestUrl = "https://raw.githubusercontent.com/$nwo/$branch/update/latest.json"
Write-Host ""
Info "done"
Write-Host "  version   $Version"
Write-Host "  installer $url"
Write-Host "  sha256    $sha"
Write-Host "  manifest  $manifestUrl"
Write-Host ""
Write-Host "Set this in %LocalAppData%\ShiDang\config.json :" -ForegroundColor Yellow
Write-Host "  `"updateManifest`": `"$manifestUrl`"" -ForegroundColor Yellow
