# Mod Manager（星露谷游戏内模组管理器）

SMAPI 模组：数据层 + **游戏内管理菜单** + SMAPI 入口和控制台命令。当前版本 2.0.0。

游戏里可以搜索、筛选模组并查看详情（主图 / 简介 / 依赖 / 更新状态），逐条启用/停用，改动在**下次启动游戏**时生效。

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
│   ├── ModGrouper.cs              # 分组判定（meta 包记录 / UniqueID 家族）
│   └── VersionHelper.cs           # 与 Python 版一致的版本比较
├── Src/ModManager/                # net6.0，引用游戏 + SMAPI，SMAPI 入口
│   ├── ModEntry.cs                # SMAPI 入口：扫描 / 启停 / 标题按钮 / F9 / 控制台命令 / config / 更新检查调度
│   ├── ModMenu.cs                 # 游戏内菜单 IClickableMenu：左右双栏（列表 + 详情）/ 搜索 / 筛选 / 滚动
│   ├── ModLinks.cs                # 从 manifest 的 UpdateKeys 生成 Nexus / GitHub 链接并打开默认浏览器
│   ├── ModUpdateClient.cs         # SMAPI 更新 API 客户端（批量查询，单批超时 10 秒）
│   ├── NexusImageClient.cs        # Nexus GraphQL 主图查询与下载（超时 5 秒，免 API key）
│   ├── ModScreenshotCache.cs      # 主图后台下载缓存与纹理释放
│   ├── ModImageDecoder.cs         # 用游戏自带的 SkiaSharp 解码 WebP
│   ├── config.json                # DebugAutoOpen / OpenMenuKey（见「调试开关」）
│   ├── manifest.json
│   └── i18n/                      # 12 种语言文案（见「翻译」）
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
- `i18n/*.json`（12 种语言文案，必须保持 `i18n/` 目录结构）

### 打发布包

```bash
./scripts/package.sh               # 先构建，再打包
./scripts/package.sh --no-build    # 直接用现有 dist 产物
```

