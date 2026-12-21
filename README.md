# HoYoTool（米哈游工具箱）

C# / XAML 国际服 HoYoLAB 原生桌面工具。使用 .NET 10 和 Windows App SDK 2.7.2，目标平台为 Windows x64，最低系统版本为 Windows 10 2004（版本 19041）。

## 功能

- 国际服 HoYoLAB 登录、验证码及人机验证，凭证保存在当前 Windows 用户的加密账号库。
- 登录后直接进入角色展柜，支持三款游戏的真实角色面板、装备评分、受支持角色的伤害计算及分析图分享。
- 祈愿分析支持真实记录导入、五星间隔、垫抽和各卡池统计。
- 本机每日签到、独立业务资源下载和 GitHub 版本更新。

## 本机每日签到

登录后自动读取 Windows 系统时区，每天当地时间 05:30 为已绑定的原神、星穹铁道及绝区零角色签到。若当天 05:30 后才打开应用，会立即检查并补签；正常安装的发布版还会为当前 Windows 用户注册每日任务和用户登录触发器。电脑休眠、断网或官方接口失败后，应用恢复运行时自动检查，未完成任务每 15 分钟重试。官方接口确认当天已签到及重复签到返回均显示「已签到」，不会重复发送签到请求。每个账号的每日结果保存在用户数据目录的 `daily-checkin` 中。

开发预览在应用运行期间执行签到逻辑，发布版使用 Windows 计划任务的后台入口。任务不依赖自建服务器，仍需有效 HoYoLAB 凭证及网络连接。

## 开发

需要 Windows x64 和位于 D 盘的 .NET 10.0.301 SDK（允许同一功能带内的更新补丁）。构建脚本默认使用 D:\CSharp\dotnet-x64\dotnet.exe，可用 -DotNetPath 指定 D 盘上的其他 SDK。首次还原需要访问 nuget.org。

从 PowerShell 执行：

~~~powershell
Set-Location D:\WinUI3Starter
.\scripts\dev.ps1 Restore
.\scripts\dev.ps1 Build
.\scripts\dev.ps1 Run
.\scripts\dev.ps1 Publish
~~~

Build 和 Run 默认使用 Debug，Publish 默认使用 Release。用 -Configuration Release 或 -Configuration Debug 可显式指定配置。直接运行发布目录中的 WinUI3Starter.exe 时，需保留同目录内的运行时文件。

## 独立业务资源包

构建需要 .NET 10 SDK 和 Node.js 24 x64。角色头像、角色面板图片、评分与伤害计算引擎、Node 运行时、以及祈愿角色素材由 `scripts/package-resources.ps1` 从素材库生成独立 ZIP。程序目录只携带界面资源及 `Assets/resource-pack.json`，该清单记录每个文件和归档的 SHA-256，首次启动会在登录前自动准备与当前应用版本匹配的资源。

本地生成的资源附件位于 `artifacts/resource-bundle/hoyotool-resources.zip`。需要将某个资源版本上传至私库时，运行：

```powershell
./scripts/publish-resource-pack.ps1 -UseGitCredential
```

资源附件使用 `resources-<归档摘要>` 标签，作为独立的预发布资源版本上传。CI 会先发布并核验匹配的资源附件，再上传正式应用包。资源标签不作为应用版本参与更新判断。

首次准备时，如已配置仓库访问授权，下载会自动开始，并支持暂停、续传、完整性校验与安装进度显示。没有私库访问权限时，登录前可选择本机 GitHub 授权或填写只读令牌，也可从仓库下载对应的资源 ZIP 并在浮窗离线导入。资源原子安装于本机用户数据目录 `HoYoTool/Resources/packs/<内容版本>`；程序更新、回滚及资源自定义覆盖可以独立保留。

## 自动构建与发布

推送到 `main` 或向 `main` 提交拉取请求时，GitHub Actions 会构建 Windows x64 Release 配置。

