# 米哈游工具箱

C# / XAML 原生桌面应用起始工程。使用 .NET 10 和 Windows App SDK 2.7.2，目标平台为 Windows x64，最低系统版本为 Windows 10 2004（版本 19041）。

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
