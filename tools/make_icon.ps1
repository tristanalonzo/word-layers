# Draws assets/wordlayers.ico: three stacked word bars on a dark rounded square.
# Run from the repository root:  powershell -ExecutionPolicy Bypass -File tools/make_icon.ps1
Add-Type -AssemblyName System.Drawing

$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = @()
foreach ($s in $sizes) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)

    function RoundRect($x, $y, $w, $h, $r) {
        $p = New-Object System.Drawing.Drawing2D.GraphicsPath
        $d = [Math]::Max(1, 2 * $r)
        $p.AddArc($x, $y, $d, $d, 180, 90)
        $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
        $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
        $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
        $p.CloseFigure()
        return $p
    }

    $u = $s / 16.0
    $bg = RoundRect 0 0 ($s - 0.5) ($s - 0.5) (3.5 * $u)
    $g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 32, 32, 36))), $bg)

    $teal = [System.Drawing.Color]::FromArgb(255, 39, 196, 210)
    $light = [System.Drawing.Color]::FromArgb(255, 230, 230, 232)
    $mid = [System.Drawing.Color]::FromArgb(255, 160, 75, 58)
    # three words, each one step higher and to the right, like layered captions
    $bars = @(
        @(2.5, 10.0, 7.0, $mid),
        @(4.5, 6.75, 8.0, $light),
        @(6.5, 3.5, 7.0, $teal)
    )
    foreach ($b in $bars) {
        $path = RoundRect ($b[0] * $u) ($b[1] * $u) ($b[2] * $u) (2.6 * $u) (0.9 * $u)
        $g.FillPath((New-Object System.Drawing.SolidBrush $b[3]), $path)
    }
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngs += , $ms.ToArray()
    $bmp.Dispose()
}

$out = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter $out
$w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]
    $dim = if ($s -ge 256) { 0 } else { $s }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([UInt16]1); $w.Write([UInt16]32)
    $w.Write([UInt32]$pngs[$i].Length); $w.Write([UInt32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $w.Write($p) }
$w.Flush()
New-Item -ItemType Directory -Force -Path assets | Out-Null
[System.IO.File]::WriteAllBytes((Join-Path (Get-Location) "assets/wordlayers.ico"), $out.ToArray())
[System.IO.File]::WriteAllBytes((Join-Path (Get-Location) "assets/wordlayers-256.png"), $pngs[-1])
Write-Output "assets/wordlayers.ico written ($($sizes -join ', ') px)"
