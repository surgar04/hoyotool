# 首页导航与设置页验收

对照来源为用户提供的两张 WinUI 首页对照图。最终在 992 × 706 的桌面窗口中，用当前绑定的 HoYoLAB 账号采集两种布局及设置页。体力和恢复时间按验收时的上游响应显示。

## 视觉对照

- [首页分区与融合对照](artifacts/design/home-qa/dashboard-layout-comparison.png)。同一窗口下导航条截图的 54,560 个像素全部一致，首页与设置的交互控件边界也一致。
- [独立设置页](artifacts/design/home-qa/dashboard-settings.png)。复测时，设计和账号操作位于左列，壁纸选项位于右列。初次验收发现宽窗口仍按单列排列，现已改为按设置内容的实际宽度重排。
- 首页继续使用原有字号层级、冰蓝背景、卡片间距和三款游戏的 Logo。共用导航采用同一套选中填充、图标尺寸、字重和底线。设置页沿用首页的圆角、描边和半透明材质。角色图片和文案来自实时账号响应。

## 功能验证

- 通过设置打开和关闭「布局融合」，验证首页内容按游戏合并，设置值保存到本机。切换前后的 12 项体力或角色等级读数一致。
- 从设置页加载本机壁纸库，选择实际工坊视频并应用，确认播放器就绪、导航返回首页后仍使用此壁纸，并通过「恢复默认」清除已保存的选择。
- 真实账号的三款游戏数据在两种首页布局中均已显示。切换导航和布局时复用首页快照和头像。

final result: passed

---

# Wiki 二级与三级页面验收

## 对照证据

原稿为 `artifacts/design/wiki/secondary-rework` 中的七张 PNG。实际画面来自运行中的 WinUI 3 窗口，保存在 `artifacts/design/wiki/secondary-runtime`。下列对照左侧为原稿，右侧为实机。

- [全部分类](artifacts/design/wiki/secondary-comparison/01-directory.png)、[图鉴列表](artifacts/design/wiki/secondary-comparison/02-catalog-list.png)、[搜索结果](artifacts/design/wiki/secondary-comparison/03-search-results.png)。
- [胡桃详情](artifacts/design/wiki/secondary-comparison/04-character-article.png)、[白灵果种子详情](artifacts/design/wiki/secondary-comparison/05-item-article.png)、[七圣召唤详情](artifacts/design/wiki/secondary-comparison/06-guide-article.png)。
- [窄窗口物品详情](artifacts/design/wiki/secondary-comparison/07-compact-article.png)。
- 局部对照包括[图鉴卡片](artifacts/design/wiki/secondary-comparison/02-catalog-list-detail.png)、[角色立绘与属性表](artifacts/design/wiki/secondary-comparison/04-character-article-detail.png)、[物品阅读区](artifacts/design/wiki/secondary-comparison/05-item-article-detail.png)和[窄窗工具栏与正文](artifacts/design/wiki/secondary-comparison/07-compact-article-detail.png)。

宽窗的原稿和实机均为 1536 × 1024 像素。窄窗原稿为 1478 × 1064，按相同比例归一到实机的 992 × 714。原生页面截图没有浏览器边框或网页缩放。完整对照并排缩小一倍，局部对照保留采集分辨率。

## 发现与复测

- 初版图鉴在宽窗落入单列。修正网格的最小列宽和滚动条预留后，原神目录的前两张卡片在同一行，实机页继续以两列展示真实词条。
- 初版窄窗的原站按钮文字被截断。调整紧凑工具栏的列宽、内边距与图标尺寸后，992 × 714 下完整显示「打开 BWIKI」，章节目录位于标题下方，正文单列排版。
- 初版把角色属性表的合并列当作平铺单元格，造成突破后的生命值出现在攻击力列。现在按原始合并行列恢复位置，已用 BWIKI 的阿贝多 20 级属性数据校验生命、攻击和防御。胡桃的属性表也已在真实词条中展示。
- 物品详情从源表提取了生长时间、来源和用途。原样保留真实的白灵果种子图片和修订号，并回归检查了未展开的 Wiki 模板标记。
- 对照检查了微软雅黑 UI 的字重、标题与正文的层级、双列间距、章节密度、半透明面板与选中配色、三款游戏的标志、真实人物和物品图片，以及目录与来源的文案。实机词条内容、字段数量、图像版本和原生文字的渲染存在可见差异。列表顺序按真实分类响应，详情的返回按钮按实际进入路径显示，搜索摘要按上游可读文本展示。

## 功能

- 使用真实 BWIKI 数据验证了角色列表、材料列表、星期日搜索、胡桃详情、白灵果种子详情和七圣召唤页面。筛选阿贝多后进入详情再返回，筛选条件仍在。章节入口实际切换成功，材料分页由 24 条加载到 48 条。
- `scripts/dev.ps1 Build`、`Run`、`Publish` 均通过。已校验发布目录的 Wiki 阅读插图，预览打开在「白灵果」的种子详情。
- 七圣召唤在 BWIKI 首段仅返回导航时使用真实官方规则补充牌组和回合说明，并显示来源与相关图鉴。

