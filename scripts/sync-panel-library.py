"""按 Git 快照同步面板素材，保留原版路径并生成按游戏、类型和 ID 检索的索引。"""

import argparse
import hashlib
import json
import os
import re
import shutil
import subprocess
import tempfile
from pathlib import Path, PurePosixPath


ROOT = Path(__file__).resolve().parents[1]
DEST = ROOT / "artifacts" / "asset-library" / "panels"
GAMES = ("gs", "sr")
IMAGE_TYPES = {".png", ".webp", ".jpg", ".jpeg", ".gif", ".svg", ".avif"}
MIAO_SCOPE = ("LICENSE", "README.md", "package.json", "resources", "models", "components", "config", "tools")


def git(checkout, *args):
    return subprocess.run(("git", "-C", str(checkout), *args), check=True, stdout=subprocess.PIPE).stdout


def write_json(path, value):
    path.write_text(json.dumps(value, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def replace_json(path, value):
    with tempfile.NamedTemporaryFile(dir=path.parent, prefix=".index-", delete=False) as pending:
        temporary = Path(pending.name)
    try:
        write_json(temporary, value)
        os.replace(temporary, path)
    finally:
        temporary.unlink(missing_ok=True)


def json_file(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def relative(root, path):
    return path.relative_to(root).as_posix()


def sources(checkout, filters, skip=()):
    """只搬运版本控制中的文件，跳过 Git 元数据、目录链接和未提交内容。"""
    tree = git(checkout, "ls-tree", "-r", "-z", "HEAD", "--", *filters)
    for entry in tree.split(b"\0"):
        if not entry:
            continue
        spec, name = entry.split(b"\t", 1)
        mode, kind, digest = spec.decode("ascii").split()
        path = PurePosixPath(name.decode("utf-8"))
        if path.as_posix() in skip:
            continue
        if mode not in {"100644", "100755"} or kind != "blob" or path.is_absolute() or ".." in path.parts:
            raise ValueError(f"不支持的上游文件：{path}")
        with (checkout / path).open("rb") as source:
            data = source.read()
        blob = f"blob {len(data)}\0".encode("ascii") + data
        if hashlib.sha1(blob).hexdigest() != digest:
            # Windows Git 可能将文本签出成 CRLF；归档以 Git blob 为准。
            data = git(checkout, "cat-file", "blob", digest)
        yield path, data


def append_verified(checkout, output, files):
    known = {item["path"] for item in files}
    for path, data in sources(checkout, MIAO_SCOPE, known):
        target = output / path
        target.parent.mkdir(parents=True, exist_ok=True)
        if target.is_file() and target.read_bytes() != data:
            raise ValueError(f"归档已有不同内容：{target}")
        if not target.is_file():
            target.write_bytes(data)
        files.append({"path": path.as_posix(), "bytes": len(data), "sha256": hashlib.sha256(data).hexdigest()})
    files.sort(key=lambda item: item["path"])


def folder_record(root, folder, record):
    files = sorted(file for file in folder.rglob("*") if file.is_file())
    return {"name": record["name"], "directory": relative(root, folder),
            "images": [relative(root, file) for file in files if file.suffix.lower() in IMAGE_TYPES],
            "rules": [relative(root, file) for file in files if file.suffix in {".js", ".json"}]}


def collect_items(root, game):
    meta = root / "resources" / f"meta-{game}"
    characters = {}
    for identifier, item in json_file(meta / "character" / "data.json").items():
        if item.get("name"):
            characters[identifier] = folder_record(root, meta / "character" / item["name"], item)

    equipment = {}
    weapon_files = sorted((meta / "weapon").glob("*/data.json"))
    if (meta / "weapon" / "data.json").is_file():
        weapon_files.append(meta / "weapon" / "data.json")
    for file in weapon_files:
        for identifier, item in json_file(file).items():
            if item.get("name"):
                base = file.parent / item["type"] if game == "sr" else file.parent
                equipment[identifier] = folder_record(root, base / item["name"], item)

    sets = {}
    for identifier, item in json_file(meta / "artifact" / "data.json").items():
        if not item.get("name"):
            continue
        folder = meta / "artifact" / item["name"]
        if not folder.is_dir():
            folder = meta / "artifact" / "imgs" / item["name"]
        sets[identifier] = folder_record(root, folder, item)
        pieces = {}
        for slot, piece in (item.get("idxs") or {}).items():
            if not isinstance(piece, dict) or not piece.get("name"):
                continue
            icon = folder / (f"arti-{slot}.webp" if game == "sr" else f"{slot}.webp")
            variants = piece.get("ids", {}) if game == "sr" else {str(piece["id"]): None} if piece.get("id") else {}
            for piece_id, rarity in variants.items():
                pieces[piece_id] = {"name": piece["name"], "slot": int(slot), "rarity": rarity,
                                    "icon": relative(root, icon) if icon.is_file() else None}
        sets[identifier]["pieces"] = pieces
    score = sorted(relative(root, file) for file in meta.rglob("*mark*.js"))
    return {"characters": characters, "equipment": equipment, "sets": sets, "scoreRules": score}


def build_library(checkout, revision):
    commit = git(checkout, "rev-parse", "HEAD").decode().strip()
    if revision != commit:
        raise ValueError(f"上游快照不匹配：期望 {revision}，实际 {commit}")
    DEST.mkdir(parents=True, exist_ok=True)
    output = DEST / "miao-plugin" / commit
    output.parent.mkdir(parents=True, exist_ok=True)
    if output.exists():
        manifest = json_file(output / "manifest.json")
        for item in manifest["files"]:
            file = output / item["path"]
            if not file.is_file() or hashlib.sha256(file.read_bytes()).hexdigest() != item["sha256"]:
                raise ValueError(f"素材库快照校验失败：{file}")
        append_verified(checkout, output, manifest["files"])
        replace_json(output / "manifest.json", manifest)
        replace_json(output / "catalog.json", {
            "schema": 1, "revision": commit, "games": {game: collect_items(output, game) for game in GAMES},
        })
        print(f"已验证 {len(manifest['files'])} 个现有素材：{output}")
        return
    with tempfile.TemporaryDirectory(prefix=".sync-", dir=output.parent) as stage:
        staged = Path(stage) / "library"
        staged.mkdir()
        files = []
        append_verified(checkout, staged, files)
        catalog = {game: collect_items(staged, game) for game in GAMES}
        write_json(staged / "catalog.json", {"schema": 1, "revision": commit, "games": catalog})
        write_json(staged / "manifest.json", {
            "schema": 1, "repository": "https://github.com/yoimiya-kokomi/miao-plugin",
            "revision": commit, "files": files,
        })
        os.replace(staged, output)
    print(f"已归档 {len(files)} 个原始文件：{output}")
    for game, items in catalog.items():
        print(f"{game}: 角色 {len(items['characters'])}，武器或光锥 {len(items['equipment'])}，套装 {len(items['sets'])}")


def build_zzz_library(source, license_path):
    files = [(relative(source, file), file) for file in sorted(source.rglob("*")) if file.is_file()]
    files.append(("LICENSE", license_path))
    catalog = {"characters": {}, "equipment": {}, "sets": {}, "scoreRules": ["map/EquipScore.json"]}
    hashes = [{"path": name, "bytes": file.stat().st_size, "sha256": hashlib.sha256(file.read_bytes()).hexdigest()}
              for name, file in files]
    revision = "sha256-" + hashlib.sha256(json.dumps(hashes, ensure_ascii=False).encode("utf-8")).hexdigest()
    output = DEST / "zzz-plugin" / revision
    output.parent.mkdir(parents=True, exist_ok=True)
    if output.exists():
        for item in hashes:
            path = output / item["path"]
            if not path.is_file() or hashlib.sha256(path.read_bytes()).hexdigest() != item["sha256"]:
                raise ValueError(f"绝区零素材文件校验失败：{path}")
        print(f"已验证 {len(hashes)} 个绝区零素材：{output}")
        return

    def normalized(value):
        return re.sub(r"[·•「」『』【】\s_-]", "", str(value)).casefold()

    with tempfile.TemporaryDirectory(prefix=".sync-", dir=output.parent) as stage:
        staged = Path(stage) / "library"
        staged.mkdir()
        for name, origin in files:
            file = staged / name
            file.parent.mkdir(parents=True, exist_ok=True)
            file.write_bytes(origin.read_bytes())
        damage_root = staged / "damage" / "character"
        damage_folders = {normalized(path.name): path for path in sorted(damage_root.iterdir()) if path.is_dir()}
        for identifier, item in json_file(staged / "map" / "PartnerId2Data.json").items():
            matches = (damage_folders.get(normalized(item.get(key, ""))) for key in ("name", "full_name", "en_name"))
            folder = next((path for path in matches if path), None)
            name = item.get("full_name") or item.get("name") or identifier
            catalog["characters"][identifier] = folder_record(staged, folder, {"name": name}) if folder else {
                "name": name, "directory": "map", "images": [], "rules": ["map/PartnerId2Data.json"],
            }
        for kind, map_file, name_key in (("equipment", "WeaponId2Data.json", "Name"), ("sets", "SuitData.json", "name")):
            for identifier, item in json_file(staged / "map" / map_file).items():
                catalog[kind][identifier] = {"name": item.get(name_key) or identifier, "directory": "map",
                                             "images": [], "rules": [f"map/{map_file}"]}
        write_json(staged / "catalog.json", {"schema": 1, "revision": revision, "games": {"zzz": catalog}})
        write_json(staged / "manifest.json", {"schema": 1, "repository": "HadalBot / 内置 ZZZ-Plugin",
                                               "revision": revision, "files": hashes})
        os.replace(staged, output)
    print(f"已归档 {len(hashes)} 个绝区零素材：{output}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("checkout", type=Path, help="miao-plugin 已检出的本地 Git 目录")
    parser.add_argument("revision", help="必须匹配的完整上游提交号")
    parser.add_argument("--zzz-source", type=Path, help="可选的 HadalBot 内置 ZZZ-Plugin 资源目录")
    parser.add_argument("--zzz-license", type=Path, help="可选的 ZZZ-Plugin 版权声明文件")
    args = parser.parse_args()
    if bool(args.zzz_source) != bool(args.zzz_license):
        parser.error("--zzz-source 和 --zzz-license 需要同时提供")
    build_library(args.checkout.resolve(), args.revision)
    if args.zzz_source:
        build_zzz_library(args.zzz_source.resolve(), args.zzz_license.resolve())


if __name__ == "__main__":
    main()
