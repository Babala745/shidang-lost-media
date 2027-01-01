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
  if ($NoBuild) { Fail "-NoBuild 与版本号变更不能同时使用：exe 内版本仍是 $current，而 manifest 会写 $Version，客户端会陷入更新循环" }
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

# ---- manifest notes: 纯文本、最多 4 行，不带 Markdown 符号（客户端直接显示） ----
$mn = @()
foreach ($ln in ($Notes -split "`r?`n")) {
  $t = $ln.Trim()
  if (-not $t) { continue }
  if ($t -match '^#{1,6}\s') { continue }
  $t = $t -replace '^\s*[-*+]\s+', ''
  $t = $t -replace '\*\*|__|`', ''
  $t = $t.Trim()
  if ($t) { $mn += $t }
  if ($mn.Count -ge 4) { break }
}
if ($mn.Count -eq 0) { $mn = @("ShiDang $Version") }
$manifestNotes = $mn -join "`n"

# ---- proxy for git & curl ----
$proxyArgs = @()
$curlProxy = @()
$ie = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings' -ErrorAction SilentlyContinue
if ($ie -and $ie.ProxyEnable -eq 1 -and $ie.ProxyServer) {
  $p = "$($ie.ProxyServer)"
  if ($p -match 'https?=([^;]+)') { $p = $Matches[1] }
  if ($p -notmatch '^[a-z]+://') { $p = "http://$p" }
  $proxyArgs = @("-c", "http.proxy=$p", "-c", "https.proxy=$p")
  $curlProxy = @("-x", $p)   # CDN 校验的 curl 与 git 走同一代理，否则代理环境下校验恒败
}

if (-not $NoPush) {
  # ---- publish asset FIRST ----
  Info "publishing release $tag"
  $notesPath = Join-Path $env:TEMP ("sdnotes_" + [guid]::NewGuid().ToString("N") + ".md")
  [IO.File]::WriteAllText($notesPath, $Notes, (New-Object Text.UTF8Encoding($false)))
  & gh release view $tag *>$null
  if ($LASTEXITCODE -eq 0) {
    & gh release upload $tag $setup --clobber 2>&1 | ForEach-Object { "   $_" }
  } else {
    & gh release create $tag $setup --title "ShiDang v$Version" --notes-file $notesPath 2>&1 | ForEach-Object { "   $_" }
  }
  if ($LASTEXITCODE -ne 0) { Fail "gh release failed" }

  # ---- wait until the CDN actually serves these bytes ----
  # Publishing the manifest before the asset settles makes clients download stale
  # bytes and fail the sha256 check, so verify first and only then flip the manifest.
  Info "verifying published asset (CDN warm-up)"
  $verified = $false
  for ($i = 1; $i -le 12; $i++) {
    $probe = Join-Path $env:TEMP ("sdverify_" + [guid]::NewGuid().ToString("N") + ".exe")
    & curl.exe -s -L @curlProxy -o $probe $url
    if (Test-Path $probe) {
      $got = (Get-FileHash $probe -Algorithm SHA256).Hash.ToLowerInvariant()
      Remove-Item $probe -Force -ErrorAction SilentlyContinue
      if ($got -eq $sha) { $verified = $true; break }
      Write-Host ("   try {0}: CDN still serving {1}" -f $i, $got.Substring(0, 12))
    }
    Start-Sleep -Seconds 5
  }
  if (-not $verified) {
    Fail "asset not propagated after 60s; manifest left untouched (rerun later with -NoBuild)"
  }
  Info "asset verified"

  # ---- manifest AFTER asset is live ----
  $updDir = Join-Path $root "update"
  New-Item -ItemType Directory -Force -Path $updDir | Out-Null
  $obj = [ordered]@{ version = $Version; url = $url; notes = $manifestNotes; sha256 = $sha }
  $json = ($obj | ConvertTo-Json -Depth 4) + "`n"
  [IO.File]::WriteAllText((Join-Path $updDir "latest.json"), $json, (New-Object Text.UTF8Encoding($false)))
  Info "wrote update\latest.json"

  & git add -A *>$null
  & git commit -m "release v$Version" *>$null
  if ($LASTEXITCODE -ne 0) { Info "git commit 无改动或失败（若失败请检查后再 push）" }

  Info "pushing"
  & git @proxyArgs push 2>&1 | ForEach-Object { "   $_" }
  if ($LASTEXITCODE -ne 0) {
    Fail "git push failed (network/proxy). asset is live; manifest is written locally, push it manually."
  }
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
Write-Host "Note: raw.githubusercontent.com caches for 5 minutes; clients may see the" -ForegroundColor Yellow
Write-Host "previous manifest for a few minutes after release." -ForegroundColor Yellow
