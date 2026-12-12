#!/usr/bin/env bash
# 打发布包：dist/ModManager-<version>.zip
# zip 内是顶层目录 ModManager/，只含：
#   ModManager.dll  ModManager.Core.dll  manifest.json  config.json  README.md  i18n/*.json
# 不含 __MACOSX / .DS_Store / bin / obj；用 Python zipfile 打包，跨平台文件名不乱码。
#
# 用法：
#   ./scripts/package.sh             # 先增量构建，再打包
#   ./scripts/package.sh --no-build  # 直接用 dist/Mods/ModManager 里已有的产物打包

set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
cd "$ROOT"

if [[ "${1:-}" != "--no-build" ]]; then
    ./build.sh
fi

SRC="dist/Mods/ModManager"
for f in ModManager.dll ModManager.Core.dll manifest.json config.json i18n/default.json i18n/zh.json; do
    [[ -f "$SRC/$f" ]] || { echo "package: 缺少 $SRC/$f，请先运行 ./build.sh" >&2; exit 1; }
done

VERSION="$(sed -n 's/.*"Version"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' Src/ModManager/manifest.json | head -n1)"
VERSION="${VERSION:-0.0.0}"
ZIP="dist/ModManager-${VERSION}.zip"

STAGE="dist/.package/ModManager"
mkdir -p "$STAGE"
cp "$SRC/ModManager.dll" "$SRC/ModManager.Core.dll" "$SRC/manifest.json" "$SRC/config.json" "$STAGE/"
mkdir -p "$STAGE/i18n"
cp "$SRC"/i18n/*.json "$STAGE/i18n/"
cp README.md "$STAGE/README.md"

python3 - "$STAGE" "$ZIP" <<'PY'
import os, shutil, sys, zipfile

stage, out = sys.argv[1], sys.argv[2]
allowed = {"ModManager.dll", "ModManager.Core.dll", "manifest.json", "config.json", "README.md"}
root_name = "ModManager"

def junk(name: str) -> bool:
    return name.startswith("._") or name in (".DS_Store", "__MACOSX")

files = []
for name in sorted(os.listdir(stage)):
    path = os.path.join(stage, name)
    if name in allowed and os.path.isfile(path) and not junk(name):
        files.append(name)
missing = allowed - set(files)
if missing:
    sys.exit("package: 缺少文件: " + ", ".join(sorted(missing)))

# i18n 目录整个带上（保持 ModManager/i18n/*.json 结构，不许打平）
for rel_root, _dirs, names in os.walk(os.path.join(stage, "i18n")):
    for name in sorted(names):
        if junk(name):
            continue
        rel = os.path.relpath(os.path.join(rel_root, name), stage).replace(os.sep, "/")
        files.append(rel)

if not any(f.startswith("i18n/") for f in files):
    sys.exit("package: 缺少 i18n/*.json")

with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as z:
    for name in files:
        z.write(os.path.join(stage, name), f"{root_name}/{name}")
print(f"== 打包完成 {out}（{len(files)} 个文件）")
# 清掉暂存目录（dist/.package），只留 zip
shutil.rmtree(os.path.dirname(stage), ignore_errors=True)
PY


echo
echo "== unzip -l $ZIP"
unzip -l "$ZIP"
