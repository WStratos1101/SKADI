#!/usr/bin/env python3
# © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.
# Phase 4 AE game.swf update checker & ActionScript diff watcher for SKADI Raw TCP parity.
# Keeps all third-party SWF/AS3 artifacts strictly inside gitignored .local/aqw_ref/.

import argparse
import difflib
import json
import os
import shutil
import subprocess
import sys
import urllib.request
from pathlib import Path

GAMEVERSION_URL = "https://game.aq.com/game/api/data/gameversion"
GAMEFILES_BASE = "https://game.aq.com/game/gamefiles/"
WATCHED_FILES = [
    "scripts/Game.as",
    "scripts/World.as",
    "scripts/Avatar.as",
    "scripts/InvCat.as",
    "scripts/QFrameMC.as",
]


def fetch_json(url: str) -> dict:
    req = urllib.request.Request(url, headers={"User-Agent": "Mozilla/5.0"})
    with urllib.request.urlopen(req, timeout=20) as resp:
        return json.loads(resp.read().decode("utf-8"))


def download_file(url: str, dest: Path) -> None:
    req = urllib.request.Request(url, headers={"User-Agent": "Mozilla/5.0"})
    with urllib.request.urlopen(req, timeout=60) as resp, open(dest, "wb") as out:
        shutil.copyfileobj(resp, out)


def main() -> int:
    parser = argparse.ArgumentParser(description="Check AQW game.swf version changes and diff core AS3 files.")
    parser.add_argument("--ref-dir", default=".local/aqw_ref", help="Gitignored reference directory")
    parser.add_argument("--update", action="store_true", help="Download, decompile, and diff if a newer SWF exists")
    args = parser.parse_args()

    ref_dir = Path(args.ref_dir).resolve()
    ref_dir.mkdir(parents=True, exist_ok=True)
    cached_meta_path = ref_dir / "gameversion.json"

    cached = json.loads(cached_meta_path.read_text("utf-8")) if cached_meta_path.exists() else {}
    live = fetch_json(GAMEVERSION_URL)

    old_file = cached.get("sFile", "<none>")
    new_file = live.get("sFile", "")
    old_ver = cached.get("sVersion", "<none>")
    new_ver = live.get("sVersion", "")

    print(f"Cached AQW SWF: {old_file} ({old_ver})")
    print(f"Live   AQW SWF: {new_file} ({new_ver})")

    if old_file == new_file and old_ver == new_ver:
        print("STATUS: UP_TO_DATE (no AE client SWF change detected).")
        return 0

    print("STATUS: UPDATE_AVAILABLE — AE published a newer game.swf!")
    if not args.update:
        print("Run with --update to download, decompile via ffdec, and diff watched AS3 files.")
        return 2

    ffdec_jar = ref_dir / "ffdec_bin" / "ffdec.jar"
    java_bin = Path(".local/jdk-21/Contents/Home/bin/java").resolve()
    if not java_bin.exists():
        java_bin = Path(shutil.which("java") or "java")
    if not ffdec_jar.exists():
        print(f"ERROR: ffdec.jar not found at {ffdec_jar}", file=sys.stderr)
        return 1

    new_swf = ref_dir / new_file
    print(f"Downloading {GAMEFILES_BASE}{new_file} -> {new_swf} ...")
    download_file(f"{GAMEFILES_BASE}{new_file}", new_swf)

    old_scripts = ref_dir / "scripts"
    next_scripts = ref_dir / "scripts_next"
    if next_scripts.exists():
        shutil.rmtree(next_scripts)

    cmd = [
        str(java_bin),
        "-Djava.awt.headless=true",
        "-Xmx1024m",
        "-jar",
        str(ffdec_jar),
        "-config",
        "parallelSpeedUp=0",
        "-export",
        "script",
        str(next_scripts),
        str(new_swf),
    ]
    print("Decompiling scripts with ffdec...")
    subprocess.run(cmd, check=True)

    diff_out = ref_dir / f"diff_{old_file}_to_{new_file}.patch"
    diff_chunks = []
    for rel in WATCHED_FILES:
        old_p = old_scripts / rel
        new_p = next_scripts / rel
        old_lines = old_p.read_text("utf-8", errors="replace").splitlines(keepends=True) if old_p.exists() else []
        new_lines = new_p.read_text("utf-8", errors="replace").splitlines(keepends=True) if new_p.exists() else []
        delta = list(difflib.unified_diff(old_lines, new_lines, fromfile=f"a/{rel}", tofile=f"b/{rel}", n=2))
        if delta:
            diff_chunks.extend(delta)
            print(f"  CHANGED: {rel} ({len(delta)} diff lines)")
        else:
            print(f"  UNCHANGED: {rel}")

    diff_out.write_text("".join(diff_chunks), encoding="utf-8")
    print(f"Saved protocol diff to {diff_out}")

    if old_scripts.exists():
        shutil.rmtree(old_scripts)
    next_scripts.rename(old_scripts)
    cached_meta_path.write_text(json.dumps(live), encoding="utf-8")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
