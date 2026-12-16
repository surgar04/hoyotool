# 角色面板计算引擎

`CharacterCalculationEngine` 接收 HoYoLAB 角色详情，计算面板属性、装备评分和伤害。评分与伤害分别返回结果或错误。面板可以在缺少装备时继续显示可用属性和伤害。`HoyolabAccounts.ReadCharacterPanelAsync` 通过已绑定账号获取详情，复用已有鉴权和星铁签名请求。计算过程在本地执行，输入为角色详情和选填的词条推荐，不传递账号凭证。

| 游戏 | 评分 | 伤害 |
| --- | --- | --- |
| 原神 | 五件圣遗物主副词条、权重、单件评级、套装、总分和有效强化 | 复用喵喵角色专属倍率、武器、套装、增益、反应及通用倍率；支持原插件的四角色排轴累计 |
| 崩坏：星穹铁道 | 四件隧洞遗器加两件位面饰品，保留位面球非元素主词条修补 | 复用角色专属及通用规则，支持强化形态、行迹和记忆灵；支持原插件的四角色排轴累计 |
| 绝区零 | 六件驱动盘、代理人权重、职业回退、强化命中、单件和整套评级 | 按原插件估算技能及异常伤害，返回 `estimate`、`reference` 或 `unavailable` |

排轴沿用原插件的定义，即按伤害行和动作次数累计。它没有动态队友增益、战斗时序或行动条模型。绝区零的估算保留原插件的限制，不模拟触发型影画、音擎、套装和队伍增益。原插件委托给 YSHelper 服务的外部计算不属于本地规则，程序不会自动向第三方上传角色数据。

```csharp
var engine = new CharacterCalculationEngine();
var input = await accounts.ReadCharacterPanelAsync(accountNo, Game.Genshin, "10000046", ct);
var panel = await engine.CalculateAsync(input, enemyLevel: 103, cancellationToken: ct);
var equipmentScore = panel.Score?.Value;
var damageRows = panel.Damage?.Value?.Damages;
```

排轴使用 `CalculateRotationAsync(game, rotation, members, ...)`。`members` 以排轴采用的名称为键，值为该角色的官方详情，支持 `胡桃:@1×2，行秋:EQ，夜兰:EQ，钟离:长E` 等写法。`@序号` 精确选择伤害行；无法匹配的动作会在返回的 `Warnings` 中列出。

原神与星铁单角色面板默认敌人等级为 103；排轴默认原神 103、星铁 95，均沿用原项目，可以传入自定义等级。

## 运行与测试

计算代码和兼容规则在 `src/WinUI3Starter/PanelEngine/`。通用协议与 .NET 调用在 `Calculations/`，与窗口、视图、商店和账号凭证分离。引擎使用 HadalBot 内置的喵喵运行时与绝区零兼容数据来保持数值一致；上游完整素材库另有独立版本，不随脚本自动替换已校验的计算规则。

开发机使用 PATH 上的 Node.js。`scripts/dev.ps1 Publish` 将 Node.js 24 x64 和计算规则一同打包，发布版优先使用包内运行时。`node scripts/test-panel-engine.mjs` 运行离线数值及协议回归。

## 面板素材库

```text
artifacts/asset-library/panels/
├── miao-plugin/{Git提交}/
│   ├── catalog.json        按 gs / sr、类型和游戏 ID 查询
│   ├── manifest.json       原始文件路径、字节数与 SHA-256
│   ├── resources/          完整上游素材，原路径和原画质
│   └── models/、components/、config/、tools/  上游模型和核心规则
└── zzz-plugin/{内容校验版本}/
    ├── catalog.json、manifest.json
    ├── damage/            角色、音擎、套装倍率和规则
    ├── map/               代理人、装备、驱动盘、异常和评分权重
    └── images/            内置兼容资源提供的本地图像
```

`PanelAssetLibrary` 打开一个版本目录，`Find(game, kind, id)` 读取角色、武器/光锥/音擎或套装，`OpenAsset(relativePath)` 按需读取已登记原图。圣遗物与遗器以套装 ID 建索引，同时记录槽位、单件 ID、稀有度和图标。展柜头像仍使用现有 `Assets/Characters` 素材库及本地补图规则。

完整原图单独归档于 D 盘生成目录。WinUI 发布包内提供计算代码和数据，角色面板以后可以按需获取完整原图库。同步器以指定提交的 Git blob 为准，校验所有源文件并生成索引。miao-plugin 的代码许可、素材来源说明，以及 ZZZ-Plugin 和 Node.js 的许可文件随各自目录保留。

```powershell
git clone --branch master https://github.com/yoimiya-kokomi/miao-plugin.git .local/panel-migration/miao-full
git -C .local/panel-migration/miao-full checkout --detach 1b4ec2a9a18ebcbfd0a5ad6438fc0ebcb88ecf3c
python scripts/sync-panel-library.py .local/panel-migration/miao-full 1b4ec2a9a18ebcbfd0a5ad6438fc0ebcb88ecf3c
```

还可以传入 `--zzz-source <HadalBot内置zzz-plugin目录>` 和 `--zzz-license <ZZZ-Plugin/LICENSE>` 导入绝区零的兼容素材。
