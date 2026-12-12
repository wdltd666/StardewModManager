#!/usr/bin/env bash
# 把 manifest.json 里的 Author / UniqueID 换成 Directory.Build.props 里的值。
# 源文件只读不写：结果写到第二个参数指定的路径（通常是 dist 里的副本）。
#
# 用法：
#   ./scripts/stamp-manifest.sh [源 manifest] [输出路径]
#   默认源：Src/ModManager/manifest.json
#   默认输出：标准输出
#
# 覆盖取值（一般不需要）：
#   MOD_AUTHOR=xxx MOD_UNIQUE_ID=yyy ./scripts/stamp-manifest.sh ...

set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
SRC="${1:-$ROOT/Src/ModManager/manifest.json}"
OUT="${2:-}"

# 默认值只从 Directory.Build.props 读——作者信息只维护那一处
read_prop() {
    sed -n "s:.*<$1>\([^<]*\)</$1>.*:\1:p" "$ROOT/Directory.Build.props" | head -n1
}

AUTHOR="${MOD_AUTHOR:-$(read_prop ModAuthor)}"
UNIQUE_ID="${MOD_UNIQUE_ID:-$(read_prop ModUniqueId)}"
AUTHOR="${AUTHOR:-wdltd}"
UNIQUE_ID="${UNIQUE_ID:-wdltd.ModManager}"

[[ -f "$SRC" ]] || { echo "stamp-manifest: 找不到 $SRC" >&2; exit 1; }

STAMPED="$(sed -E \
    -e "s|(\"Author\"[[:space:]]*:[[:space:]]*\")[^\"]*(\")|\1${AUTHOR}\2|" \
    -e "s|(\"UniqueID\"[[:space:]]*:[[:space:]]*\")[^\"]*(\")|\1${UNIQUE_ID}\2|" \
    "$SRC")"

# 确认两个字段都真的替换过，避免 sed 静默失效发出错误 manifest
grep -q "\"Author\"[[:space:]]*:[[:space:]]*\"${AUTHOR}\"" <<<"$STAMPED" \
    || { echo "stamp-manifest: Author 替换失败" >&2; exit 1; }
grep -q "\"UniqueID\"[[:space:]]*:[[:space:]]*\"${UNIQUE_ID}\"" <<<"$STAMPED" \
    || { echo "stamp-manifest: UniqueID 替换失败" >&2; exit 1; }

if [[ -n "$OUT" ]]; then
    mkdir -p "$(dirname "$OUT")"
    printf '%s\n' "$STAMPED" >"$OUT"
    echo "== manifest 已写入 ${OUT}（Author=$AUTHOR, UniqueID=${UNIQUE_ID}）"
else
    printf '%s\n' "$STAMPED"
fi
