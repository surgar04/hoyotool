[CmdletBinding()]
param([string]$OutputDirectory)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (!$OutputDirectory) { $OutputDirectory = Join-Path $root 'artifacts\resource-bundle' }
$output = [IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Path $output -Force | Out-Null
Add-Type -AssemblyName System.IO.Compression.FileSystem

# 所有业务资源统一为安装后下载的内容寻址资源包。仅 UI、标题栏、登录验证页面等随程序分发。
$source = Join-Path $root 'src\WinUI3Starter'
$node = Get-Command node.exe -CommandType Application -ErrorAction Stop | Select-Object -First 1
$nodeInfo = & $node.Source -p 'JSON.stringify({version:process.versions.node,architecture:process.arch})' | ConvertFrom-Json
if ($LASTEXITCODE -ne 0 -or $nodeInfo.architecture -ne 'x64' -or $nodeInfo.version -notmatch '^24\.') { throw 'Node.js 24 x64 is required.' }
$runtimeInfo = Join-Path $output 'node-version.json'
[IO.File]::WriteAllText($runtimeInfo, ($nodeInfo | ConvertTo-Json -Compress), [Text.UTF8Encoding]::new($false))

$entries = [Collections.Generic.List[object]]::new()
function Add-ResourceFile([string]$FullName, [string]$Relative) {
    $file = [IO.FileInfo]::new($FullName)
    $stream = $file.OpenRead()
    try { $digest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)).ToLowerInvariant() }
    finally { $stream.Dispose() }
    $entries.Add([pscustomobject]@{ path = $Relative.Replace('\','/'); bytes = $file.Length; source = $file.FullName;
        hash = $digest })
}
function Add-ResourceDirectory([string]$Directory, [string]$Relative) {
    if (!(Test-Path -LiteralPath $Directory -PathType Container)) { throw "Missing resource directory: $Directory" }
    foreach ($file in Get-ChildItem -LiteralPath $Directory -Recurse -File) {
        if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Linked resource: $($file.FullName)" }
        Add-ResourceFile $file.FullName ($Relative + '/' + $file.FullName.Substring($Directory.Length + 1))
    }
}
foreach ($relative in @('Assets/Characters','Assets/PanelMedia','Assets/GameData','PanelEngine')) {
    Add-ResourceDirectory (Join-Path $source $relative) $relative
}
Add-ResourceFile $node.Source 'PanelEngine/runtime/node.exe'
Add-ResourceFile $runtimeInfo 'PanelEngine/runtime/version.json'
$ordered = @($entries | Sort-Object path)
$distinct = @($ordered.path | Sort-Object -Unique)
if ($distinct.Count -ne $ordered.Count) { throw 'Duplicate resource paths.' }
$files = @($ordered | ForEach-Object { [ordered]@{path=$_.path;bytes=$_.bytes;hash=$_.hash} })
$manifestJson = ConvertTo-Json -InputObject $files -Depth 4 -Compress
$revision = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($manifestJson))).ToLowerInvariant()
$archive = Join-Path $output 'hoyotool-resources.zip'
$descriptor = Join-Path $output 'resource-pack.json'
$old = if (Test-Path -LiteralPath $descriptor) { Get-Content -LiteralPath $descriptor -Raw | ConvertFrom-Json } else { $null }
if ($old -and $old.revision -eq $revision -and (Test-Path -LiteralPath $archive) -and
    (Get-Item -LiteralPath $archive).Length -eq $old.size -and (Get-FileHash -LiteralPath $archive).Hash -ieq $old.sha256) {
    Write-Host "Resource pack reused: $($old.tag), $($files.Count) files."
    return
}
$temporary = "$archive.$([Guid]::NewGuid().ToString('N')).tmp"
try {
    $zip = [IO.Compression.ZipFile]::Open($temporary, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($entry in $ordered) {
            $item = $zip.CreateEntry($entry.path, [IO.Compression.CompressionLevel]::Fastest)
            $item.LastWriteTime = [DateTimeOffset]::new(2000,1,1,0,0,0,[TimeSpan]::Zero)
            $inputStream = [IO.File]::OpenRead($entry.source)
            $outputStream = $item.Open()
            try { $inputStream.CopyTo($outputStream) } finally { $outputStream.Dispose(); $inputStream.Dispose() }
        }
    } finally { $zip.Dispose() }
    $sha = (Get-FileHash -LiteralPath $temporary -Algorithm SHA256).Hash.ToLowerInvariant()
    $metadata = [ordered]@{
        schemaVersion=1; product='HoYoTool'; revision=$revision; tag="resources-$($sha.Substring(0,24))"
        asset='hoyotool-resources.zip'; size=(Get-Item -LiteralPath $temporary).Length; sha256=$sha
        files=$files
    }
    Move-Item -LiteralPath $temporary -Destination $archive -Force
    [IO.File]::WriteAllText($descriptor, (ConvertTo-Json -InputObject $metadata -Depth 5 -Compress), [Text.UTF8Encoding]::new($false))
    Write-Host "Resource pack: $($metadata.tag), $($files.Count) files, $($metadata.size) bytes."
} finally {
    if (Test-Path -LiteralPath $temporary -PathType Leaf) { Remove-Item -LiteralPath $temporary -Force }
}