final result: passed

---

# 祈愿分析页面验收

原稿和桌面采集均为 1536 × 1024。使用同尺寸并排查看导航、游戏标签、统计卡、两栏表格与底部评价。原生文字、筛选控件和图标与原稿存在少量视觉差异，账号数据和缺失状态由实际响应决定。

- [原神实机图](artifacts/design/wish-analysis/runtime-genshin.png)。以当前账号的 990 条官方记录复核，含 17 个五星，当前角色池垫抽 8。
- [绝区零实机图](artifacts/design/wish-analysis/runtime-zenless.png)。以 362 条官方邦布记录复核，含 6 个 S 级，当前垫抽 31。将同一批记录按 UIGF 格式重复导入，合并后仍为 362 条，S 级数量和垫抽一致。当前定向显示「未获取」。
- [星穹铁道实机图](artifacts/design/wish-analysis/runtime-star-rail.png)。账号的官方读取返回授权失效，实机截图是空状态，仍缺使用真实数据的选中详情对照。
- 新增的国际服本机日志、网页缓存授权读取按原神脚本、Star Rail Station 脚本和绝区零客户端的缓存结构适配。按用户要求未扫描或联调本机游戏缓存。

final result: blocked

---

# HoYoTool 登录视觉验收

以用户选中的第一张设计图为基准，左右分别为原稿和原生 WinUI 实机。两边的采集尺寸均为 1536 × 1024，登录状态均为空表单。

- [原稿与实机对照](artifacts/design/login-hoyotool/implemented-comparison.png) · [桌面实机](artifacts/design/login-hoyotool/implemented-desktop.png) · [紧凑实机](artifacts/design/login-hoyotool/implemented-compact.png)。
- 使用原稿裁出的插画和品牌图，核对蓝色拱形、人物、星轨、品牌标志和留白。修正首轮品牌图左缘裁切、提示文字基线和密码框偏低的问题。运行版邮箱、密码和验证码控件左边缘均为 x=912，顶边分别为 y=415、546、681。登录按钮顶边为 y=789。
- 核对标题和输入文字的层级、边框圆角、蓝色按钮、密码眼睛与验证码入口。Windows 原生标题栏按钮尺寸和文字栅格化随系统设置变化。540 × 650 窗口内，全部登录控件仍可见。
- 生产预览通过邮箱和密码前置校验，停留在新版登录页。在隔离账号目录和离线传输中复测了验证码发送、重发倒计时、输错后重试、凭证交换重试及加密存储，也验证了密码显示、失败时保留密码和极验 v3/v4 弹窗的打开、关闭和重新发起。真实邮件和在线挑战提交未参与回归。
- `scripts/dev.ps1 Build` 与 `scripts/dev.ps1 Run` 均通过。登录业务逻辑差异核对只涉及页面尺寸参数，窗口标题和图标为资源更改。

final result: passed

---

# 蓝金星徽图标设计验收

原稿为用户提供的 `D:/Android/Temp/codex-clipboard-462e5212-6dd8-44c6-b792-83430fac8dc3.png`（1487 × 1058）。原稿是图标设计板，实机为 HoYoTool 的原生桌面窗口，因此完整对照用于核查图标在现有页面的应用，导航局部用于同状态比较。

## 对照证据

- [完整设计板与首页实机](artifacts/design/blue-gold-icons/full-comparison.png)，两边按 760 像素宽等比显示。
- [最终导航对照](artifacts/design/blue-gold-icons/navigation-comparison.png)。原稿导航区域为 1392 × 127，实机窗口为 1536 × 1024；实机顶部 1536 × 137 归一到 1392 × 124，均选中「大地图」。
- [图标库](artifacts/design/blue-gold-icons/icon-sheet.png)、[补充图标](artifacts/design/blue-gold-icons/supplemental-sheet.png)，分别包含原稿提取的 25 个透明 PNG 和同风格补充的 16 个 PNG。
- [首页](artifacts/design/blue-gold-icons/runtime-home.png)、[角色展柜](artifacts/design/blue-gold-icons/runtime-showcase.png)、[胡桃角色面板](artifacts/design/blue-gold-icons/runtime-character-panel.png)、[云服务](artifacts/design/blue-gold-icons/runtime-cloud.png)、[Wiki](artifacts/design/blue-gold-icons/runtime-wiki.png)、[祈愿分析](artifacts/design/blue-gold-icons/runtime-wishes.png)、[大地图](artifacts/design/blue-gold-icons/runtime-map.png)、[设置](artifacts/design/blue-gold-icons/runtime-settings.png)。
- [992 × 705 窄窗口实机](artifacts/design/blue-gold-icons/runtime-compact.png)。使用原生窗口物理像素采集，未使用网页缩放。

## 发现与复测

