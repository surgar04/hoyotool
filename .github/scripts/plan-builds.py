"""Build the push head and each versioned commit at its own SHA."""

import json
import os
import re
import subprocess
from pathlib import Path


number = r"(?:0|[1-9][0-9]*)"
identifier = rf"(?:{number}|[0-9A-Za-z-]*[A-Za-z-][0-9A-Za-z-]*)"
version_pattern = re.compile(
    rf"(?<![0-9A-Za-z_.+-])[vV]?({number}\.{number}\.{number}"
    rf"(?:-{identifier}(?:\.{identifier})*)?)(?![0-9A-Za-z_+-]|\.[0-9A-Za-z_-])"
)


def plan_builds(head, before=None):
    builds = []
    versions = {}
    if before is not None:
        revision = head if before == "0" * 40 else f"{before}..{head}"
        history = subprocess.check_output(
            ["git", "log", "--reverse", "-z", "--format=%H%x00%B", revision]
        ).decode("utf-8", errors="replace").removesuffix("\0")
        records = history.split("\0") if history else []
        for commit, message in zip(records[::2], records[1::2], strict=True):
            matches = set(version_pattern.findall(message))
            if len(matches) > 1:
                raise ValueError(f"Commit {commit} mentions multiple release versions: {sorted(matches)}")
            if matches:
                version = matches.pop()
                if version in versions:
                    raise ValueError(f"v{version} occurs in both {versions[version]} and {commit}")
                versions[version] = commit
                builds.append({"commit": commit, "version": version})
    if not any(build["commit"] == head for build in builds):
        builds.append({"commit": head, "version": ""})
    return {"include": builds}


if __name__ == "__main__":
    event = json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_text(encoding="utf-8"))
    before = event["before"] if os.environ["GITHUB_EVENT_NAME"] == "push" else None
    matrix = plan_builds(os.environ["GITHUB_SHA"], before)
    with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
        print("matrix=" + json.dumps(matrix), file=output)
