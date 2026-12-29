#Requires -Version 7.0
[CmdletBinding()]
param(
    [string]$OutputDirectory = "$PSScriptRoot/../src/KanbanTasker.WinUI/bin/x64/Release/net10.0-windows10.0.19041.0",
    [string]$SourceDirectory = "$PSScriptRoot/.."
)
$ErrorActionPreference = 'Stop'
$root = (Get-Item -LiteralPath $SourceDirectory).FullName
$out = (Get-Item -LiteralPath $OutputDirectory).FullName

foreach ($name in 'LICENSE.txt', 'THIRD_PARTY_NOTICES.md', 'THIRD_PARTY_LICENSES.txt') {
    $source = Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $root $name)
    $shipped = Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $out "Notices/$name")
    if ($source.Hash -ne $shipped.Hash) { throw "Notice differs from the source file: $name" }
}

# Check both loose output and extracted MSIX directories. A loose .appxrecipe
# is an input to the packager and necessarily contains absolute source paths.
if (!(Test-Path -LiteralPath "$out/KanbanTasker.WinUI.dll" -PathType Leaf)) {
    throw 'Expected KanbanTasker.WinUI.dll at the root of the output directory.'
}
if ((Test-Path -LiteralPath "$out/AppxBlockMap.xml") -and
    (Get-ChildItem -LiteralPath $out -Filter '*.appxrecipe' -Recurse -File)) {
    throw 'A package recipe must not ship in the app.'
}
$files = @(Get-ChildItem -LiteralPath $out -File -Filter 'KanbanTasker.*' |
    Where-Object Extension -in '.dll', '.exe', '.pdb')
$markers = @($root, '\Users\', 'Sentry.ProjectDirectory')
foreach ($file in $files) {
    $bytes = [IO.File]::ReadAllBytes($file.FullName)
    # Include ASCII strings and UTF-16 strings on either byte boundary.
    $flat = [Text.Encoding]::UTF8.GetString($bytes).Replace([string][char]0, '').Replace('/', '\')
    foreach ($marker in $markers) {
        if ($flat.Contains($marker, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Build path metadata detected in $($file.Name)."
        }
    }
}
Write-Output "Checked three notice files and $($files.Count) Windows binaries and symbol files."