要发布版本，在推送到 `main` 的提交标题或正文中写入一个独立的三段版本号，例如 `发布 v1.2.3` 或 `修复登录问题，发布 1.2.4`。工作流会构建该提交，将版本写入程序集，创建对应的 `v` 标签和 GitHub Release，并上传免安装包。用户可以从[仓库发布页](https://github.com/surgar04/hoyotool/releases)下载形如 `hoyotool-v1.2.3-win-x64.zip` 的附件，完整解压后运行 `WinUI3Starter.exe`。

带后缀的版本（如 `v1.3.0-beta.1`）会标记为预发布。一次推送可以发布多个版本，每个版本使用单独的提交和唯一的版本号。普通提交中提到的独立三段版本号也会触发发布。

## 应用内版本更新

正式发布包在导航栏提供「软件更新」。默认每次启动和每六小时检查 GitHub Releases，发现更高版本后自动下载。下载支持取消、服务器允许时续传、SHA-256 完整性校验及发布版本清单核对。下载完成后可以立即安装并重启，也可以在下次启动时自动安装。正式版和预发布版使用 SemVer 比较并按所选频道筛选。

### 私有仓库访问

`surgar04/hoyotool` 是私有仓库，GitHub 的发布列表和二进制附件需要访问权限。首次启动可在资源准备窗口启用「使用本机 GitHub 登录」（需要已登录的 Git/Git Credential Manager），也可以使用限定到该仓库、具有 **Contents: Read-only** 权限的 [Fine-grained personal access token](https://github.com/settings/personal-access-tokens/new)。资源下载和应用更新共享这项授权。令牌由当前 Windows 用户的 DPAPI 加密保存，不会编入发布包，也不会随附件重定向发送给其他主机。软件更新中可以随时清除令牌或关闭 Git 登录选项。

### 安装与回滚

首次下载安装通过 GitHub Release 的 Windows x64 ZIP，完整解压到当前用户可写的独立目录后启动程序。更新器会在安装目录同一卷的 `.目录名.hoyotool-update` 工作区保存下载、事务日志和上一版本完整备份。安装器等待应用退出，验证并解压完整包，交换整个程序目录并启动新版本。主窗口加载成功后通过随机握手确认更新，否则自动恢复旧版本。软件更新中的「恢复上一版本」可主动恢复最近一次完整备份。账号、凭证、祈愿存档、签到结果等应用数据位于独立用户资料目录，不会随着程序目录替换。

开发运行目录仅支持检查更新，正式发布安装标记用于保护工程目录。被保护的系统目录需要先迁移到可写的独立安装位置。若安装时系统异常退出，更新工作区的 `transaction.json` 和 `backup-*` 目录可用于恢复原安装路径。确认新版本可用后，可自行清理不再需要的历史备份。

发布工作流会在 ZIP 内包含 `.hoyotool-install.json`，并同时上传 `hoyotool-vX.Y.Z-win-x64.update.json`。后者记录包大小、版本和 SHA-256，且在 Release 尚为草稿时验证两个附件完成上传，随后才正式发布。检查旧版本时若没有兼容清单或校验摘要，客户端会提示发布包不完整。

更新器的版本比较、私库附件重定向、续传和完整性校验，以及目录交换、健康检查与失败回滚均由 CI 回归验证。开发者可通过 `scripts/dev.ps1 TestUpdates` 在本地执行这些隔离测试，测试文件保存在 `.local/update-tests`。

## 工程布局

| 路径 | 用途 |
| --- | --- |
| WinUI3Starter.slnx | 解决方案 |
| src/WinUI3Starter | 应用入口、XAML 窗口与页面 |
| global.json、Directory.Packages.props、packages.lock.json | SDK 版本、集中包版本与锁定的依赖图 |
| .local/ | 项目私有的 .NET 与 NuGet 缓存、临时目录 |
| artifacts/bin/、artifacts/obj/ | 编译输出、中间产物 |
| artifacts/publish/WinUI3Starter/release_win-x64/ | 免安装、自包含的 Release 发布目录 |

依赖升级时，修改 Directory.Packages.props 后运行 .\scripts\dev.ps1 UpdateLock，并将更新后的 packages.lock.json 一起提交。日常操作按锁定文件还原。

请通过 scripts/dev.ps1 执行开发命令。脚本将缓存和临时路径重定向到项目目录，作用域限于本次调用。项目采用非打包发布，.NET 和 Windows App SDK 运行时随程序目录分发。Windows 自身管理的系统日志和缓存由操作系统决定路径。
