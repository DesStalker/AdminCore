#requires -Version 5.1
param([Parameter(Mandatory)][string]$Path)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Drawing
$image=[Drawing.Bitmap]::FromFile((Resolve-Path -LiteralPath $Path).ProviderPath)
try {
    # Locate the widest uninterrupted workspace background, excluding the native window border.
    # This measures the rendered surfaces, even when Avalonia layout grids have no UIA control peer.
    $probe=$image.Width-12
    $background=$image.GetPixel($probe,[int]($image.Height/3)).ToArgb()
    $width=0
    for ($y=65;$y -lt $image.Height-12;$y++) {
        $x=$probe
        while ($x -ge 0 -and $image.GetPixel($x,$y).ToArgb() -eq $background) { $x-- }
        $end=$probe
        while ($end+1 -lt $image.Width -and $image.GetPixel($end+1,$y).ToArgb() -eq $background) { $end++ }
        if ($end-$x -gt $width) { $width=$end-$x; $left=$x+1; $right=$end }
    }
    if ($width -lt $image.Width/2) { throw "Cannot identify the workspace in $Path." }
    # Each filled profile card has a long span of equal surface color inside its two borders.
    $bands=[Collections.Generic.List[object]]::new()
    $lastY=-10
    for ($y=65;$y -lt $image.Height-12;$y++) {
        $a=$left; $b=$right
        while ($a -lt $b -and $image.GetPixel($a,$y).ToArgb() -eq $background) {$a++}
        while ($a -lt $b -and $image.GetPixel($b,$y).ToArgb() -eq $background) {$b--}
        $l=$a-$left; $r=$right-$b
        if ($l -le 3 -or $r -le 3 -or $l -ge $width/3 -or $r -ge $width/3 -or $b-$a -lt 50) {continue}
        $fill=$image.GetPixel($a+4,$y).ToArgb()
        if ($fill -eq $background -or $fill -ne $image.GetPixel($b-4,$y).ToArgb()) {continue}
        if ($y-$lastY -gt 4) { $rows=[Collections.Generic.List[object]]::new(); $bands.Add($rows) }
        $rows.Add([pscustomobject]@{left=$l;right=$r})
        $lastY=$y
    }
    $cards=@(foreach ($band in $bands) {if ($band.Count -ge 20) {$band[[int]($band.Count/2)]}})
    if ($cards.Count -ne 2) {throw "Expected to measure an account card and an appearance card in $Path. Found $($cards.Count)."}
    foreach ($card in $cards) {if ([Math]::Abs($card.left-$card.right) -gt 8) { throw "Profile is off-center in $Path ($($card.left)/$($card.right) pixels)." }}
    [pscustomobject]@{image=[IO.Path]::GetFileName($Path);workspaceWidth=$width;account=$cards[0];appearance=$cards[1]}
} finally { $image.Dispose() }
