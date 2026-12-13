# Mod Manager（星露谷游戏内模组管理器）

SMAPI 模组：数据层 + **游戏内管理菜单** + SMAPI 入口和控制台命令。当前版本 1.1.0。

游戏里可以直接列表查看所有模组、逐条启用/停用，改动在**下次启动游戏**时生效。

同目录上一级的 `sdmods.py` / `gui.py` / `selftest.sh` / `tests/` 是已交付的 Python 工具，
本项目只做语义对齐，不修改它们。

## 工程结构

```
mod/
├── ModManager.sln
├── Directory.Build.props          # 统一 LangVersion / Nullable / 游戏目录 / 作者属性（唯一一处）
├── global.json                    # 钉 SDK 8.0.x（本机装了 8 与 11，避免用到 11）
├── build.sh                       # macOS / Linux：构建 + 暂存到 dist/Mods/ModManager/
├── build.ps1                      # Windows：一键构建 + 暂存（等价于 build.sh）
├── LICENSE                        # MIT
├── PUBLISHING.md                  # 发布到 Nexus / GitHub 的内部说明（不打包进 zip）
├── scripts/
│   ├── stamp-manifest.sh          # 生成带作者信息的 manifest 副本（源文件不动）
│   └── package.sh                 # 打 dist/ModManager-<version>.zip
├── Src/ModManager.Core/           # net6.0，纯文件系统逻辑，不引用任何游戏程序集
│   ├── ModRecord.cs               # 模组快照 / 状态 / 问题类型
│   ├── ModScanner.cs              # 扫 Mods/ 与 Mods.disabled/
│   ├── DependencyChecker.cs       # 依赖检查
│   ├── ModToggler.cs              # 启停（目录移动）
│   └── VersionHelper.cs           # 与 Python 版一致的版本比较
├── Src/ModManager/                # net6.0，引用游戏 + SMAPI，SMAPI 入口
│   ├── ModEntry.cs                # SMAPI 入口：扫描 / 启停 / 标题按钮 / F9 / config
│   ├── ModMenu.cs                 # 游戏内菜单 IClickableMenu（列表 / 滚动 / 悬停 / 徽标）
│   ├── config.json                # DebugAutoOpen（默认 false，见「调试开关」）
│   └── manifest.json
└── Tests/ModManager.Cli/          # net6.0，终端测试壳（只引用 Core）
```

`Src/ModManager/ModManager.dll` 就是发布物，与 `manifest.json` 一起放进
`<游戏目录>/Mods/ModManager/`。

## 构建

需要 **.NET 8 SDK**（`dotnet` 在 PATH，或本机 `~/.dotnet/dotnet`）。

### macOS / Linux

```bash
cd "/path/to/mod"
./build.sh            # 增量构建
./build.sh --clean    # 从零构建（删 bin/obj/dist）
```

### Windows

```powershell
cd mod
powershell -ExecutionPolicy Bypass -File .\build.ps1
# 指定非 Steam 默认目录（GOG 版等）：
powershell -ExecutionPolicy Bypass -File .\build.ps1 -GameDir "D:\Games\Stardew Valley"
```

### 游戏目录从哪里来

`Directory.Build.props` 按以下顺序解析，前一个为空才看后一个：

1. `dotnet build -p:StardewGameDir="..."`，或环境变量 `STARDEW_GAME_DIR`
2. 按当前操作系统猜 Steam 默认安装位置：
   - macOS：`~/Library/Application Support/Steam/steamapps/common/Stardew Valley/Contents/MacOS`
   - Windows：`%ProgramFiles(x86)%\Steam\steamapps\common\Stardew Valley`
   - Linux：`~/.steam/steam/steamapps/common/Stardew Valley`

GOG 版或自定义安装路径请用 `-p:` / 环境变量覆盖。目录不存在时构建会直接报：

```
Build ERROR: 找不到星露谷目录（当前: ...）。请用 dotnet build -p:StardewGameDir="你的游戏目录" 指定...
```

不会刷一屏 `CS0006 / MSB3245` 找不到 dll 的错误。

构建产物暂存到 `mod/dist/Mods/ModManager/`：

- `ModManager.dll`
- `ModManager.Core.dll`（必须同目录，SMAPI 会从模组目录解析程序集）
- `manifest.json`（已写入 `Directory.Build.props` 里的 Author / UniqueID）
- `config.json`

### 打发布包

```bash
./scripts/package.sh               # 先构建，再打包
./scripts/package.sh --no-build    # 直接用现有 dist 产物
```

产出 `dist/ModManager-<version>.zip`，zip 内顶层目录为 `ModManager/`，
只含 `ModManager.dll`、`ModManager.Core.dll`、`manifest.json`、`config.json`、`README.md`。

