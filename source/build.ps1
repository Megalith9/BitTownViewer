# Builds BitTownViewer.exe with the C# compiler of the .NET SDK. The program runs on the .NET Framework 4.8 that is part of Windows.
param([string]$Out = (Join-Path (Split-Path $PSScriptRoot) 'BitTownViewer.exe'))
$ErrorActionPreference = 'Stop'
$csc = Get-ChildItem "$env:ProgramFiles\dotnet\sdk\*\Roslyn\bincore\csc.dll" | Sort-Object FullName | Select-Object -Last 1
if (-not $csc) { throw 'The .NET SDK (6 or newer) is needed to build.' }
$fw = "$env:windir\Microsoft.NET\Framework64\v4.0.30319"

# icon: a small delta wing, drawn here so the source needs no binary files
Add-Type -AssemblyName System.Drawing
$ico = Join-Path $env:TEMP 'bittownviewer.ico'
$pngs = foreach ($s in 16, 24, 32, 48, 64, 256) {
    $b = New-Object Drawing.Bitmap $s, $s
    $g = [Drawing.Graphics]::FromImage($b)
    $g.SmoothingMode = 'AntiAlias'
    $k = $s / 32.0
    $pt = { param($v) , [Drawing.PointF[]]@(for ($i = 0; $i -lt $v.Count; $i += 2) { New-Object Drawing.PointF ($v[$i] * $k), ($v[$i + 1] * $k) }) }
    $g.FillEllipse((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(38, 50, 62))), 0, 0, $s - 1, $s - 1)
    $g.FillPolygon((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(242, 163, 58))), (& $pt @(16, 3, 28, 23, 16, 19, 4, 23)))
    $g.FillPolygon((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 226, 180))), (& $pt @(16, 3, 19, 24, 16, 28, 13, 24)))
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
