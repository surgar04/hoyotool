[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$InstallRoot,
    [Parameter(Mandatory=$true)][string]$WorkRoot,
    [Parameter(Mandatory=$true)][int]$OwnerPid,
    [Parameter(Mandatory=$true)][string]$ExpectedVersion,
    [string]$Archive,
    [string]$Sha256,
    [string]$RollbackBackup,
    [switch]$NoUi
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$markerName = '.hoyotool-install.json'
$entryPoint = 'WinUI3Starter.exe'
$nonce = [Guid]::NewGuid().ToString('N')
$form = $null
$label = $null
$bar = $null
$lock = $null
$backup = $null
$stage = $null
$newProcess = $null
$oldMoved = $false
$newMoved = $false
$ownerExited = $false
$oldVersion = $null
$priorBackup = $null
$resultPath = $null
$journalPath = $null

# 所有目录交换使用同一卷上的绝对路径。禁止通过符号链接或重解析点操作其他目录。
function Assert-NoReparse([string]$Path) {
    $current = [IO.Path]::GetFullPath($Path)
    while ($current) {
        if (Test-Path -LiteralPath $current) {
            if ((Get-Item -LiteralPath $current -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw '更新路径包含重解析点。'
            }
        }
        $current = [IO.Path]::GetDirectoryName($current)
    }
}

function Assert-Child([string]$Parent, [string]$Path) {
    $resolved = [IO.Path]::GetFullPath($Path)
    if ([IO.Path]::GetDirectoryName($resolved) -ine [IO.Path]::GetFullPath($Parent)) {
        throw '更新操作目标不在预期目录。'
    }
    Assert-NoReparse $resolved
    return $resolved
}

function Read-Marker([string]$Directory) {
    $file = Join-Path $Directory $markerName
    if (!(Test-Path -LiteralPath $file -PathType Leaf) -or !(Test-Path -LiteralPath (Join-Path $Directory $entryPoint) -PathType Leaf)) {
        throw '安装目录缺少 HoYoTool 发布标记或应用入口。'
    }
    $value = Get-Content -LiteralPath $file -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($value.schemaVersion -ne 1 -or $value.product -cne 'HoYoTool' -or $value.runtime -cne 'win-x64' -or $value.entryPoint -cne $entryPoint -or
        $value.version -notmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-[0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*)?$') {
        throw '安装清单版本或产品信息不合法。'
    }
    return $value
}

function Write-Json([string]$Path, $Value) {
    $temporary = "$Path.$nonce.tmp"
    [IO.File]::WriteAllText($temporary, ($Value | ConvertTo-Json -Depth 5), [Text.UTF8Encoding]::new($false))
    if (Test-Path -LiteralPath $Path -PathType Leaf) {
        # Windows PowerShell 5.1 将 $null 绑定到字符串参数时可能变为空路径，使用实际备份文件。
        $rotation = "$Path.$nonce.previous"
        [IO.File]::Replace($temporary, $Path, $rotation)
        try { Remove-Item -LiteralPath $rotation -Force } catch { }
    }
    else { [IO.File]::Move($temporary, $Path) }
}

function Write-Result([string]$Status, [string]$Message, [string]$TargetVersion, [string]$PreviousVersion, [string]$BackupPath) {
    if ($resultPath) {
        Write-Json $resultPath @{ status=$Status; version=$TargetVersion; previousVersion=$PreviousVersion; backup=$BackupPath; message=$Message }
    }
}

function Write-Journal([string]$Phase) {
    if ($journalPath) {
        Write-Json $journalPath @{ phase=$Phase; install=$InstallRoot; work=$WorkRoot; stage=$stage; backup=$backup; oldVersion=$oldVersion; newVersion=$ExpectedVersion }
    }
}

function Show-Progress([string]$Text, [int]$Percent = -1) {
    if ($form) {
        $label.Text = $Text
        if ($Percent -lt 0) { $bar.Style = 'Marquee' }
        else { $bar.Style = 'Continuous'; $bar.Value = [Math]::Max(0, [Math]::Min(100, $Percent)) }
        [Windows.Forms.Application]::DoEvents()
    }
}

function Open-Progress {
    if ($NoUi) { return }
    try {
        Add-Type -AssemblyName System.Windows.Forms,System.Drawing
        $script:form = New-Object Windows.Forms.Form
        $form.Text = 'HoYoTool 正在更新'
        $form.ClientSize = [Drawing.Size]::new(420, 118)
        $form.StartPosition = 'CenterScreen'
        $form.FormBorderStyle = 'FixedDialog'
        $form.ControlBox = $false
        $form.TopMost = $true
        $form.BackColor = [Drawing.Color]::FromArgb(236, 244, 255)
        $script:label = New-Object Windows.Forms.Label
        $label.Font = [Drawing.Font]::new('Microsoft YaHei UI', 11)
        $label.Location = [Drawing.Point]::new(18, 22)
        $label.Size = [Drawing.Size]::new(384, 48)
        $script:bar = New-Object Windows.Forms.ProgressBar
        $bar.Location = [Drawing.Point]::new(18, 77)
        $bar.Size = [Drawing.Size]::new(384, 15)
        $bar.Style = 'Marquee'
        $form.Controls.Add($label); $form.Controls.Add($bar)
        $form.Show()
    } catch { $script:form = $null }
}

function Get-ZipDestination([string]$Directory, [string]$Name) {
    $normalized = $Name.Replace('\', '/')
    if (!$normalized -or $normalized.StartsWith('/') -or $normalized.Contains(':') -or $normalized.Contains([char]0)) { throw 'ZIP 中存在非法路径。' }
    $segments = $normalized.TrimEnd('/').Split('/')
    foreach ($segment in $segments) {
        if (!$segment -or $segment -eq '.' -or $segment -eq '..' -or $segment.EndsWith('.') -or $segment.EndsWith(' ') -or
            $segment -match '[<>:"|?*\x00-\x1f]' -or $segment -match '^(?i:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)') {
            throw 'ZIP 中存在不可安全解压的文件名。'
        }
    }
    $destination = [IO.Path]::GetFullPath((Join-Path $Directory ($normalized.Replace('/', '\'))))
    if (!$destination.StartsWith($Directory + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'ZIP 文件试图写入安装工作区之外。'
    }
    return $destination
}

function Expand-VerifiedPackage([string]$PackagePath, [string]$Destination) {
    Add-Type -AssemblyName System.IO.Compression,System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($PackagePath)
    try {
        $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
        [long]$total = 0
        foreach ($entry in $zip.Entries) {
            $member = Get-ZipDestination $Destination $entry.FullName
            if (!$seen.Add($member.TrimEnd('\')) -or (($entry.ExternalAttributes -shr 16) -band 0xF000) -eq 0xA000 -or ($entry.ExternalAttributes -band 0x400)) {
                throw 'ZIP 中存在链接或重复文件名。'
            }
            $total += $entry.Length
        }
        $drive = [IO.DriveInfo]::new([IO.Path]::GetPathRoot($Destination))
        if ($drive.AvailableFreeSpace -lt $total + 128MB) { throw '磁盘空间不足，无法解压完整的新版本。' }
        [IO.Directory]::CreateDirectory($Destination) | Out-Null
        $count = 0
        foreach ($entry in $zip.Entries) {
            $member = Get-ZipDestination $Destination $entry.FullName
            if ($entry.FullName.EndsWith('/') -or $entry.FullName.EndsWith('\')) { [IO.Directory]::CreateDirectory($member) | Out-Null }
            else {
                [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($member)) | Out-Null
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $member, $false)
            }
            $count++
            if ($count % 40 -eq 0 -or $count -eq $zip.Entries.Count) {
                Show-Progress '正在安全解压新版本文件…' ([int](100 * $count / [Math]::Max(1, $zip.Entries.Count)))
            }
        }
    } finally { $zip.Dispose() }
}

function Start-Application([string]$HealthNonce) {
    $start = New-Object Diagnostics.ProcessStartInfo
    $start.FileName = Join-Path $InstallRoot $entryPoint
    $start.WorkingDirectory = $InstallRoot
    $start.UseShellExecute = $false
    if ($HealthNonce) { $start.EnvironmentVariables['HOYOTOOL_UPDATE_HEALTH'] = $HealthNonce }
    else { $start.EnvironmentVariables.Remove('HOYOTOOL_UPDATE_HEALTH') }
    return [Diagnostics.Process]::Start($start)
}

try {
    $InstallRoot = [IO.Path]::GetFullPath($InstallRoot).TrimEnd('\')
    $parent = [IO.Path]::GetDirectoryName($InstallRoot)
    if (!$parent -or $InstallRoot -ieq [IO.Path]::GetPathRoot($InstallRoot).TrimEnd('\')) { throw '不能更新磁盘根目录。' }
    $requiredWork = Join-Path $parent ('.' + [IO.Path]::GetFileName($InstallRoot) + '.hoyotool-update')
    $WorkRoot = [IO.Path]::GetFullPath($WorkRoot).TrimEnd('\')
    if ($WorkRoot -ine $requiredWork) { throw '更新工作区与安装目录不匹配。' }
    Assert-NoReparse $InstallRoot; Assert-NoReparse $WorkRoot
    $oldVersion = (Read-Marker $InstallRoot).version
    if ($ExpectedVersion -eq $oldVersion) { throw '目标与当前版本相同。' }
    if (!(Test-Path -LiteralPath $WorkRoot -PathType Container)) { throw '更新工作区不存在。' }
    # 锁定每个安装目录，防止两个更新安装器同时移动同一目录。
    $lock = [IO.File]::Open((Join-Path $WorkRoot 'install.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
    $resultPath = Join-Path $WorkRoot 'result.json'
    $journalPath = Join-Path $WorkRoot 'transaction.json'
    if (Test-Path -LiteralPath $resultPath -PathType Leaf) {
        try {
            $prior = Get-Content -LiteralPath $resultPath -Raw -Encoding UTF8 | ConvertFrom-Json
            if ($prior.backup) {
                $candidate = Assert-Child $WorkRoot $prior.backup
                if ([IO.Path]::GetFileName($candidate).StartsWith('backup-', [StringComparison]::Ordinal) -and (Test-Path -LiteralPath $candidate -PathType Container)) {
                    [void](Read-Marker $candidate)
                    $priorBackup = $candidate
                }
            }
        } catch { }
    }
    Open-Progress
    Show-Progress '正在准备更新并等待应用退出…'
    Write-Result 'installing' '正在准备安装。' $ExpectedVersion $oldVersion $null

    if ($RollbackBackup) {
        $stage = Assert-Child $WorkRoot $RollbackBackup
        if (![IO.Path]::GetFileName($stage).StartsWith('backup-', [StringComparison]::Ordinal) -or (Read-Marker $stage).version -cne $ExpectedVersion) {
            throw '上一版本备份无效。'
        }
    } else {
        $downloadRoot = Assert-Child $WorkRoot (Join-Path $WorkRoot 'downloads')
        $Archive = Assert-Child $downloadRoot $Archive
        if ($Sha256 -notmatch '^[0-9A-Fa-f]{64}$' -or !(Test-Path -LiteralPath $Archive -PathType Leaf)) { throw '缺少已验证的发布附件。' }
        Show-Progress '正在重新核对发布包的完整性…'
        if ((Get-FileHash -LiteralPath $Archive -Algorithm SHA256).Hash -ine $Sha256) { throw '安装前 SHA-256 校验失败。' }
        $stage = Assert-Child $WorkRoot (Join-Path $WorkRoot "stage-$nonce")
        Expand-VerifiedPackage $Archive $stage
        if ((Read-Marker $stage).version -cne $ExpectedVersion) { throw '解压后的版本清单与目标版本不一致。' }
    }

    Show-Progress '正在等待旧版本释放运行时文件…'
    $deadline = [DateTime]::UtcNow.AddSeconds(90)
    while ($true) {
        $running = @(Get-Process -Name WinUI3Starter -ErrorAction SilentlyContinue | Where-Object {
            try { $_.Path -ieq (Join-Path $InstallRoot $entryPoint) } catch { $false }
        })
        # OwnerPid 用于核对启动本次更新的应用，其他同目录实例也必须退出。
        $owner = Get-Process -Id $OwnerPid -ErrorAction SilentlyContinue
        if ($owner -and $owner.ProcessName -eq 'WinUI3Starter' -and $owner.Path -ieq (Join-Path $InstallRoot $entryPoint) -and !(@($running | ForEach-Object { $_.Id }) -contains $OwnerPid)) {
            $running += $owner
        }
        if (!$running.Count) { $ownerExited = $true; break }
        if ([DateTime]::UtcNow -gt $deadline) { throw '应用仍在运行，未替换任何文件。请关闭所有 HoYoTool 窗口后重试。' }
        Show-Progress '正在等待旧版本释放运行时文件…'
        Start-Sleep -Milliseconds 250
    }

    # 整目录替换保留完整旧版，不会混合两个版本的运行时、资源与旧文件。
    Assert-NoReparse $InstallRoot; Assert-NoReparse $stage
    $backup = Assert-Child $WorkRoot (Join-Path $WorkRoot "backup-$nonce")
    if (Test-Path -LiteralPath $backup) { throw '备份目录已存在。' }
    Write-Journal 'prepared'
    Show-Progress '正在备份旧版本并安装新版本…'
    [IO.Directory]::Move($InstallRoot, $backup)
    $oldMoved = $true
    Write-Journal 'oldMoved'
    [IO.Directory]::Move($stage, $InstallRoot)
    $newMoved = $true
    Write-Journal 'newMoved'

    Show-Progress '正在启动并验证新版本…'
    $health = Join-Path $WorkRoot "health-$nonce.json"
    $newProcess = Start-Application $nonce
    if (!$newProcess) { throw '新版本启动失败。' }
    $deadline = [DateTime]::UtcNow.AddSeconds(90)
    $healthy = $false
    while ([DateTime]::UtcNow -lt $deadline) {
        if (Test-Path -LiteralPath $health -PathType Leaf) {
            try {
                $ack = Get-Content -LiteralPath $health -Raw -Encoding UTF8 | ConvertFrom-Json
                if ($ack.version -ceq $ExpectedVersion -and $ack.pid -eq $newProcess.Id -and !$newProcess.HasExited) { $healthy = $true; break }
            } catch { }
        }
        if ($newProcess.HasExited) { break }
        Show-Progress '正在验证新版本已成功打开…'
        Start-Sleep -Milliseconds 250
    }
    if (!$healthy) { throw '新版本未通过启动验证，正在自动恢复旧版本。' }

    # 健康握手成功后才提交事务并记录可恢复的上一版本。
    $status = if ($RollbackBackup) { 'rolledBack' } else { 'success' }
    Write-Result $status "已成功启动 v$ExpectedVersion。" $ExpectedVersion $oldVersion $backup
    Write-Journal 'committed'
    Show-Progress '更新完成。' 100
    if (Test-Path -LiteralPath (Join-Path $WorkRoot 'pending.json') -PathType Leaf) {
        try {
            $pending = Get-Content -LiteralPath (Join-Path $WorkRoot 'pending.json') -Raw -Encoding UTF8 | ConvertFrom-Json
            if ($pending.version -eq $ExpectedVersion -or $RollbackBackup) { Remove-Item -LiteralPath (Join-Path $WorkRoot 'pending.json') -Force }
        } catch { }
    }
    if (!$RollbackBackup -and $Archive -and (Test-Path -LiteralPath $Archive -PathType Leaf)) {
        try { Remove-Item -LiteralPath $Archive -Force } catch { }
    }
    if (Test-Path -LiteralPath $health -PathType Leaf) { try { Remove-Item -LiteralPath $health -Force } catch { } }
} catch {
    $message = $_.Exception.Message
    try {
        if ($newProcess -and !$newProcess.HasExited) {
            [void]$newProcess.CloseMainWindow()
            if (!$newProcess.WaitForExit(5000)) { $newProcess.Kill(); $newProcess.WaitForExit() }
        }
        if ($oldMoved) {
            Show-Progress '安装失败，正在恢复旧版本…'
            if ($newMoved -and (Test-Path -LiteralPath $InstallRoot -PathType Container)) {
                $failed = Assert-Child $WorkRoot (Join-Path $WorkRoot "failed-$nonce")
                Assert-NoReparse $InstallRoot
                [IO.Directory]::Move($InstallRoot, $failed)
            }
            if (!(Test-Path -LiteralPath $InstallRoot) -and $backup) {
                [void](Assert-Child $WorkRoot $backup)
                [IO.Directory]::Move($backup, $InstallRoot)
            }
            $oldMoved = $false
        }
        try { Write-Journal 'rolledBack' } catch { }
        try { Write-Result 'failed' ('更新未成功：' + $message) $ExpectedVersion $oldVersion $priorBackup } catch { }
        # 预校验失败时应用可能已经关闭。等待请求更新的实例退出后恢复旧版的可用性。
        if (!$ownerExited -and $OwnerPid -gt 0) {
            $owner = Get-Process -Id $OwnerPid -ErrorAction SilentlyContinue
            if (!$owner) { $ownerExited = $true }
            elseif ($owner.ProcessName -eq 'WinUI3Starter' -and $owner.Path -ieq (Join-Path $InstallRoot $entryPoint)) {
                $ownerExited = $owner.WaitForExit(15000)
            }
        }
        if ($ownerExited -and (Test-Path -LiteralPath (Join-Path $InstallRoot $entryPoint) -PathType Leaf)) { $null = Start-Application $null }
    } catch {
        try { Write-Result 'failed' '更新无法自动恢复。请保留更新工作区中的 backup 目录，恢复旧版本。' $ExpectedVersion $oldVersion $backup } catch { }
    }
    if ($form) { Show-Progress '更新未完成，旧版本和恢复备份已保留。'; Start-Sleep -Milliseconds 1400 }
    Write-Error ('HoYoTool update failed: ' + $message) -ErrorAction Continue
    exit 1
} finally {
    if ($newProcess) { $newProcess.Dispose() }
    if ($stage -and !$RollbackBackup -and (Test-Path -LiteralPath $stage -PathType Container)) {
        # 只清理此次安装器新建的暂存目录。不会清理用户数据或旧版备份。
        try {
            $temporaryStage = Assert-Child $WorkRoot $stage
            if ([IO.Path]::GetFileName($temporaryStage) -ceq "stage-$nonce") {
                [IO.Directory]::Delete($temporaryStage, $true)
            }
        } catch { }
    }
    if ($lock) { $lock.Dispose() }
    if ($form) { $form.Close(); $form.Dispose() }
}
