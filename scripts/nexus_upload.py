#!/usr/bin/env python3
"""Nexus Mods Upload API v3 发布助手（内部工具）。

用法：
  export NEXUS_API_KEY=...        # 或写入 ~/.config/nexus_api_key
  python3 scripts/nexus_upload.py inspect
  python3 scripts/nexus_upload.py upload --file dist/ModManager-2.0.0.zip \
      --version 2.0.0 --name "ModManager 2.0.0" --file-id <v3 mod-file id> \
      --description "..." --changelog-file /path/changelog.txt

流程：POST /v3/uploads → PUT presigned URL → POST /v3/uploads/{id}/finalise →
轮询 state == available → POST /v3/mod-files/{file_id}/versions →
POST /v3/mods/{mod_id}/changelogs（--no-changelog 可跳过）。
API Key 只发给 api.nexusmods.com，不发给 presigned URL。
"""
import argparse
import base64
import hashlib
import json
import os
import sys
import time
import urllib.error
import urllib.request

BASE = "https://api.nexusmods.com/v3"
GAME = "stardewvalley"
PAGE_MOD_ID = "56906"
KEY = os.environ.get("NEXUS_API_KEY", "").strip()


def _load_key():
    global KEY
    if KEY:
        return KEY
    path = os.path.expanduser("~/.config/nexus_api_key")
    if os.path.isfile(path):
        KEY = open(path, encoding="utf-8").read().strip()
    return KEY


def _api(method, path, body=None, auth=True, timeout=60):
    url = path if path.startswith("http") else BASE + path
    data = None
    headers = {"Accept": "application/json", "User-Agent": "ModManager-release-script/1.0"}
    if body is not None:
        data = json.dumps(body).encode("utf-8")
        headers["Content-Type"] = "application/json"
    if auth:
        headers["apikey"] = KEY
    req = urllib.request.Request(url, data=data, headers=headers, method=method)
    try:
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            raw = resp.read().decode("utf-8", "replace")
            return resp.status, (json.loads(raw) if raw.strip() else None)
    except urllib.error.HTTPError as exc:
        raw = exc.read().decode("utf-8", "replace")
        return exc.code, {"_http_error": raw[:600]}


def _must(step, status, payload, ok=(200, 201, 202, 204)):
    if status not in ok:
        print(f"[{step}] HTTP {status}: {json.dumps(payload, ensure_ascii=False)[:700]}")
        sys.exit(1)
    return payload


def resolve_mod_id():
    st, p = _api("GET", f"/games/{GAME}/mods/{PAGE_MOD_ID}")
    _must("resolve mod", st, p)
    return str(p["data"]["id"])


def cmd_inspect(_args):
    mod_id = resolve_mod_id()
    print("v3 mod id:", mod_id)
    st, p = _api("GET", f"/mods/{mod_id}/files")
    _must("list files", st, p)
    data = p.get("data", p)
    print(json.dumps(data, ensure_ascii=False, indent=1)[:4000])


def cmd_edit(args):
    """改模组页 summary / description（只提交提供的字段）。"""
    mod_id = resolve_mod_id()
    body = {}
    if args.summary:
        body["summary"] = args.summary
    if args.summary_file:
        body["summary"] = open(args.summary_file, encoding="utf-8").read().strip()
    if args.description_file:
        body["description"] = open(args.description_file, encoding="utf-8").read().strip()
    if not body:
        print("没有要改的字段（--summary / --summary-file / --description-file 至少一个）")
        sys.exit(2)
    if "summary" in body and len(body["summary"]) > 350:
        print("summary 超过 350 字符:", len(body["summary"]))
        sys.exit(2)
    st, p = _api("PATCH", f"/mods/{mod_id}", body)
    _must("edit mod", st, p, ok=(200, 201, 204))
    print("PATCH", st, "| fields:", ", ".join(body))
    st, p = _api("GET", f"/mods/{mod_id}")
    _must("get mod", st, p)
    d = p["data"]
    print("now: version", d.get("version"), "| description", len(d.get("description") or ""), "chars")


