# 在项目独立工作区中验证目录替换和健康回滚，不改动实际发布目录与用户账号数据。
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName System.IO.Compression,System.IO.Compression.FileSystem
$root = Split-Path -Parent $PSScriptRoot
$base = Join-Path $root ('.local\update-tests\transactions-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $base -Force | Out-Null
$fixture = Join-Path $base 'WinUI3Starter.exe'
$helper = Join-Path $root 'src\WinUI3Starter\Updates\install-update.ps1'
$fixtureSource = @"
using System;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
public static class UpdateFixture
{
    [STAThread] public static int Main()
    {
        var root = AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        if (File.Exists(Path.Combine(root, "fail-health.txt"))) return 3;
        var value = File.ReadAllText(Path.Combine(root, ".hoyotool-install.json"));
        var version = Regex.Match(value, "\\\"version\\\"\\s*:\\s*\\\"([^\\\"]+)").Groups[1].Value;
        var nonce = Environment.GetEnvironmentVariable("HOYOTOOL_UPDATE_HEALTH");
        if (!String.IsNullOrEmpty(nonce))
        {
            var work = Path.Combine(Path.GetDirectoryName(root), "." + Path.GetFileName(root) + ".hoyotool-update");
            File.WriteAllText(Path.Combine(work, "health-" + nonce + ".json"),
                "{\"version\":\"" + version + "\",\"pid\":" + Process.GetCurrentProcess().Id + "}");
        }
        int delay;
        Thread.Sleep(Int32.TryParse(Environment.GetEnvironmentVariable("HOYOTOOL_FIXTURE_EXIT_MS"), out delay) ? delay : 60000);
        return 0;
    }
}
"@
Add-Type -TypeDefinition $fixtureSource -OutputAssembly $fixture -OutputType WindowsApplication
function New-Install([string]$dir,[string]$version,[switch]$Fail) {
  New-Item -ItemType Directory -Path $dir -Force|Out-Null
  Copy-Item -LiteralPath $fixture -Destination (Join-Path $dir 'WinUI3Starter.exe')
  @{schemaVersion=1;product='HoYoTool';version=$version;runtime='win-x64';entryPoint='WinUI3Starter.exe'} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $dir '.hoyotool-install.json') -Encoding utf8
  [IO.File]::WriteAllText((Join-Path $dir ("version-$version.txt")),$version)
  if($Fail){[IO.File]::WriteAllText((Join-Path $dir 'fail-health.txt'),'fail')}
}
function Stop-Fixture([string]$dir) {
  $target=Join-Path $dir 'WinUI3Starter.exe'
  Get-Process WinUI3Starter -ErrorAction SilentlyContinue | Where-Object {$_.Path -ieq $target} | ForEach-Object{ Stop-Process -Id $_.Id -Force }
}
function Invoke-Install($install,$work,$version,$archive,$sha,$rollback,$expect) {
  $start=[Diagnostics.ProcessStartInfo]::new()
  $start.FileName='powershell.exe';$start.UseShellExecute=$false;$start.CreateNoWindow=$true
  $arguments=@('-NoProfile','-ExecutionPolicy','Bypass','-File',$helper,'-InstallRoot',$install,'-WorkRoot',$work,'-OwnerPid','0','-ExpectedVersion',$version,'-NoUi')
  if($archive){$arguments+=@('-Archive',$archive,'-Sha256',$sha)}
  if($rollback){$arguments+=@('-RollbackBackup',$rollback)}
  $start.Arguments=($arguments|ForEach-Object {'"'+$_+'"'} ) -join ' '
  $process=[Diagnostics.Process]::Start($start);$process.WaitForExit()
  if($process.ExitCode -ne $expect){throw "installer exit=$($process.ExitCode), expected=$expect"}
  $process.Dispose()
  $result=Get-Content -LiteralPath (Join-Path $work 'result.json') -Raw -Encoding UTF8 | ConvertFrom-Json
  $result | Format-List status,version,previousVersion,message | Out-Host
  return $result
}
$install=Join-Path $base 'app'
$work=Join-Path $base '.app.hoyotool-update'
$downloads=Join-Path $work 'downloads'
$source=Join-Path $base 'new-package'
New-Item -ItemType Directory -Path $downloads -Force|Out-Null
New-Install $install '1.0.0'; New-Install $source '1.1.0'
[IO.File]::WriteAllText((Join-Path $base 'user-data.json'),'unchanged')
$zip=Join-Path $downloads 'new.zip'
[IO.Compression.ZipFile]::CreateFromDirectory($source,$zip)
$sha=(Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
try {
  $result=Invoke-Install $install $work '1.1.0' $zip $sha $null 0
  if($result.status -ne 'success' -or (Test-Path -LiteralPath (Join-Path $install 'version-1.0.0.txt')) -or !(Test-Path -LiteralPath (Join-Path $result.backup 'version-1.0.0.txt'))){throw 'atomic replacement failure'}
  Stop-Fixture $install
  $result=Invoke-Install $install $work '1.0.0' $null $null $result.backup 0
  if($result.status -ne 'rolledBack' -or !(Test-Path -LiteralPath (Join-Path $install 'version-1.0.0.txt'))){throw 'manual rollback failed'}
  Stop-Fixture $install
  $bad=Join-Path $base 'broken-package';New-Install $bad '1.2.0' -Fail
  $badZip=Join-Path $downloads 'broken.zip';[IO.Compression.ZipFile]::CreateFromDirectory($bad,$badZip)
  $result=Invoke-Install $install $work '1.2.0' $badZip (Get-FileHash -LiteralPath $badZip).Hash $null 1
  if($result.status -ne 'failed' -or !(Test-Path -LiteralPath (Join-Path $install 'version-1.0.0.txt'))){throw 'automatic rollback failed'}
  Stop-Fixture $install
  $result=Invoke-Install $install $work '1.2.0' $badZip ('0'*64) $null 1
  if($result.status -ne 'failed' -or !(Test-Path -LiteralPath (Join-Path $install 'version-1.0.0.txt'))){throw 'hash rejection failed'}
  Stop-Fixture $install
  $unsafe=Join-Path $downloads 'unsafe.zip';$archive=[IO.Compression.ZipFile]::Open($unsafe,'Create')
  try{$entry=$archive.CreateEntry('../escape.txt');$writer=[IO.StreamWriter]::new($entry.Open());$writer.Write('escape');$writer.Dispose()} finally{$archive.Dispose()}
  $result=Invoke-Install $install $work '1.3.0' $unsafe (Get-FileHash -LiteralPath $unsafe).Hash $null 1
  if($result.status -ne 'failed' -or (Test-Path -LiteralPath (Join-Path $work 'escape.txt')) -or !(Test-Path -LiteralPath (Join-Path $install 'version-1.0.0.txt'))){throw 'unsafe archive rejection failed'}
  if((Get-Content -LiteralPath (Join-Path $base 'user-data.json') -Raw) -ne 'unchanged'){throw 'user data changed'}
  'PASS: atomic replacement, manual rollback, startup-failure rollback, hash and traversal rejection, user-data preservation.'
  "Fixture directory: $base"
} finally {Stop-Fixture $install}