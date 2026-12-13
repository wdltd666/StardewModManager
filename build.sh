#!/usr/bin/env bash
# 构建 ModManager 并把发布物暂存到 dist/Mods/ModManager/。
# 默认不碰真实游戏目录；确认代码没问题后手动拷进 <game>/Mods/ModManager/。
#
# 用法：
#   ./build.sh            # 增量构建 + 暂存到 dist/
#   ./build.sh --clean    # 先删 bin/obj/dist，再从零构建
#
# 环境变量：
#   DOTNET=...           # dotnet 可执行文件，默认 $HOME/.dotnet/dotnet
#   StardewGameDir=...   # 游戏目录（HintPath 用），缺省按 OS 猜，见 Directory.Build.props
#   MOD_AUTHOR / MOD_UNIQUE_ID  # 覆盖 manifest 里的作者 / UniqueID（默认读 props）

set -euo pipefail

cd "$(dirname "$0")"

DOTNET="${DOTNET:-$HOME/.dotnet/dotnet}"
DIST="dist/Mods/ModManager"

if [[ "${1:-}" == "--clean" ]]; then
    echo "== 清理构建产物"
    "$DOTNET" clean ModManager.sln -c Release >/dev/null
fi

echo "== 构建 (dotnet: $DOTNET)"
"$DOTNET" build ModManager.sln -c Release

echo "== 暂存到 $DIST"
mkdir -p "$DIST"
# 只覆盖已知的四个文件（不递归删除，避免误删目录里别的东西）
rm -f "$DIST/ModManager.dll" "$DIST/ModManager.Core.dll" "$DIST/manifest.json" "$DIST/config.json"
cp Src/ModManager/bin/Release/ModManager.dll "$DIST/"
# Core 是独立程序集，SMAPI 会从模组目录里解析它，必须一起带上
cp Src/ModManager/bin/Release/ModManager.Core.dll "$DIST/"
# manifest 从源文件直接生成带作者信息的副本，源文件保持占位值不动
./scripts/stamp-manifest.sh Src/ModManager/manifest.json "$DIST/manifest.json"
# 调试开关：默认 {"DebugAutoOpen": false}，验收时临时改成 true
cp Src/ModManager/config.json "$DIST/"
# i18n 文案：SMAPI 从模组目录的 i18n/ 读取，缺了整个界面会变成 (no translation: key)
rm -rf "$DIST/i18n"
mkdir -p "$DIST/i18n"
cp Src/ModManager/i18n/*.json "$DIST/i18n/"

echo
echo "== 发布物落点"
for f in "$DIST/ModManager.dll" "$DIST/ModManager.Core.dll" "$DIST/manifest.json" "$DIST/config.json" "$DIST"/i18n/*.json; do
    printf '   %s  (%s bytes)\n' "$(cd "$(dirname "$f")" && pwd)/$(basename "$f")" "$(wc -c < "$f" | tr -d ' ')"
done

case "$(uname -s)" in
    Darwin) GAME_DEFAULT="$HOME/Library/Application Support/Steam/steamapps/common/Stardew Valley/Contents/MacOS" ;;
    Linux)  GAME_DEFAULT="$HOME/.steam/steam/steamapps/common/Stardew Valley" ;;
    *)      GAME_DEFAULT="" ;;
esac
GAME="${StardewGameDir:-$GAME_DEFAULT}"
echo
echo "装法：把整个目录拷到游戏 Mods 下（本脚本不会自动装）"
echo "   mkdir -p \"$GAME/Mods/ModManager\""
echo "   cp \"$DIST\"/* \"$GAME/Mods/ModManager/\""