## 改作者名 / UniqueID

**只需要改 `Directory.Build.props` 一处**：

```xml
<ModAuthor>你的名字</ModAuthor>
<ModUniqueId>你的名字.ModManager</ModUniqueId>
```

然后重新构建（`./build.sh` 或 `build.ps1`）。构建时 `scripts/stamp-manifest.sh`
会把这两个值写进 `dist` 里的 `manifest.json` 副本，**源文件 `Src/ModManager/manifest.json`
不会被改写**。`LICENSE` 里的 `<作者占位>` 也手动替换一次。

> `UniqueID` 是 SMAPI 识别模组的唯一键，也是存档/配置的关联依据，**发布后不要再改**；
> 发布前先定好，改一次等于换了一个新模组。

## 装法

从仓库根（`mod/` 的上一级）执行：

```bash
GAME="/Users/mac/Library/Application Support/Steam/steamapps/common/Stardew Valley/Contents/MacOS"
mkdir -p "$GAME/Mods/ModManager"
cp mod/dist/Mods/ModManager/* "$GAME/Mods/ModManager/"
```

Windows 把 `GAME` 换成 `%ProgramFiles(x86)%\Steam\steamapps\common\Stardew Valley`
（GOG 版换成自己的安装目录），拷进 `Mods\ModManager\` 即可。

从 Nexus / GitHub Release 下载的话，解压 zip 得到的 `ModManager/` 整个目录放进 `Mods/`，
不需要再套一层。

装完启动游戏，SMAPI 日志里应出现：

```
[Mod Manager] 扫描到 N 个模组（M 个已启用 / K 个已禁用 / J 个有问题）
```

**启停改动在下次启动生效**（SMAPI 只在启动时读 `Mods/`）。

## 游戏内菜单

### 打开

- **标题界面**：右上角原版窗口图标下方有个「模组」按钮（距右边 32px），点它打开。
- **快捷键（默认 `F9`）**：标题界面或游戏进行中（没有其它菜单打开时）都能用；菜单开着时再按一次同一个键即可关闭。
  可以在 `config.json` 改，也可以在菜单底部点「快捷键：F9」当场改，改完自动写回配置。
  F 键以外的键也能用，但会和游戏操作或其他模组撞车，菜单会提示一句。
- 标题界面优先点按钮；两者不会重复打开。

### 操作

| 操作 | 效果 |
|---|---|
| 鼠标点一行 | 立即启用/停用该模组（组头行 = 整组启停） |
| 滚轮 | 列表滚动（每格 3 行），内容超出时右侧显示滚动条 |
| `↑` / `↓`（或 `W` / `S`） | 移动选中行 |
| `Enter` / `Space` | 启用/停用选中行（选中组头 = 整组启停） |
| 底部「快捷键：`F9`」 | 点一下进入改键：按任意键生效（Esc 取消，Delete 恢复默认） |
| 菜单开着时再按一次快捷键、`Esc`、右上角 `✕` | 关闭 |

键盘说明只写在这里，菜单底部只保留快捷键入口和改动/提示。

- 列表字段：名称（第二行是 UniqueID，属于某个安装包时带 `[包名]` 前缀）、版本、作者、状态文字（`正常` / `已禁用` / `未加载` / `有问题`）、原版复选框开关。
- 已禁用的行整体变灰；有问题的行名字是暗红色。
- **嵌套目录**：`Mods/` 下可以有多层目录，规则与 SMAPI 一致——某层目录里有 `manifest.json` 就是模组根，不再往下找。
  这类模组第二行会多一段 `· Mods/深/层/路径`，启停时整条相对路径一起搬家，变空的父目录会顺手清理。
- **未加载**：目录里有 mod 但 SMAPI 没加载（manifest 坏了、UniqueID 重名、缺 EntryDll、SMAPI 版本不够）。
  这种行状态显示 `未加载`（暗红），第二行写 `· 见 SMAPI 日志`；原因是 SMAPI 只写日志，菜单不瞎猜。
  它的复选框是空的，点了会提示「未加载，先修修它的 manifest」。已加载模组的信息直接取自 SMAPI，
  所以显示的版本/依赖与游戏里真实加载的一致。

### 分组

和桌面版网页看到的分组一致，两边**都只认桌面版安装时写入的 `.sdmods-meta.json`**：

- `package_key` 相同的算一组（安装时由 `sdmods.py` 写入）；没有 meta 就当作没有来源记录。
- 没有 meta 的模组再退一层：同一 UniqueID 家族 + 同作者 + 有依赖或共享 UpdateKeys 的才归组。
- 被组外模组依赖、或被当作框架用的成员（例如 Content Patcher 本体）强制单独列出，避免整组启停误伤公共前置。
- 判定不出来就是单体，平铺显示。

**不从目录名推断来源**：组头是一次启停多个模组的开关，按目录名猜错来源会连带启停无关模组，
所以宁可少归一组。手动丢进 `Mods/` 的模组没有 meta，只会走 UniqueID 家族那条规则。

组头行（44px）显示组名、`N 个组件` 和聚合复选框：

| 组状态 | 显示 | 点一下 |
|---|---|---|
| 全启用 | 原版勾选 | 全部禁用 |
| 全禁用 | 空框 | 全部启用 |
| 部分启用 | 原版勾选 + `1/2` | 全部启用 |

- 组员缩进 24px、紧跟组头，仍是 58px 双行样式。
- 整组启用按依赖顺序（被依赖的在前，如先 `...Code` 再 `...CP`）；整组禁用反过来。
- 任意一步失败会回滚已经移动的模组，并在底部用红字说明原因。
- **改动下次启动生效**：底部会持续显示「有 N 项改动，重启游戏后生效」，直到重启游戏。
  停用**本局已经加载**的模组时，还会补一句「本局它仍会运行（程序集已加载），重启游戏后才会真正停用」——
  文件夹已经挪走了，但这一局里它的代码还在跑，别让人以为当场就关了。
  启停失败（例如游戏运行时 DLL 被锁）会在底部用红字显示原因 3 秒，不弹窗。
- 关闭菜单时如果还有未生效的改动，SMAPI 日志会补一行 `[Mod Manager] 有 N 项改动，重启游戏后生效`。

### 关闭菜单后回到哪里

标题界面打开 → 关闭后回到标题界面；游戏进行中按快捷键打开 → 关闭后回到游戏。

## 调试开关

`Mods/ModManager/config.json`：

```json
{
  "DebugAutoOpen": false,
  "OpenMenuKey": "F9"
}
```

- `OpenMenuKey` 是打开菜单的键，默认 `F9`；游戏内改键会写回这里。
  键名用 SMAPI 的 `SButton` 名字（`F9`、`F10`、`Tab`、`P` …），写错会回落 `F9` 并在日志里说一句。
- `DebugAutoOpen` 默认 `false`。设为 `true` 时，进入标题界面 2 秒后自动打开一次菜单，
  日志会打印 `[Mod Manager] DebugAutoOpen: 已自动打开菜单`。
- 这是给自动化验收/截图用的，不是给日常使用的功能；正式玩的时候保持 `false`。

## 翻译

界面语言跟随游戏设置（游戏里选什么语言就用什么语言），没有额外开关，也不读系统 locale。

| 文件 | 语言 | 说明 |
|---|---|---|
| `i18n/default.json` | 英文 | 默认语言，其它语言缺 key 时都回退到这里 |
| `i18n/zh.json` | 简体中文 | 游戏选 `zh-CN` 时按 `zh-CN` → `zh` → `default` 回退，所以只需要 `zh.json` |
| `i18n/de.json` | 德语 | SMAPI locale `de` |
| `i18n/es.json` | 西班牙语 | SMAPI locale `es` |
| `i18n/fr.json` | 法语 | SMAPI locale `fr` |
| `i18n/hu.json` | 匈牙利语 | SMAPI locale `hu` |
| `i18n/it.json` | 意大利语 | SMAPI locale `it` |
| `i18n/ja.json` | 日语 | SMAPI locale `ja` |
| `i18n/ko.json` | 韩语 | SMAPI locale `ko` |
| `i18n/pt.json` | 葡萄牙语 | SMAPI locale `pt` |
| `i18n/ru.json` | 俄语 | SMAPI locale `ru` |
| `i18n/tr.json` | 土耳其语 | SMAPI locale `tr` |
| `i18n/uk.json` | 乌克兰语 | SMAPI locale `uk` |

**加一门新语言**：复制 `i18n/default.json`，按 SMAPI 的 locale 改名（如 `fr.json`、`de.json`、`ru.json`），
逐条翻译后放进 `Mods/ModManager/i18n/`。注意：

- JSON 是**扁平的 key → value**，不支持嵌套对象；`menu.title` 只是 key 里的普通字符串。
- `{{count}}`、`{{name}}` 这类占位符必须原样保留，不能翻译、不能删。
- 文件必须是 UTF-8（不能 GBK），可以带 BOM、可以写 `//` 注释。
- 写坏了不会崩游戏：SMAPI 只在日志里 WARN 一句并跳过该文件，界面回退英文。