产出 `dist/ModManager-<version>.zip`，zip 内顶层目录为 `ModManager/`，
含 `ModManager.dll`、`ModManager.Core.dll`、`manifest.json`、`config.json`、`README.md`，
以及 `i18n/` 下 12 个语言文件（共 17 个文件）。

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
cp -R mod/dist/Mods/ModManager/* "$GAME/Mods/ModManager/"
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

### 界面

左右双栏：左栏略窄（占整体约 44%，340–520px 之间），右栏是选中项的详情。两栏各有独立滚动条。

- **左栏**：标题与统计行（`共 N 个 · X 正常 / Y 禁用 / Z 有问题`）、搜索框、5 个筛选标签、模组列表。
- **右栏**：选中模组（或组头）的详情面板，内容超出时独立滚动。
- 右上角 `✕` 关闭；底部是快捷键入口、键盘提示和操作反馈（红字错误、改键提示、改动数）。

每次重新打开菜单都是全新状态：搜索词、筛选、选中行、滚动位置都会重置。

### 操作

| 操作 | 效果 |
|---|---|
| 鼠标点一行 | 选中该行，右栏显示它的详情（组头行 = 选中整组） |
| 点行右侧复选框 | 立即启用/停用该行（组头行 = 整组启停） |
| 点右栏「启用」/「禁用」按钮 | 启用/停用当前选中的模组 |
| 滚轮 | 鼠标在左栏滚动列表（每格 2 行），在右栏滚动详情（每格 72px）；内容超出时显示滚动条 |
| `↑` / `↓`（或 `W` / `S`） | 移动选中行并跟随滚动（搜索框聚焦时 `W` / `S` 是输入字符） |
| `Enter` / `Space` | 启用/停用选中行（选中组头 = 整组启停） |
| 点搜索框 | 聚焦输入（字母 / 数字 / 空格 / 退格，最多 48 字符）；`Enter` 退出输入框并保留关键词 |
| 点筛选标签 | 切换 全部 / 可更新 / 有问题 / 已启用 / 已禁用 |
| 点右栏按钮 | `Nexus` / `GitHub` 链接、更新状态行的「去更新」都打开默认浏览器；「重试」重新检查更新 |
| 底部「快捷键：`F9`」 | 点一下进入改键：按任意键生效（Esc 取消，Delete 恢复默认） |
| 菜单开着时再按一次快捷键、`Esc`、右上角 `✕` | 关闭 |

`Esc` 分三层：搜索框聚焦时先退出搜索并保留关键词 → 有搜索词或筛选不是「全部」时清空搜索并回到「全部」→ 都不是才关闭菜单。

### 列表字段与状态

- 第一行：名称（左）+ 状态文字（右，`正常` / `已禁用` / `未加载` / `有问题`）。
- 第二行：`作者 · v版本`（作者为空写 `-`；版本为空只写作者）。有更新时右侧显示绿色徽标 `新 最新版本`（如 `新 1.2.3`；英文为 `NEW 1.2.3`，随游戏语言变化）。
- 最右：原版复选框开关（`未加载` 的模组框是空的）。
- 已禁用的行整体变灰；`有问题` 的行名称暗红；`未加载` 的行名称保持正常色，只有状态文字暗红。
- 选中行高亮并在左侧显示绿色竖条；悬停行有浅色高亮。

### 搜索与筛选

- 搜索框按**名称 / UniqueID / 作者 / 包名**做不区分大小写的子串匹配，输入时列表即时刷新。
  只接受键盘可映射的字母、数字、空格和 `. , - \ [ ]` 这几个符号，**不支持中文输入法**（搜中文名请搜作者或 ID）。
- 5 个筛选标签：`全部` / `可更新` / `有问题` / `已启用` / `已禁用`，与搜索词同时生效（且关系）。
  - `可更新`：更新检查结果为「可更新」的模组；还没查到的不会出现，检查完成后列表自动刷新。
  - `有问题`：未加载、清单损坏、状态是问题、或带任意问题条目的模组。
- 没有匹配项时列表区显示 `没有符合条件的模组` / `换个关键词或筛选试试。`。

### 详情面板

右栏按顺序显示选中模组的内容（可滚动）：

1. **主图**：Nexus 主图（16:9 区域，完整显示不裁切）；加载中显示 `正在加载截图…`，抓不到或没有图显示 `暂无截图`。
2. **名称**（大字）、`作者 X · v版本 · 类型`（SMAPI 模组 / 内容包 / 清单损坏 / 未知类型）、`UniqueID: …`、`路径：…`（相对 `Mods/` 或 `Mods.disabled/` 的路径，嵌套模组就是多层相对路径）。
3. **按钮行**：`启用` / `禁用`（按当前状态切换），以及由 manifest `UpdateKeys` 生成的 `Nexus` / `GitHub` 链接按钮；放不下会自动换行。
4. **更新状态行**：`更新：检查中…` / `已是最新` / `可更新，最新版本 X` / `没有更新源` / `检查失败` / `尚未检查`。
   可更新时带 `去更新` 按钮（打开浏览器里的更新页）；检查失败时带 `重试` 按钮，并在下一行显示失败原因。
5. **简介**：manifest `Description`；没写就显示 `这个模组没有写简介。`
6. **依赖**（有依赖或作为内容包时显示）：`内容包框架：UID`、逐条依赖（`• UID（需 >= 版本）（必需/可选）`），以及 `· 被 N 个模组依赖`（当有组外/其它模组依赖它时）。
7. **问题**（有问题的模组才显示，暗红）：未加载提示、清单损坏的原始错误、逐条问题（缺前置 / 前置已安装但被禁用 / 版本过低 / 需要更高 SMAPI / 框架缺失 / 框架被禁用 / 缺 EntryDll 文件）。

选中组头行时右栏显示组名、`N 个组件` 和提示；没有任何选中或列表为空时显示 `在左边选一个模组，这里显示它的详情。`

### 更新检查

- 打开菜单（以及启停/重扫后）会给**已启用、SMAPI 已加载、清单未损坏、有 UpdateKeys 和 UniqueID** 的模组批量查询 SMAPI 的更新 API（`POST https://smapi.io/api/v<SMAPI 版本>/mods`，每批最多 100 个，单批超时 10 秒），在后台线程跑，界面不卡。
- 已禁用的模组不发检查；没查到结果显示 `尚未检查`；没有 `UpdateKeys` 的模组显示 `没有更新源`。
- 结果只在本次游戏运行内缓存：打开菜单时不会重复请求，失败的可以点 `重试`；重启游戏后重新检查。
- `去更新` 只是打开浏览器里更新 API 返回的地址，**不在游戏内下载或安装**。

### 分组

和桌面版网页看到的分组一致，两边**都只认桌面版安装时写入的 `.sdmods-meta.json`**：

- `package_key` 相同的算一组（安装时由 `sdmods.py` 写入）；没有 meta 就当作没有来源记录。
- 没有 meta 的模组再退一层：同一 UniqueID 家族 + 同作者 + 有依赖或共享 UpdateKeys 的才归组。
- 被组外模组依赖、或被当作框架用的成员（例如 Content Patcher 本体）强制单独列出，避免整组启停误伤公共前置。
- 判定不出来就是单体，平铺显示。

**不从目录名推断来源**：组头是一次启停多个模组的开关，按目录名猜错来源会连带启停无关模组，
所以宁可少归一组。手动丢进 `Mods/` 的模组没有 meta，只会走 UniqueID 家族那条规则。

组头行（40px）显示组名、`N 个组件`、部分启用时的 `1/2` 和聚合复选框：

| 组状态 | 显示 | 点一下 |
|---|---|---|
| 全启用 | 原版勾选 | 全部禁用 |
| 全禁用 | 空框 | 全部启用 |
| 部分启用 | 原版勾选 + `1/2` | 全部启用 |

- 组员缩进 20px、紧跟组头，仍是 56px 双行样式。
- 整组启用按依赖顺序（被依赖的在前，如先 `...Code` 再 `...CP`）；整组禁用反过来。
- 任意一步失败会回滚已经移动的模组，并在底部用红字说明原因。
- **改动下次启动生效**：底部会持续显示「有 N 项改动，重启游戏后生效」，直到重启游戏。
  停用**本局已经加载**的模组时，还会补一句「本局它仍会运行（程序集已加载），重启游戏后才会真正停用」——
  文件夹已经挪走了，但这一局里它的代码还在跑，别让人以为当场就关了。
  启停失败（例如游戏运行时 DLL 被锁）会在底部用红字显示原因 3 秒，不弹窗。
- 关闭菜单时如果还有未生效的改动，SMAPI 日志会补一行 `[Mod Manager] 有 N 项改动，重启游戏后生效`。

### 嵌套目录与未加载

- **嵌套目录**：`Mods/` 下可以有多层目录，规则与 SMAPI 一致——某层目录里有 `manifest.json` 就是模组根，不再往下找。
  这类模组的路径显示在右栏详情里（相对 `Mods/` 的多层路径），启停时整条相对路径一起搬家，变空的父目录会顺手清理。
- **未加载**：目录里有 mod 但 SMAPI 没加载（manifest 坏了、UniqueID 重名、缺 EntryDll、SMAPI 版本不够）。
  这种行状态显示 `未加载`（暗红），右栏显示「SMAPI 没有加载这个模组，详细原因见日志。」；原因是 SMAPI 只写日志，菜单不瞎猜。
  它的复选框是空的，点了会提示「未加载，先修修它的 manifest」。已加载模组的信息直接取自 SMAPI，
  所以显示的版本/依赖与游戏里真实加载的一致。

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

**加一门新语言**：复制 `i18n/default.json`，按 SMAPI 的 locale 改名（如 `fr.json`、`de.json`、`ru.json`），
逐条翻译后放进 `Mods/ModManager/i18n/`。注意：

- JSON 是**扁平的 key → value**，不支持嵌套对象；`menu.title` 只是 key 里的普通字符串。
- `{{count}}`、`{{name}}` 这类占位符必须原样保留，不能翻译、不能删。
- 文件必须是 UTF-8（不能 GBK），可以带 BOM、可以写 `//` 注释。
- 写坏了不会崩游戏：SMAPI 只在日志里 WARN 一句并跳过该文件，界面回退英文。

## 已知限制

- **不做 zip 安装**：只管理已经放进 `Mods/`、`Mods.disabled/` 的模组。
- **更新检查只给状态与跳转链接**：`去更新` 打开默认浏览器里的更新页，不在游戏内下载或安装；
  检查只在打开菜单时进行，结果仅在本次运行内缓存，重启游戏后重新检查；没有 `UpdateKeys` 的模组显示「没有更新源」，接口报错显示「检查失败」。
- **更新检查和主图需要联网**：访问 SMAPI 更新 API、Nexus 的 GraphQL 接口和 Nexus 图片 CDN；断网或接口不可用时
  分别显示「检查失败」/「暂无截图」，不影响扫描与启停。
- **主图来自 Nexus**：只有 `UpdateKeys` 带 `Nexus:<id>` 的模组才有图；图片是 Nexus CDN 返回的 WebP，
  用游戏自带的 SkiaSharp 解码（Windows / macOS / Linux 同一路径，不额外打包 SkiaSharp.dll）；
  超时（单次 5 秒、整体 12 秒）或失败就显示「暂无截图」，失败结果在本次打开的菜单内不再重试。
- **分组只用于显示与批量启停**：不合并目录，不做拖拽排序、多选；搜索只支持键盘可映射的字符，不支持中文输入法。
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

- 递归扫描子目录（规则与 SMAPI 一致：某目录里有 `manifest.json` 就是模组根，不再往下找）；
  `manifest.json` 文件名大小写不敏感；跳过 `.` 开头目录与根下的 `_backup`。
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

### 2.0.0

- **游戏内菜单重写为双栏**：左栏搜索 + 筛选 + 模组列表，右栏详情面板。
- **搜索与筛选**：按名称 / UniqueID / 作者 / 包名即时搜索；5 个筛选器：全部 / 可更新 / 有问题 / 已启用 / 已禁用。
- **详情面板**：Nexus 主图、作者 / 版本 / 类型 / UniqueID / 路径、启停按钮、Nexus / GitHub 链接按钮、
  更新状态行与「去更新」按钮、简介、依赖（含内容包框架）、问题列表；Esc 三层关闭，重开菜单重置状态。
- **更新检查**：接入 SMAPI 更新 API（`smapi.io`），列表行内绿色徽标 `新 版本`、筛选「可更新」、详情显示最新版本与「去更新」（打开浏览器，不在游戏内下载）。检查在后台执行，结果本次运行内缓存，失败可「重试」。
- **Nexus 主图异步抓取**：通过 Nexus GraphQL 接口取主图，超时 / 失败显示「暂无截图」；WebP 用游戏自带 SkiaSharp 跨平台解码（Windows / macOS / Linux）。
- **12 种语言补全**：每语言 114 key，跟随游戏语言设置。
- 原有分组启停 / 热键 / 改键 / 启停后自动重扫 / `DebugAutoOpen` 保留。

### 1.0.2

- **支持全部 SMAPI 语言**：在 `default`（英文）与 `zh`（简体）之外，补齐 `de / es / fr / hu / it / ja / ko / pt / ru / tr`，共 12 套文案（与游戏自带的语言列表一一对应），64 个 key 全量对齐、`{{placeholder}}` 逐条校验。语言跟随游戏设置，缺 key 仍回退英文。

### 1.0.1

- **快捷键可开可关**：菜单开着时再按同一个键关闭，与 `Esc` 并存；默认 `F9`；`config.json` 的 `OpenMenuKey` 或菜单底部「快捷键：F9」都能改，改完立即生效并写回配置。改键时 Esc 取消、Delete 恢复默认；非 F 键只提示可能冲突，不阻止。
- **停用已加载模组的提示**：本局已经加载的模组被停用时，底部说明「本局仍会运行，重启后才真正停用」，避免把「文件夹挪走」误读成「当场卸掉」。

### 0.4.6

- 启用/停用与分组启停、待重启计数、SMAPI 注册表对账等（详见上文）。