- [初轮导航对照](artifacts/design/blue-gold-icons/navigation-comparison-initial.png)中，导航图标和文字相较原稿偏小，影响蓝金星徽视觉识别。将图标设计尺寸从 26 提升为 42 DIP、标签字号从 15 提升为 19 DIP，并调整按钮高度、留白和窄窗等比缩放。最终对照中七个图标的视觉大小与布局比例接近原稿，浅蓝选中态和底部蓝线都清晰可见，窄窗下全部入口可见。
- 原稿中的体力、签到、陪伴、凭证、操作与装备类别图标保留蓝色轮廓、金色细节及独立透明背景。现有游戏标志、人物、装备与 Wiki 分类插画保留对应素材。原稿未规定的导入、外链、可见性等标记补充同风格素材。
- 原生窗口的系统标题栏和渲染插值、现有页面实际数据与设计板示例存在少量差异。图标未发现影响识别的裁切或缺失。

## 功能验证

- Build 与 Run 通过，均为 0 警告、0 错误；41 张资源文件和测试目录中的副本 SHA-256 一致，56 处固定 XAML 图标引用均存在。
- 在真实登录账号下逐一切换七个导航入口，并验证角色展柜打开角色面板。首页、角色面板和祈愿分析展示真实数据。云服务沿用已明确标注的示例数据。
- 地图使用官方分类图标优先，缺失时按分类提供蓝金图标。游戏内遮罩依赖国际服游戏进程，本次没有启动游戏联调；登录表单的密码图标状态绑定已构建通过，未再次执行在线登录流程。

final result: passed

---

# 设置页与资源管理验收

以用户提供的 1536 × 1024 设置页原稿为基准，实际 WinUI 窗口采集相同客户区尺寸。

- [原稿与实机对照](artifacts/design/settings-redesign/implemented-comparison.png) · [默认外观实机](artifacts/design/settings-redesign/runtime-appearance-default.png) · [资源管理实机](artifacts/design/settings-redesign/runtime-resource-check.png)。
- 核对统一顶部导航、左栏分类、表单卡片、蓝色选中状态、布局预览插图、壁纸及按钮的间距。外观正文两卡片顶边分别为 y=247、607，第二张卡片底边 y=995。新增资源管理分类，与其余设置共用相同导航。
- 确认分离布局、融合布局、恢复默认壁纸、重新应用原壁纸、100% 与 110% 界面缩放及分类搜索有效。测试后恢复用户原布局、壁纸与缩放。所有七个原有设置分类均可打开。
- 真实资源清单包含角色头像 325 个、角色面板素材 1,808 个、计算引擎与规则 1,751 个、Wiki 图鉴素材 73 个，共 3,957 个文件、138.69 MB。逐分类 SHA-256 校验无缺失、无损坏。
- 通过设置界面将 73 个 Wiki 资源备份到项目隔离目录，使用该备份执行修复检查；未人为破坏安装文件。通过文件选择器导入真实角色的 Q 版头像并确认生成 PNG，再从界面恢复内置头像，测试覆盖文件已清除。
- `scripts/dev.ps1 Build`、`scripts/dev.ps1 Run` 通过，最终构建无警告、无错误。`scripts/dev.ps1 Publish` 通过，发布清单 3,959 项包含 Node 运行时，全部文件存在，两个运行时文件哈希一致。
- 当前设置中的云服务仍为示例状态，游戏内快捷键设置已接入，但未启动国际服游戏进行浮窗联调。系统原生控件可以跟随系统主题，现有整套应用的自定义深色视觉未重新设计。

final result: passed with verification scope above

---

# 精简版与本机签到验收

- 登录恢复后默认进入角色展柜，主导航只有角色展柜、每日签到、祈愿分析和软件更新；背景固定为默认云层，顶部导航选中项使用浅蓝填充。原有首页、地图、Wiki、壁纸引擎、全局搜索及云服务已从应用编译和导航中移除。
- [首次资源下载](artifacts/design/lean-release/startup-05.png)：从私有 GitHub Release 下载 188,361,957 字节的独立业务包，3,887 个文件逐一校验并安装至内容版本目录。检查本机 `.verified` 标记成功。
- [角色展柜](artifacts/design/lean-release/showcase.png)、[原神面板](artifacts/design/lean-release/genshin-panel-final.png)、[星穹铁道面板](artifacts/design/lean-release/starrail-panel-final.png)、[绝区零面板](artifacts/design/lean-release/zenless-panel-final.png)与[祈愿分析](artifacts/design/lean-release/wish-analysis.png)使用实际绑定账号及真实存档；未返回的装备显示暂无数据。
- [每日签到](artifacts/design/lean-release/daily-checkin-final.png)读取实际 Windows 时区 China Standard Time，三款游戏的官方状态都为已经签到，显示三项完成。无界面入口在计划时间前正常退出；Windows 计划任务使用临时禁用任务验证每日 05:30、登录触发及迟到运行规则。实际跨越 05:30 的定时签到需在真实时间到达且有未签到游戏时验收。
- [软件更新](artifacts/design/lean-release/software-update-final.png)使用真实仓库检查，当前没有新应用版本。独立测试覆盖版本选择、私库下载、续传、摘要校验、安装交换及失败回滚。
- 已构建独立资源包与自包含开发版程序 ZIP，程序压缩包为 104,958,892 字节。未创建正式应用版本标签或发布记录。
