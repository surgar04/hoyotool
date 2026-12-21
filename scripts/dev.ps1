[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [ValidateSet('Restore', 'Build', 'Run', 'Publish', 'UpdateLock', 'TestUpdates')]
    [string]$Task = 'Build',

    [ValidateSet('Debug', 'Release')]
    [string]$Configuration,

    [string]$DotNetPath = 'D:\CSharp\dotnet-x64\dotnet.exe'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Assert-DrivePath([string]$Path) {
    $fullPath = [IO.Path]::GetFullPath($Path)
    if ([IO.Path]::GetPathRoot($fullPath) -ine 'D:\') {
        throw "Expected a path on D:, got '$fullPath'."
    }

    $current = $fullPath
    while ($current -and $current -ine 'D:\') {
        if (Test-Path -LiteralPath $current) {
            $item = Get-Item -LiteralPath $current -Force
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw "Reparse points are not supported for project storage: '$current'."
            }
        }

        $current = [IO.Path]::GetDirectoryName($current)
    }
}

function Invoke-DotNet([string[]]$Arguments) {
    & $dotnetExe @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet $($Arguments[0]) exited with code $LASTEXITCODE."
    }
}

function Install-ResourceDescriptor([string]$Path) {
    # 增量构建可保留旧版内容；仅清理当前项目的明确业务资源目录，避免旧素材进入精简包。
    Assert-DrivePath $Path
    $outputRoot = [IO.Path]::GetFullPath($Path).TrimEnd('\')
    foreach ($relative in @('Assets\Characters','Assets\PanelMedia','Assets\GameData','Assets\Map','Assets\MapRecognition','Assets\Wallpapers','Assets\Wiki','Assets\Settings','PanelEngine')) {
        $candidate = [IO.Path]::GetFullPath((Join-Path $outputRoot $relative))
        if (!$candidate.StartsWith($outputRoot + '\', [StringComparison]::OrdinalIgnoreCase)) { throw "Invalid output path: $candidate" }
        if (Test-Path -LiteralPath $candidate -PathType Container) {
            Assert-DrivePath $candidate
            $resolved = (Resolve-Path -LiteralPath $candidate).Path
            if (!$resolved.StartsWith($outputRoot + '\', [StringComparison]::OrdinalIgnoreCase)) { throw "Invalid resource output: $resolved" }
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
    foreach ($relative in @('Assets\resource-manifest.json','Assets\Home\ZenlessNames.json')) {
        $candidate = Join-Path $outputRoot $relative
        if (Test-Path -LiteralPath $candidate -PathType Leaf) { Remove-Item -LiteralPath $candidate -Force }
    }
    Copy-Item -LiteralPath (Join-Path $artifacts 'resource-bundle\resource-pack.json') -Destination (Join-Path $Path 'Assets\resource-pack.json') -Force
}
$root = Split-Path -Parent $PSScriptRoot
$dotnetExe = [IO.Path]::GetFullPath($DotNetPath)
Assert-DrivePath $root
Assert-DrivePath $dotnetExe
if (-not (Test-Path -LiteralPath $dotnetExe -PathType Leaf)) {
    throw "A .NET SDK on D: is required. Pass -DotNetPath to select it. Tried '$dotnetExe'."
}

$solution = Join-Path $root 'WinUI3Starter.slnx'
$project = Join-Path $root 'src\WinUI3Starter\WinUI3Starter.csproj'
$configFile = Join-Path $root 'NuGet.Config'
$local = Join-Path $root '.local'
$artifacts = Join-Path $root 'artifacts'
$publishDir = Join-Path $artifacts 'publish\WinUI3Starter\release_win-x64'
$storage = @{
    DOTNET_CLI_HOME = Join-Path $local 'dotnet'
    DOTNET_BUNDLE_EXTRACT_BASE_DIR = Join-Path $local 'bundle'
    APPDATA = Join-Path $local 'profile\roaming'
    LOCALAPPDATA = Join-Path $local 'profile\local'
    NUGET_PACKAGES = Join-Path $local 'nuget\packages'
    NUGET_HTTP_CACHE_PATH = Join-Path $local 'nuget\http-cache'
    NUGET_PLUGINS_CACHE_PATH = Join-Path $local 'nuget\plugins-cache'
    NUGET_SCRATCH = Join-Path $local 'nuget\scratch'
    TEMP = Join-Path $local 'temp'
    TMP = Join-Path $local 'temp'
}

foreach ($path in @($solution, $project, $configFile, $publishDir, (Join-Path $artifacts 'bin'), (Join-Path $artifacts 'obj')) + @($storage.Values)) {
    Assert-DrivePath $path
}

foreach ($path in ($storage.Values | Sort-Object -Unique)) {
    New-Item -ItemType Directory -Path $path -Force | Out-Null
}

$environment = $storage + @{
    DOTNET_ROOT = Split-Path -Parent $dotnetExe
    DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = 'true'
    MSBUILDDISABLENODEREUSE = '1'
}
$previous = @{}
Push-Location -LiteralPath $root

try {
    foreach ($name in $environment.Keys) {
        $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
        [Environment]::SetEnvironmentVariable($name, $environment[$name], 'Process')
    }

    if (-not $Configuration) {
        $Configuration = if ($Task -eq 'Publish') { 'Release' } else { 'Debug' }
    }

    $restore = @('restore', $solution, '--configfile', $configFile, '--disable-build-servers')
    if ($Task -eq 'UpdateLock') {
        Invoke-DotNet ($restore + @('--force-evaluate', '-p:RestoreLockedMode=false'))
        return
    }

    Invoke-DotNet ($restore + '--locked-mode')
    if ($Task -in @('Build','Run','Publish')) { & (Join-Path $root 'scripts\package-resources.ps1') }
    switch ($Task) {
        'Build' {
            Invoke-DotNet @('build', $solution, '-c', $Configuration, '--no-restore', '--disable-build-servers')
            Install-ResourceDescriptor (Join-Path $artifacts "bin\WinUI3Starter\$($Configuration.ToLowerInvariant())_win-x64")
        }
        'TestUpdates' {
            Invoke-DotNet @('run', '--project', (Join-Path $root 'tests\UpdateChecks\UpdateChecks.csproj'), '-c', $Configuration, '--no-restore')
            & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'scripts\test-update-transactions.ps1')
            if ($LASTEXITCODE -ne 0) { throw 'Update transaction tests failed.' }
        }
        'Run' {
            Invoke-DotNet @('build', $solution, '-c', $Configuration, '--no-restore', '--disable-build-servers')
            Install-ResourceDescriptor (Join-Path $artifacts "bin\WinUI3Starter\$($Configuration.ToLowerInvariant())_win-x64")
            Invoke-DotNet @('run', '--project', $project, '-c', $Configuration, '--no-build', '--no-restore')
        }
        'Publish' {
            $publishDir = Join-Path $artifacts "publish\WinUI3Starter\$($Configuration.ToLowerInvariant())_win-x64"
            Assert-DrivePath $publishDir
            Invoke-DotNet @('publish', $project, '-c', $Configuration, '--no-restore', '--disable-build-servers', '-o', $publishDir)
            Install-ResourceDescriptor $publishDir
            # 安装清单仅随正式发布目录分发，开发构建不会被更新器误认为可替换的安装目录。
            $version = [Environment]::GetEnvironmentVariable('Version')
            if ([string]::IsNullOrWhiteSpace($version)) { $version = '0.0.0-dev' }
            if ($version -notmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-[0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*)?$') { throw 'Invalid release version.' }
            $marker = @{ schemaVersion = 1; product = 'HoYoTool'; version = $version; runtime = 'win-x64'; entryPoint = 'WinUI3Starter.exe' }
            [IO.File]::WriteAllText((Join-Path $publishDir '.hoyotool-install.json'), ($marker | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
            Write-Host "Published to $publishDir"
        }
    }
}
finally {
    foreach ($name in $previous.Keys) {
        [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process')
    }

    Pop-Location
}
