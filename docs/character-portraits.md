# 角色头像素材库

```text
src/WinUI3Starter/Assets/Characters/
├── manifest.json                 上游版本、角色 ID 和素材来源
├── upstream-LICENSE.txt          上游版权声明
├── gs/{id}/                      原神上游头像
│   ├── face.png                   普通头像
│   └── face-q.png                 上游 Q 版，按角色提供
├── sr/{id}/                      崩坏：星穹铁道上游头像，文件命名同上
└── overrides/{game}/{id}/         已审核入库的本地 Q 版
    ├── face-q.png
    └── provenance.json            源图、参考角色与生成记录
```

`game` 取 `gs` 或 `sr`，`id` 使用 HoYoLAB 的数字角色 ID。存入透明 PNG 时保留原始长宽比，最长边不超过 256 像素。上游索引记录固定的提交编号与原始文件的 Git blob 校验值。

展柜按角色 ID 依次尝试上游 Q 版、本地 Q 版、上游普通头像和官方接口头像。绝区零使用官方接口头像。角色归属、等级和角色列表仍来自已登录账号的接口。

## 新增本地 Q 版

将审核通过的图片存为 `overrides/{game}/{id}/face-q.png`。展柜按该格式自动匹配，构建和发布会递归打包，无需为每个角色修改代码或上游 `manifest.json`。将 `provenance.json` 与图片同目录存档。添加新图后重新构建并启动桌面应用即可查看。

## 更新上游素材

安装 Pillow 11.3.0 后，从项目根目录执行下列命令，将示例编号替换成待导入的上游提交。

```powershell
python scripts/sync-character-portraits.py d0048a0ac0459fc2739279fb020cd977f3afbdbe
```

下载缓存位于 `.local/character-assets`。缺少 Q 版的角色清单及补图任务写入 `artifacts/design/character-showcase`。同步时按可校验的上游目录快照统计。上游版权声明见素材目录中的 `upstream-LICENSE.txt`。
