[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$Version,
    [string]$Source,
    [string]$OutputDirectory
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (!$Source) { $Source = Join-Path $root 'artifacts\publish\WinUI3Starter\release_win-x64' }
if (!$OutputDirectory) { $OutputDirectory = Join-Path $root 'artifacts' }
if ($Version -notmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-[0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*)?$') { throw 'Invalid SemVer release version.' }
$sourcePath = (Resolve-Path -LiteralPath $Source).Path
$marker = Get-Content -LiteralPath (Join-Path $sourcePath '.hoyotool-install.json') -Raw -Encoding UTF8 | ConvertFrom-Json
if ($marker.schemaVersion -ne 1 -or $marker.product -ne 'HoYoTool' -or $marker.version -cne $Version -or $marker.runtime -ne 'win-x64' -or
    !(Test-Path -LiteralPath (Join-Path $sourcePath 'WinUI3Starter.exe') -PathType Leaf) -or
    !(Test-Path -LiteralPath (Join-Path $sourcePath 'Updates\install-update.ps1') -PathType Leaf)) {
    throw 'Published executable, installer or version marker does not match the release.'
}
$output = [IO.Path]::GetFullPath($OutputDirectory)
if ($output.StartsWith($sourcePath + '\', [StringComparison]::OrdinalIgnoreCase) -or $output -ieq $sourcePath) { throw 'Archive output must be outside the publish directory.' }
New-Item -ItemType Directory -Path $output -Force | Out-Null
Add-Type -AssemblyName System.IO.Compression.FileSystem
$base = "hoyotool-v$Version-win-x64"
$zip = Join-Path $output "$base.zip"
$nonce = [Guid]::NewGuid().ToString('N')
$temporary = "$zip.$nonce.tmp"
$manifestPath = Join-Path $output "$base.update.json"
$manifestTemp = "$manifestPath.$nonce.tmp"
try {
    [IO.Compression.ZipFile]::CreateFromDirectory($sourcePath, $temporary, [IO.Compression.CompressionLevel]::Optimal, $false)
    $manifest = @{
        schemaVersion = 1; product = 'HoYoTool'; version = $Version; runtime = 'win-x64'
        asset = "$base.zip"; size = (Get-Item -LiteralPath $temporary).Length
        sha256 = (Get-FileHash -LiteralPath $temporary -Algorithm SHA256).Hash.ToLowerInvariant()
    }
    if ($manifest.size -le 0) { throw 'Release archive is empty.' }
    [IO.File]::WriteAllText($manifestTemp, ($manifest | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
    Move-Item -LiteralPath $temporary -Destination $zip -Force
    Move-Item -LiteralPath $manifestTemp -Destination $manifestPath -Force
    Write-Host "Packaged $base.zip ($($manifest.size) bytes), SHA-256 $($manifest.sha256)"
} finally {
    if (Test-Path -LiteralPath $temporary -PathType Leaf) { Remove-Item -LiteralPath $temporary -Force }
    if (Test-Path -LiteralPath $manifestTemp -PathType Leaf) { Remove-Item -LiteralPath $manifestTemp -Force }
}