## 已知限制

- **不做 zip 安装**：只管理已经放进 `Mods/`、`Mods.disabled/` 的模组。
- **不做更新检查**：不联网、不比对版本。
- **分组只用于显示与批量启停**：不合并目录，也不做拖拽排序、搜索、多选。
- 启停是移动整个模组目录，游戏运行中移动正在被加载的 DLL 可能失败（Windows 常见），
  失败会提示「请完全退出游戏后再试」。
- 菜单只在标题界面和游戏内无其它菜单时可用，不接管存档选择、设置等原版菜单。

## 游戏内控制台命令

SMAPI 控制台（游戏里按 `~`，或启动器的 console）里输入：

| 命令 | 作用 |
|---|---|
| `modmgr` | 列出所有模组：状态 / 名称 / 版本 / 状态标签 / UniqueID |
| `modmgr_check` | 检查已启用模组的依赖问题 |
| `modmgr_disable <UniqueID>` | 禁用：整个目录 `Mods/` → `Mods.disabled/` |
| `modmgr_enable <UniqueID>` | 启用：`Mods.disabled/` → `Mods/` |

命令名统一 `modmgr` 前缀，避免与别的模组撞名。

## 终端测试壳（不用进游戏）

```bash
cd mod
~/.dotnet/dotnet run --project Tests/ModManager.Cli -- list
~/.dotnet/dotnet run --project Tests/ModManager.Cli -- check
~/.dotnet/dotnet run --project Tests/ModManager.Cli -- disable <UniqueID>
~/.dotnet/dotnet run --project Tests/ModManager.Cli -- enable  <UniqueID>

# 指定别的游戏目录（假目录往返测试用）
~/.dotnet/dotnet run --project Tests/ModManager.Cli -- list --game-dir /tmp/fake-game
```

