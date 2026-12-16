"""从已归档的原图库生成可随 WinUI 部署的面板图片。"""

import argparse
import json
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

from PIL import Image


ROOT = Path(__file__).resolve().parents[1]
TARGET = ROOT / "src" / "WinUI3Starter" / "Assets" / "PanelMedia"
STAT_KEYS = {
    "hp": "hp", "atk": "atk", "def": "def", "speed": "speed", "cpct": "cpct",
    "cdmg": "cdmg", "stance": "stance", "recharge": "recharge", "heal": "heal",
    "effPct": "effPct", "effDef": "effDef", "mastery": "mastery", "ice": "ice", "dmg": "dmg",
}


def prefer(paths, *names):
    for name in names:
        for path in paths:
            if Path(path).stem == name:
                return path
    return None


def plan(root, catalog):
    jobs = []

    def add(path, target, limit):
        if path is not None and (root / path).is_file():
            jobs.append((root / path, TARGET / target, limit))

    for game, data in catalog["games"].items():
        for identifier, character in data["characters"].items():
            images = character["images"]
            folder = f"{game}/characters/{identifier}"
            add(prefer(images, "preview", "splash", "splash2", "card", "face"), f"{folder}/portrait.png", 520)
            for skill in "aeqt":
                add(prefer(images, f"talent-{skill}"), f"{folder}/{skill}.png", 80)
        for identifier, equipment in data["equipment"].items():
            add(prefer(equipment["images"], "icon", "splash", "awaken"), f"{game}/weapons/{identifier}.png", 132)
        for equipment_set in data["sets"].values():
            for identifier, piece in equipment_set["pieces"].items():
                if game == "sr" and piece["rarity"] != 5:
                    continue
                add(piece["icon"], f"{game}/gear/{identifier}.png", 108)

    icons = root / "resources" / "meta-sr" / "public" / "icons"
    available = {path.stem[5:].lower(): path for path in icons.glob("attr-*.webp")}
    for key, source in STAT_KEYS.items():
        if source.lower() in available:
            add(available[source.lower()], f"stats/{key}.png", 48)
    return jobs


def convert(job):
    source, target, limit = job
    target.parent.mkdir(parents=True, exist_ok=True)
    with Image.open(source) as opened:
        picture = opened.convert("RGBA")
        picture.thumbnail((limit, limit), Image.Resampling.LANCZOS)
        picture.save(target, optimize=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("library", type=Path, help="包含 catalog.json 的素材快照目录")
    parser.add_argument("--zzz-skills", type=Path, help="HadalBot 内置绝区零面板的技能图标目录")
    args = parser.parse_args()
    root = args.library.resolve()
    catalog = json.loads((root / "catalog.json").read_text(encoding="utf-8"))
    jobs = plan(root, catalog)
    if args.zzz_skills:
        for key in ("basic", "dodge", "assist", "special", "chain", "core"):
            icon = args.zzz_skills / f"{key}.webp"
            if icon.is_file():
                jobs.append((icon, TARGET / f"zzz/skills/{key}.png", 80))
    with ThreadPoolExecutor(max_workers=8) as pool:
        for _ in pool.map(convert, jobs):
            pass
    metadata = {"schema": 1, "revision": catalog["revision"], "files": len(jobs)}
    (TARGET / "source.json").write_text(json.dumps(metadata, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"已输出 {len(jobs)} 张面板图片：{TARGET}")


if __name__ == "__main__":
    main()
