# Builds BitTownViewer.exe with the C# compiler of the .NET SDK. The program runs on the .NET Framework 4.8 that is part of Windows.
param([string]$Out = (Join-Path (Split-Path $PSScriptRoot) 'BitTownViewer.exe'))
$ErrorActionPreference = 'Stop'
$csc = Get-ChildItem "$env:ProgramFiles\dotnet\sdk\*\Roslyn\bincore\csc.dll" | Sort-Object FullName | Select-Object -Last 1
if (-not $csc) { throw 'The .NET SDK (6 or newer) is needed to build.' }
$fw = "$env:windir\Microsoft.NET\Framework64\v4.0.30319"

# icon: the AGL mark with a thin outline on a transparent background, drawn here so the source needs no binary files.
# Sizes below 48 show the emblem without the letters.
Add-Type -AssemblyName System.Drawing
$ico = Join-Path $env:TEMP 'bittownviewer.ico'
$navy = [Drawing.Color]::FromArgb(6, 20, 46); $white = [Drawing.Color]::FromArgb(238, 241, 245); $red = [Drawing.Color]::FromArgb(196, 0, 6)
$emblem = @(
    @($white, @(0, 0, 660, 0, 660, 335, 520, 335, 520, 145, 0, 145)),
    @($red, @(0, 175, 140, 175, 140, 365, 660, 365, 660, 530, 0, 530)))
$letters = @(
    @($white, @(20, 568, 210, 568, 230, 588, 230, 1113, 150, 1113, 150, 908, 80, 908, 80, 1113, 0, 1113, 0, 588), @(80, 636, 150, 636, 150, 828, 80, 828)),
    @($white, @(278, 568, 450, 568, 470, 588, 470, 800, 394, 800, 394, 640, 338, 640, 338, 1030, 394, 1030, 394, 918, 372, 918, 372, 848, 470, 848, 470, 1093, 450, 1113, 278, 1113, 258, 1093, 258, 588)),
    @($white, @(498, 568, 578, 568, 578, 1018, 660, 1018, 660, 1113, 498, 1113)))
$pngs = foreach ($s in 16, 24, 32, 48, 64, 256) {
    $b = New-Object Drawing.Bitmap $s, $s
    $g = [Drawing.Graphics]::FromImage($b)
    $g.PixelOffsetMode = 'Half'
    $small = $s -lt 48
    if ($small) { $shapes = $emblem; $h = 530; $line = 1; $k = ($s - 2) / 660 }
    else { $shapes = $emblem + $letters; $h = 1113; $line = [Math]::Max(1, $s / 64); $k = ($s - 2 * $line) / $h; $g.SmoothingMode = 'AntiAlias' }
    $x0 = ($s - 660 * $k) / 2; $y0 = ($s - $h * $k) / 2
    $paths = foreach ($shape in $shapes) {
        $path = New-Object Drawing.Drawing2D.GraphicsPath
        for ($n = 1; $n -lt $shape.Count; $n++) {
            $v = $shape[$n]
            $path.AddPolygon([Drawing.PointF[]]@(for ($i = 0; $i -lt $v.Count; $i += 2) {
                $x = $x0 + $v[$i] * $k; $y = $y0 + $v[$i + 1] * $k
                if ($small) { $x = [Math]::Round($x); $y = [Math]::Round($y) }          # whole pixels keep the small sizes sharp
                New-Object Drawing.PointF $x, $y
            }))
        }
        , @($shape[0], $path)
    }
    $pen = New-Object Drawing.Pen $navy, (2 * $line)                                    # the inner half is painted over
    foreach ($p in $paths) { $g.DrawPath($pen, $p[1]) }
    foreach ($p in $paths) { $g.FillPath((New-Object Drawing.SolidBrush $p[0]), $p[1]) }
    $g.Dispose()
    $m = New-Object IO.MemoryStream
    $b.Save($m, [Drawing.Imaging.ImageFormat]::Png)
    , @($s, $m.ToArray())
}
$w = New-Object IO.BinaryWriter ([IO.File]::Create($ico))
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$pngs.Count)
$at = 6 + 16 * $pngs.Count
foreach ($p in $pngs) {
    $w.Write([byte]($p[0] % 256)); $w.Write([byte]($p[0] % 256)); $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$p[1].Length); $w.Write([uint32]$at)
    $at += $p[1].Length
}
foreach ($p in $pngs) { $w.Write([byte[]]$p[1]) }
$w.Close()

$refs = 'mscorlib', 'System', 'System.Core', 'System.Drawing', 'System.Windows.Forms' | ForEach-Object { "/reference:$fw\$_.dll" }
& dotnet exec $csc.FullName /nologo /noconfig /nostdlib+ /target:winexe /platform:anycpu /optimize+ /debug- /langversion:10 /warn:4 /deterministic `
    "/out:$Out" "/win32icon:$ico" "/win32manifest:$PSScriptRoot\app.manifest" @refs (Get-ChildItem "$PSScriptRoot\*.cs").FullName
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
Remove-Item $ico
Get-Item $Out | Select-Object Name, Length
