# Resizes an icon PNG to the given square sizes with Windows' high-quality (Fant) scaler. Nothing else is changed.
# Used for the .ico frames and the installer's wizard images; see README.md.
#   pwsh make-sizes.ps1 -Source asterism-icon-umbra.png -Sizes 16,24,32 -OutDir out -Prefix asterism
param(
    [Parameter(Mandatory)] [string] $Source,
    [Parameter(Mandatory)] [int[]] $Sizes,
    [Parameter(Mandatory)] [string] $OutDir,
    [Parameter(Mandatory)] [string] $Prefix
)
Add-Type -AssemblyName PresentationCore
$src = (Resolve-Path $Source).Path
New-Item -ItemType Directory -Force $OutDir | Out-Null
foreach ($size in $Sizes) {
    $bmp = New-Object System.Windows.Media.Imaging.BitmapImage
    $bmp.BeginInit()
    $bmp.UriSource = New-Object System.Uri $src
    $bmp.DecodePixelWidth = $size
    $bmp.DecodePixelHeight = $size
    $bmp.CacheOption = [System.Windows.Media.Imaging.BitmapCacheOption]::OnLoad
    $bmp.EndInit()
    $enc = New-Object System.Windows.Media.Imaging.PngBitmapEncoder
    $enc.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($bmp))
    $path = Join-Path (Resolve-Path $OutDir).Path "$Prefix-$size.png"
    $fs = [System.IO.File]::Create($path)
    try { $enc.Save($fs) } finally { $fs.Dispose() }
    "wrote $path"
}