def _upload_blob(file_path, filename):
    raw = open(file_path, "rb").read()
    md5_hex = hashlib.md5(raw).hexdigest()
    md5_b64 = base64.b64encode(hashlib.md5(raw).digest()).decode("ascii")
    size = len(raw)
    assert size <= 100 * 1024 * 1024, "zip > 100 MiB，需走 multipart（此脚本未实现）"

    st, p = _api("POST", "/uploads", {"size_bytes": size, "filename": filename, "md5": md5_hex})
    _must("create upload", st, p)
    up = p["data"]
    upload_id = up["id"]
    presigned = up["presigned_url"]
    print("upload session:", upload_id, "size:", size, "md5:", md5_hex)

    req = urllib.request.Request(
        presigned,
        data=raw,
        method="PUT",
        headers={
            "Content-Disposition": f'attachment; filename="{filename}"',
            "Content-MD5": md5_b64,
            "Content-Type": "application/octet-stream",
        },
    )
    try:
        with urllib.request.urlopen(req, timeout=300) as resp:
            print("PUT presigned:", resp.status)
    except urllib.error.HTTPError as exc:
        print("PUT presigned failed:", exc.code, exc.read().decode("utf-8", "replace")[:400])
        sys.exit(1)

    st, p = _api("POST", f"/uploads/{upload_id}/finalise")
    _must("finalise", st, p)

    delay, state = 2.0, None
    for attempt in range(60):
        st, p = _api("GET", f"/uploads/{upload_id}")
        _must("poll upload", st, p)
        state = p.get("data", {}).get("state")
        print(f"  poll {attempt + 1}: {state}")
        if state == "available":
            return upload_id
        if state in ("failed", "error", "cancelled"):
            _must("poll upload", 500, p)
        time.sleep(delay)
        delay = min(delay * 1.5, 30)
    print("upload did not reach available, last state:", state)
    sys.exit(1)


def cmd_upload(args):
    mod_id = resolve_mod_id()
    file_path = args.file
    filename = os.path.basename(file_path)

    st, p = _api("GET", f"/mods/{mod_id}/files")
    _must("list files", st, p)
    files = p.get("data", {}).get("mod_files", [])
    file_id = args.file_id
    if not file_id:
        if len(files) == 1:
            file_id = files[0]["id"]
        else:
            print("模组有多个 file 条目，请用 --file-id 指定：")
            for f in files:
                print(" ", f.get("id"), "|", f.get("name"))
            sys.exit(1)
    print("target mod-file id:", file_id, "| mod id:", mod_id)

    upload_id = _upload_blob(file_path, filename)

    desc = args.description
    assert len(desc) <= 255, f"description 超过 255 字符（{len(desc)}）"
    body = {
        "upload_id": upload_id,
        "name": args.name,
        "version": args.version,
        "file_category": "main",
        "description": desc,
        "update_mod_version": True,
    }
    if args.archive_existing:
        body["archive_existing_file"] = True
    st, p = _api("POST", f"/mod-files/{file_id}/versions", body)
    print("create version ->", st, json.dumps(p, ensure_ascii=False)[:500])
    _must("create version", st, p)

    if args.changelog_file and not args.no_changelog:
        text = open(args.changelog_file, encoding="utf-8").read().strip()
        assert 1 <= len(text) <= 65535, "changelog 长度不合法"
        st, p = _api("POST", f"/mods/{mod_id}/changelogs", {"version": args.version, "changelog": text})
        print("changelog ->", st, json.dumps(p, ensure_ascii=False)[:300])
        _must("add changelog", st, p)
    print("DONE")


def main():
    ap = argparse.ArgumentParser()
    sub = ap.add_subparsers(dest="cmd", required=True)
    sub.add_parser("inspect")
    ed = sub.add_parser("edit")
    ed.add_argument("--summary", default="")
    ed.add_argument("--summary-file", default="")
    ed.add_argument("--description-file", default="")
    up = sub.add_parser("upload")
    up.add_argument("--file", required=True)
    up.add_argument("--version", required=True)
    up.add_argument("--name", required=True)
    up.add_argument("--file-id", default="")
    up.add_argument("--description", default="")
    up.add_argument("--changelog-file", default="")
    up.add_argument("--archive-existing", action="store_true")
    up.add_argument("--no-changelog", action="store_true")
    args = ap.parse_args()
    if not _load_key():
        print("缺少 NEXUS_API_KEY（环境变量或 ~/.config/nexus_api_key）")
        sys.exit(2)
    if args.cmd == "inspect":
        cmd_inspect(args)
    elif args.cmd == "edit":
        cmd_edit(args)
    else:
        cmd_upload(args)


if __name__ == "__main__":
    main()
