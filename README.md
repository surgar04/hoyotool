# 米哈游工具箱

C# / XAML 原生桌面应用起始工程。使用 .NET 10 和 Windows App SDK 2.7.2，目标平台为 Windows x64，最低系统版本为 Windows 10 2004（版本 19041）。

## 应用内壁纸

登录后从导航栏打开「设置」。在「设计」中启用「布局融合」，可按游戏合并状态和角色展柜。布局选择会保存到本机。

在设置的「壁纸」区域可选择本机 Steam 库中的 Wallpaper Engine 工坊项目、默认项目和自建项目。也可以打开本地图片、视频、`project.json` 或壁纸项目文件夹。选中后点「应用壁纸」，或用「恢复默认」回到云层背景。

场景和网页项目用 [WebWallGL 3.2.0](https://github.com/oneincase/webwallgl) 在本机渲染，视频用 Windows 媒体播放器。场景默认限制为 30 FPS，渲染最长边上限为 1920 像素。动态壁纸在前台首页播放。场景渲染失败时尝试播放包内可直接读取的 MP4，再尝试显示预览图。依赖外站的网页资源会被拦截，播放效果也受项目使用的渲染特性和本机解码器影响。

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

## 自动构建与发布

推送到 `main` 或向 `main` 提交拉取请求时，GitHub Actions 会构建 Windows x64 Release 配置。

要发布版本，在推送到 `main` 的提交标题或正文中写入一个独立的三段版本号，例如 `发布 v1.2.3` 或 `修复登录问题，发布 1.2.4`。工作流会构建该提交，将版本写入程序集，创建对应的 `v` 标签和 GitHub Release，并上传免安装包。用户可以从[仓库发布页](https://github.com/surgar04/hoyotool/releases)下载形如 `hoyotool-v1.2.3-win-x64.zip` 的附件，完整解压后运行 `WinUI3Starter.exe`。

带后缀的版本（如 `v1.3.0-beta.1`）会标记为预发布。一次推送可以发布多个版本，每个版本使用单独的提交和唯一的版本号。普通提交中提到的独立三段版本号也会触发发布。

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
