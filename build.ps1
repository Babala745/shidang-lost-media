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
$ico = Join-Path $tmp 'app.ico'
if (-not (Test-Path $ico)) {
  Add-Type -AssemblyName System.Drawing
  $bmp = New-Object Drawing.Bitmap 256, 256
  $g = [Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
  $g.Clear([Drawing.Color]::Transparent)

  $path = New-Object Drawing.Drawing2D.GraphicsPath
  $r = 56; $w = 256; $h = 256
  $path.AddArc(0, 0, $r, $r, 180, 90)
  $path.AddArc($w - $r, 0, $r, $r, 270, 90)
  $path.AddArc($w - $r, $h - $r, $r, $r, 0, 90)
  $path.AddArc(0, $h - $r, $r, $r, 90, 90)
  $path.CloseFigure()
  $brush = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(178, 58, 38))
  $g.FillPath($brush, $path)

  $font = New-Object Drawing.Font('Microsoft YaHei', 130, [Drawing.FontStyle]::Bold, [Drawing.GraphicsUnit]::Pixel)
  $fmt = New-Object Drawing.StringFormat
  $fmt.Alignment = [Drawing.StringAlignment]::Center
  $fmt.LineAlignment = [Drawing.StringAlignment]::Center
  $g.DrawString([char]0x6863, $font, [Drawing.Brushes]::White, (New-Object Drawing.RectangleF(0, 6, 256, 256)), $fmt)
  $g.Dispose()

  $png = Join-Path $tmp 'app.png'
  $bmp.Save($png, [Drawing.Imaging.ImageFormat]::Png)
  $bmp.Dispose()

  $bytes = [IO.File]::ReadAllBytes($png)
  $ms = New-Object IO.MemoryStream
  $bw = New-Object IO.BinaryWriter($ms)
  $bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]1)
  $bw.Write([Byte]0); $bw.Write([Byte]0); $bw.Write([Byte]0); $bw.Write([Byte]0)
  $bw.Write([UInt16]1); $bw.Write([UInt16]32)
  $bw.Write([UInt32]$bytes.Length); $bw.Write([UInt32]22)
  $bw.Write($bytes); $bw.Flush()
  [IO.File]::WriteAllBytes($ico, $ms.ToArray())
  $bw.Dispose()
}

# ---------- stop running instance ----------
Get-Process ShiDang -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400

# ---------- app ----------
Write-Host 'Compiling ShiDang.exe ...'
$appExe = Join-Path $dist 'ShiDang.exe'
& dotnet $csc -nologo -target:winexe -langversion:7.3 -optimize+ -out:"$appExe" @refs -win32icon:"$ico" -resource:"$src\ui.html",ShiDang.ui.html "$src\IASearch.cs"
if ($LASTEXITCODE -ne 0) { throw 'app build failed' }

# ---------- setup ----------
Write-Host 'Compiling ShiDangSetup.exe ...'
$setupExe = Join-Path $dist 'ShiDangSetup.exe'
& dotnet $csc -nologo -target:winexe -langversion:7.3 -optimize+ -out:"$setupExe" @refs -win32icon:"$ico" -resource:"$appExe",app.bin "$src\Setup.cs"
if ($LASTEXITCODE -ne 0) { throw 'setup build failed' }

$appLen = [math]::Round((Get-Item $appExe).Length / 1KB, 1)
$setLen = [math]::Round((Get-Item $setupExe).Length / 1KB, 1)
Write-Host ''
Write-Host 'Done:'
Write-Host "  $appExe  $appLen KB"
Write-Host "  $setupExe  $setLen KB"
