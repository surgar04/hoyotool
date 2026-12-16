"""同步固定版本的公开头像，只归档来源、角色 ID 和图像。"""

import argparse
import hashlib
import io
import json
import re
import time
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from urllib.error import HTTPError, URLError
from urllib.parse import quote
from urllib.request import Request, urlopen

from PIL import Image

REPOSITORY = "yoimiya-kokomi/miao-plugin"
ROOT = Path(__file__).resolve().parents[1]
GAMES = {"gs": "原神", "sr": "崩坏：星穹铁道"}
FACE_PATH = re.compile(r"^resources/meta-(gs|sr)/character/([^/]+)/imgs/(face(?:-q)?)\.webp$")


def request(url):
    for attempt in range(3):
        try:
            with urlopen(Request(url, headers={"User-Agent": "HoYoTool asset sync"}), timeout=25) as response:
                return response.read()
        except HTTPError as error:
            if attempt == 2 or error.code < 500:
                raise
        except (TimeoutError, URLError):
            if attempt == 2:
                raise
        time.sleep(attempt + 1)


def write_json(destination, value):
    destination.write_text(json.dumps(value, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def git_blob(data):
    return hashlib.sha1(f"blob {len(data)}\0".encode() + data).hexdigest()


def import_image(job):
    url, sha, cache, target = job
    raw = cache.read_bytes() if cache.is_file() else b""
    if git_blob(raw) != sha:
        raw = request(url)
        if git_blob(raw) != sha:
            raise ValueError(f"上游文件校验失败 {url}")
        cache.write_bytes(raw)
    with Image.open(io.BytesIO(raw)) as source:
        picture = source.convert("RGBA")
        picture.thumbnail((256, 256), Image.Resampling.LANCZOS)
        picture.save(target, optimize=True)


def run(revision):
    if not re.fullmatch(r"[a-f0-9]{40}", revision):
        raise ValueError("请使用完整的 Git 提交编号")
    base = f"https://raw.githubusercontent.com/{REPOSITORY}/{revision}"
    api = f"https://api.github.com/repos/{REPOSITORY}/git/trees/{revision}?recursive=1"
    cache_root = ROOT / ".local" / "character-assets"
    cache_root.mkdir(parents=True, exist_ok=True)
    tree_cache = cache_root / "tree.json"
    tree = json.loads(tree_cache.read_bytes()) if tree_cache.is_file() else {}
    if tree.get("sha") != revision:
        tree = json.loads(request(api))
        write_json(tree_cache, tree)
    if tree.get("truncated"):
        raise ValueError("上游目录返回不完整，无法准确统计")
    paths = {item["path"]: item["sha"] for item in tree["tree"] if item["type"] == "blob"}
    cache = cache_root / "blobs"
    cache.mkdir(parents=True, exist_ok=True)
    library = ROOT / "src" / "WinUI3Starter" / "Assets" / "Characters"
    report = ROOT / "artifacts" / "design" / "character-showcase"
    report.mkdir(parents=True, exist_ok=True)
    pictures = {game: {} for game in GAMES}
    for path in paths:
        match = FACE_PATH.fullmatch(path)
        if match:
            game, folder, variant = match.groups()
            pictures[game].setdefault(folder, {})[variant] = path

    catalog = {}
    jobs = []
    missing = {}
    for game in GAMES:
        prefix = f"resources/meta-{game}/character"
        metadata = json.loads(request(f"{base}/{prefix}/data.json"))
        folders_by_id = {}
        used = set()
        for identifier, entry in metadata.items():
            if entry.get("name") in pictures[game]:
                folders_by_id[identifier] = entry["name"]
                used.add(entry["name"])
        # 个别改名或形态变体用文件夹的元数据对回原始 ID。
        for folder in sorted(pictures[game].keys() - used):
            path = f"{prefix}/{folder}/data.json"
            if path in paths:
                entry = json.loads(request(f"{base}/{quote(path)}"))
                identifier = str(entry.get("id", ""))
                if identifier in metadata:
                    folders_by_id.setdefault(identifier, folder)

        catalog[game] = {}
        missing[game] = []
        identifiers = sorted((key for key in metadata if key.isdecimal()), key=int)
        for identifier in identifiers:
            entry = metadata[identifier]
            if not entry.get("name"):
                continue
            folder = folders_by_id.get(identifier)
            versions = pictures[game].get(folder, {})
            character = {"name": entry["name"], "element": entry.get("elem", ""), "portraits": {}}
            target = library / game / identifier
            if versions:
                target.mkdir(parents=True, exist_ok=True)
            for variant, path in sorted(versions.items()):
                digest = paths[path]
                jobs.append((f"{base}/{quote(path)}", digest, cache / digest, target / (variant + ".png")))
                character["portraits"][variant] = {"path": f"{game}/{identifier}/{variant}.png", "source": path, "sha": digest}
            if "face-q" not in versions:
                missing[game].append({"id": identifier, "name": entry["name"], "hasNormal": "face" in versions})
            catalog[game][identifier] = character

    with ThreadPoolExecutor(max_workers=8) as pool:
        for _ in pool.map(import_image, jobs):
            pass
    write_json(library / "manifest.json", {"schema": 1, "repository": REPOSITORY, "revision": revision, "games": catalog})
    (library / "upstream-LICENSE.txt").write_bytes(request(f"{base}/LICENSE"))
    write_report(report, catalog, missing, revision)


def write_report(directory, catalog, missing, revision):
    lines = ["# 缺少 Q 版头像的角色", "", f"上游版本 {revision}。按元数据中的角色 ID 统计。", ""]
    queue = []
    templates = []
    for game, title in GAMES.items():
        records = catalog[game]
        available = len(records) - len(missing[game])
        lines.extend([f"## {title}", "", f"{len(records)} 个角色中，{available} 个有 Q 版，{len(missing[game])} 个缺少 Q 版。", ""])
        for identifier, record in records.items():
            portraits = record["portraits"]
            if "face-q" in portraits:
                templates.append({"game": game, "id": identifier, "name": record["name"],
                                  "normal": portraits.get("face", {}).get("path"), "chibi": portraits["face-q"]["path"]})
        for category, normal in (("有普通头像", True), ("普通头像也缺失", False)):
            entries = [item for item in missing[game] if item["hasNormal"] == normal]
            lines.extend([f"### {category}（{len(entries)}）", ""])
            lines.extend(f"- {item['name']} · {item['id']}" for item in entries)
            if not entries:
                lines.append("无")
            lines.append("")
        for item in missing[game]:
            if item["hasNormal"]:
                face = records[item["id"]]["portraits"]["face"]["path"]
                queue.append({"game": game, "id": item["id"], "name": item["name"], "input": face,
                              "candidate": f"{game}/{item['id']}/face-q.png"})
        print(f"{title} 元数据 {len(records)}，Q 版 {available}，缺少 Q 版 {len(missing[game])}")
    lines.extend(["## 绝区零", "", "采用官方接口提供的角色头像。未纳入上述两套素材的缺图统计。", ""])
    (directory / "missing-chibi.md").write_text("\n".join(lines), encoding="utf-8")
    write_json(directory / "chibi-jobs.json", {"revision": revision, "templates": templates, "jobs": queue})


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("revision", help="miao-plugin 的 40 位 Git 提交编号")
    run(parser.parse_args().revision)
