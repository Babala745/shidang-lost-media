# ShiDang build script (.NET Framework 4.8 + Roslyn from .NET SDK, no third-party deps)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$src  = Join-Path $root 'src'
$dist = Join-Path $root 'dist'
$tmp  = Join-Path $root 'tmp'
New-Item -ItemType Directory -Force -Path $dist, $tmp | Out-Null

$fw  = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$sdk = Get-ChildItem 'C:\Program Files\dotnet\sdk' -Directory | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
$csc = Join-Path $sdk.FullName 'Roslyn\bincore\csc.dll'
if (-not (Test-Path $csc)) { throw "Roslyn compiler not found: $csc" }

$refs = @(
  "$fw\mscorlib.dll", "$fw\System.dll", "$fw\System.Core.dll",
  "$fw\System.Web.Extensions.dll", "$fw\System.Net.Http.dll", "$fw\System.Security.dll",
  "$fw\System.Drawing.dll", "$fw\System.Windows.Forms.dll", "$fw\Microsoft.VisualBasic.dll"
) | ForEach-Object { "-r:`"$_`"" }

# ---------- icon ----------
# 深紫 → 墨青 渐变底 + 荧光青柠/水蓝 回溯环 + 米白「档」；多尺寸原生绘制打包进 ICO
$ico = Join-Path $tmp 'app.ico'
if (-not (Test-Path $ico)) {
  Add-Type -AssemblyName System.Drawing

  function New-IconBitmap([int]$Sz) {
    $S = [double]$Sz
    function P([double]$x, [double]$y) { return (New-Object Drawing.PointF ($x * $S / 256.0), ($y * $S / 256.0)) }
    $bmp = New-Object Drawing.Bitmap $Sz, $Sz, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.TextRenderingHint = [Drawing.Text.TextRenderingHint]::AntiAlias
    $g.Clear([Drawing.Color]::Transparent)

    $sq = New-Object Drawing.Drawing2D.GraphicsPath
    $r = [single](64.0 * $S / 256)
    $sq.AddArc(0, 0, $r, $r, 180, 90)
    $sq.AddArc([single]($Sz - $r), 0, $r, $r, 270, 90)
    $sq.AddArc([single]($Sz - $r), [single]($Sz - $r), $r, $r, 0, 90)
    $sq.AddArc(0, [single]($Sz - $r), $r, $r, 90, 90)
    $sq.CloseFigure()
    $bg = New-Object Drawing.Drawing2D.LinearGradientBrush (P 0 0), (P 256 256), ([Drawing.Color]::FromArgb(255, 43, 19, 102)), ([Drawing.Color]::FromArgb(255, 10, 59, 63))
    $g.FillPath($bg, $sq)

    $g.SetClip($sq)
    $hl = New-Object Drawing.Drawing2D.GraphicsPath
    $hl.AddEllipse([single](-0.35 * $S), [single](-0.35 * $S), [single](1.1 * $S), [single](1.1 * $S))
    $pb = New-Object Drawing.Drawing2D.PathGradientBrush $hl
    $pb.CenterColor = [Drawing.Color]::FromArgb(38, 255, 255, 255)
    $pb.SurroundColors = @([Drawing.Color]::FromArgb(0, 255, 255, 255))
    $g.FillPath($pb, $hl)
    $g.ResetClip()

    $cx = 128.0; $cy = 122.0; $rad = 76.0; $thick = 24.0
    $ringRect = New-Object Drawing.RectangleF ([single](($cx - $rad) * $S / 256)), ([single](($cy - $rad) * $S / 256)), ([single](2 * $rad * $S / 256)), ([single](2 * $rad * $S / 256))
    $ringPath = New-Object Drawing.Drawing2D.GraphicsPath
    $ringPath.AddArc($ringRect, [single]-40, [single]300)
    $pen = New-Object Drawing.Pen ([Drawing.Color]::FromArgb(255, 203, 255, 62)), ([single]($thick * $S / 256))
    $pen.StartCap = [Drawing.Drawing2D.LineCap]::Round
    $pen.EndCap = [Drawing.Drawing2D.LineCap]::Round
    $penBrush2 = New-Object Drawing.Drawing2D.LinearGradientBrush (P 30 20), (P 236 230), ([Drawing.Color]::FromArgb(255, 203, 255, 62)), ([Drawing.Color]::FromArgb(255, 53, 240, 208))
    $pen.Brush = $penBrush2
    $g.DrawPath($pen, $ringPath)

    $endDeg = 260.0
    $er = $endDeg * [Math]::PI / 180.0
    $ex = $cx + $rad * [Math]::Cos($er); $ey = $cy + $rad * [Math]::Sin($er)
    $tx = -[Math]::Sin($er); $ty = [Math]::Cos($er)
    $nx = -$ty; $ny = $tx
    $alen = 30.0; $aw = 20.0
    $ab = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 53, 240, 208))
    $g.FillPolygon($ab, @((P ($ex + $tx * $alen) ($ey + $ty * $alen)), (P ($ex - $nx * $aw) ($ey - $ny * $aw)), (P ($ex + $nx * $aw) ($ey + $ny * $aw))))

    $font = New-Object Drawing.Font 'Microsoft YaHei', ([single](112 * $S / 256)), ([Drawing.FontStyle]::Bold), ([Drawing.GraphicsUnit]::Pixel)
    $fmt = New-Object Drawing.StringFormat
    $fmt.Alignment = [Drawing.StringAlignment]::Center
    $fmt.LineAlignment = [Drawing.StringAlignment]::Center
    $shadow = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(90, 0, 0, 0))
    $g.DrawString([char]0x6863, $font, $shadow, (New-Object Drawing.RectangleF ([single](3 * $S / 256)), ([single](1 * $S / 256)), ([single]$S), ([single]$S)), $fmt)
    $txt = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 246, 242, 231))
    $g.DrawString([char]0x6863, $font, $txt, (New-Object Drawing.RectangleF 0, ([single](-2 * $S / 256)), ([single]$S), ([single]$S)), $fmt)
    $g.Dispose()
    return $bmp
  }

  $sizes = @(256, 128, 64, 48, 32, 16)
  $pngs = @()
  foreach ($s in $sizes) {
    $bmp = New-IconBitmap $s
    $ms = New-Object IO.MemoryStream
    $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png)
    $pngs += ,$ms.ToArray()
    $ms.Dispose()
    $bmp.Dispose()
  }
  $ms = New-Object IO.MemoryStream
  $bw = New-Object IO.BinaryWriter($ms)
  $bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$sizes.Count)
  $offset = 6 + 16 * $sizes.Count
  for ($i = 0; $i -lt $sizes.Count; $i++) {
    $szB = [Byte]$(if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] })
    $bw.Write($szB); $bw.Write($szB)
    $bw.Write([Byte]0); $bw.Write([Byte]0)
    $bw.Write([UInt16]1); $bw.Write([UInt16]32)
    $bw.Write([UInt32]$pngs[$i].Length); $bw.Write([UInt32]$offset)
    $offset += $pngs[$i].Length
  }
  foreach ($d in $pngs) { $bw.Write($d) }
  $bw.Flush()
  [IO.File]::WriteAllBytes($ico, $ms.ToArray())
  $bw.Dispose()
}

# ---------- stop running instance ----------
Get-Process ShiDang -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400

# ---------- app ----------
Write-Host 'Compiling ShiDang.exe ...'
$appExe = Join-Path $dist 'ShiDang.exe'
# Day2: collect sources by directory so module splits (src\Core etc.) need no build change.
# Exclude setup entry Setup.cs, *.bak-* backups, scratch dirs and the linux/ tree; sort for reproducible order.
$appSourceFiles = @(Get-ChildItem -Path $src -Recurse -Filter '*.cs' |
  Where-Object { $_.Name -ne 'Setup.cs' -and $_.Name -notlike '*.bak*' -and $_.FullName -notmatch '\\(linux|tmp|obj|bin)\\' } |
  Sort-Object FullName)
if ($appSourceFiles.Count -lt 2) { throw "app sources not found: $src" }
$appSources = @($appSourceFiles | ForEach-Object { '"{0}"' -f $_.FullName })
Write-Host ("  sources ({0}): {1}" -f $appSourceFiles.Count, (($appSourceFiles | ForEach-Object { $_.Name }) -join ', '))
& dotnet $csc -nologo -target:winexe -langversion:7.3 -optimize+ -out:"$appExe" @refs -win32icon:"$ico" -resource:"$src\ui.html",ShiDang.ui.html @appSources
if ($LASTEXITCODE -ne 0) { throw 'app build failed' }

# ---------- setup ----------
Write-Host 'Compiling ShiDangSetup.exe ...'
$setupExe = Join-Path $dist 'ShiDangSetup.exe'
$ytdlpArgs = @()
$vendorYtdlp = Join-Path $PSScriptRoot 'vendor\yt-dlp.exe'
if (Test-Path $vendorYtdlp) {
  $ytdlpArgs = @("-resource:""$vendorYtdlp"",ytdlp.bin")
  Write-Host '  bundling vendor\yt-dlp.exe -> ytdlp.bin'
} else {
  Write-Host '  WARN: vendor\yt-dlp.exe not found; setup will not bundle yt-dlp (download from https://github.com/yt-dlp/yt-dlp/releases)'
}
& dotnet $csc -nologo -target:winexe -langversion:7.3 -optimize+ -out:"$setupExe" @refs -win32icon:"$ico" -resource:"$appExe",app.bin @ytdlpArgs "$src\Setup.cs"
if ($LASTEXITCODE -ne 0) { throw 'setup build failed' }

$appLen = [math]::Round((Get-Item $appExe).Length / 1KB, 1)
$setLen = [math]::Round((Get-Item $setupExe).Length / 1KB, 1)
Write-Host ''
Write-Host 'Done:'
Write-Host "  $appExe  $appLen KB"
Write-Host "  $setupExe  $setLen KB"