`--game-dir` 缺省值：`MODMGR_GAME_DIR` 环境变量 → 本机 Steam 游戏目录。

`list` / `check` 的输出格式与 `sdmods.py` 逐字对齐（本机真实 6 个模组实测 `diff` 为空）。
退出码：`list` 0；`check` 有问题 1、无问题 0；`disable/enable` 成功 0、失败 1；参数错误 2。

## 数据层语义（与 sdmods.py 对齐）

- 只扫一级子目录；`manifest.json` 文件名大小写不敏感；跳过 `.` 开头目录与 `_backup`。
- `Mods/` 内为已启用，`Mods.disabled/` 内为已禁用。
- manifest 用 `System.Text.Json` 解析，**允许 `//` 注释与尾逗号**（SMAPI 用 Newtonsoft，
  允许这两种写法），字段名大小写不敏感；UTF-8（容忍 BOM），非法字节按解析失败处理。
- 单个模组 manifest 坏了只记 `ManifestError`（状态显示「清单损坏」），不会中断整次扫描。
- 问题类型：缺前置 / 前置已安装但被禁用 / 版本过低 / 需要更高 SMAPI /
  框架缺失 / 框架被禁用 / 清单损坏 / 缺 EntryDll 文件。
- 启用/禁用只移动一条目录；目标同名已存在时返回错误且**不覆盖**；
  Windows 上游戏运行时 DLL 被锁会返回「请完全退出游戏后再试」。

### 与 Python 版有意不同的两处

1. **`//` 注释与尾逗号**：Python 的 `json.loads` 不接受，会把这类 manifest 判成损坏；
   本实现按 SMAPI 的真实行为放行。真实模组目录里没有注释，所以两者输出仍然一致。
2. **`MissingEntryDll`**：manifest 写了 `EntryDll` 但文件不存在时额外报一条问题
   （Python 版无此项）。它只进 `Problems`，不改变状态，避免与 Python 的状态口径冲突。

## 更新记录

### 1.1.0

- **支持全部 SMAPI 语言**：在 `default`（英文）与 `zh`（简体）之外，补齐 `de / es / fr / hu / it / ja / ko / pt / ru / tr / uk`，共 13 套文案，64 个 key 全量对齐、`{{placeholder}}` 逐条校验。语言跟随游戏设置，缺 key 仍回退英文。

### 1.0.1

- **快捷键可开可关**：菜单开着时再按同一个键关闭，与 `Esc` 并存；默认 `F9`；`config.json` 的 `OpenMenuKey` 或菜单底部「快捷键：F9」都能改，改完立即生效并写回配置。改键时 Esc 取消、Delete 恢复默认；非 F 键只提示可能冲突，不阻止。
- **停用已加载模组的提示**：本局已经加载的模组被停用时，底部说明「本局仍会运行，重启后才真正停用」，避免把「文件夹挪走」误读成「当场卸掉」。

### 0.4.6

- 启用/停用与分组启停、待重启计数、SMAPI 注册表对账等（详见上文）。
