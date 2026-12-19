# 发布指南（内部文档，不打包进 zip）

面向作者本人：把 `ModManager` 发到 Nexus Mods / GitHub / SMAPI 收录列表时需要准备什么。
对外用户文档见 `README.md`。

---

## 1. 发布前先填两个值

只改 `Directory.Build.props` 一处：

```xml
<ModAuthor>你的名字</ModAuthor>
<ModUniqueId>你的名字.ModManager</ModUniqueId>
```

再改 `LICENSE` 里的 `<作者占位>`，重新构建（`./build.sh` / `build.ps1`）即可。
源 `Src/ModManager/manifest.json` 保持占位值，`dist` 里的副本由构建时替换。

> **UniqueID 发布后不可再改。** 它是 SMAPI、Mods 配置、Nexus 更新检查的共同键；
> 改名等于发布一个全新模组，老用户不会收到更新。

---

## 2. Nexus Mods 页面字段

| 字段 | 内容 |
|---|---|
| **Title** | `Mod Manager - toggle mods in-game` |
| **Summary**（一句话，≤ 250 字符） | `View, enable and disable your installed Stardew Valley mods from inside the game. No restart needed to browse; changes apply on next launch.` |
| **Category** | `Modding Tools`（Nexus 分类树：Stardew Valley → Mods → Modding Tools） |
| **Tags** | `Utility`、`User Interface`、`English`、`Chinese` |
| **Requirements** | `SMAPI 4.5.0 or later`；游戏版本 `1.6+`（当前实测 1.6.x） |
| **Version** | 与 `manifest.json` 的 `Version` 一致（当前 `2.0.0`） |
| **Filename** | `ModManager-2.0.0.zip`（`scripts/package.sh` 的产物，直接上传） |

### 包内容

`./scripts/package.sh` 产出的 zip 顶层是 `ModManager/`，必须含：

```
ModManager/ModManager.dll
ModManager/ModManager.Core.dll
ModManager/manifest.json
ModManager/config.json
ModManager/README.md
ModManager/i18n/default.json   ← 12 种语言，不能漏、不能打平
ModManager/i18n/zh.json
ModManager/i18n/de.json
ModManager/i18n/es.json
ModManager/i18n/fr.json
ModManager/i18n/hu.json
ModManager/i18n/it.json
ModManager/i18n/ja.json
ModManager/i18n/ko.json
ModManager/i18n/pt.json
ModManager/i18n/ru.json
ModManager/i18n/tr.json
```

`i18n/` 缺了游戏里只剩 `(no translation: xxx)`；打平到根目录也不会被读取。
共 17 个文件（5 个顶层文件 + 12 个语言文件）。
欢迎社区提翻译 PR（新增语言的做法见 `README.md` 的「翻译」一节）。

### Description（英文版，放在前面给 N 网用户看）

```
Mod Manager lets you see every mod installed in your Mods folder and turn it on or off
without leaving the game.

- Open from the title screen with the "Mods" button, or press F9 in-game.
- Two-pane menu: the left pane lists your mods with a search box and filters
  (All / Updatable / Issues / Enabled / Disabled); the right pane shows details of the selected mod.
- Each row shows name, author, version, status, a toggle switch and a `NEW version` badge when an
  update is available. Click the checkbox (or press Enter/Space) to enable or disable it; click a
  row to select it and show its details.
- Details include the Nexus screenshot, author/version/type/UniqueID/path, enable/disable button,
  Nexus/GitHub links, update status line, description, dependencies, content pack framework and a
  list of problems. Rows with missing dependencies, disabled requirements or broken manifests are
  marked so you can spot them at a glance.
- Checks for updates through the SMAPI update API: shows the newest version and an "Update" button
  that opens the download page in your default browser (no in-game download or install).
- Changes apply on the next launch, because SMAPI only reads the Mods folder at startup.
- Also adds `modmgr`, `modmgr_check`, `modmgr_enable` and `modmgr_disable` console commands.

UI texts are available in 12 languages; the language follows the game setting.

Update checks and Nexus screenshots require network access. No zip installing and no in-game
download: it only moves mod folders between Mods and Mods.disabled and opens links in your browser.

Requirements: SMAPI 4.5.0+, Stardew Valley 1.6+.
```

### Description（中文版，接在英文后面）

```
游戏内查看、启用或停用已安装的星露谷模组：

- 标题界面右上角「模组」按钮打开，或在游戏中按 F9。
- 左右双栏：左栏搜索 + 筛选（全部 / 可更新 / 有问题 / 已启用 / 已禁用）+ 模组列表，右栏是选中模组的详情。
- 每行显示名称、作者·版本、状态、开关，有更新时显示绿色 `新 版本` 徽标；缺前置、前置被禁用、清单损坏会用颜色标出。
- 点复选框（或 Enter / 空格）启停，点一行选中并在右栏看详情（Nexus 主图、简介、依赖、Nexus/GitHub 链接等），改动在下次启动游戏时生效（SMAPI 只在启动时读 Mods）。
- 通过 SMAPI 更新 API 检查更新，显示最新版本与「去更新」按钮（打开浏览器下载页，不在游戏内下载或安装）。
- 附带 `modmgr` / `modmgr_check` / `modmgr_enable` / `modmgr_disable` 控制台命令。

界面支持 12 种语言，跟随游戏语言设置。更新检查和 Nexus 主图需要联网；不做 zip 安装、不在游戏内下载，只移动 Mods 与 Mods.disabled 里的目录并打开浏览器链接。

前置：SMAPI 4.5.0+，游戏 1.6+。
```

### 图片

Nexus 首图建议 **1280×720**（16:9），内容：游戏内双栏菜单打开，左栏列表里同时有「正常 / 已禁用 / 有问题」
三种状态（带可更新徽标），右栏显示详情面板。可以从仓库 `shots/` 里挑；没有合适的就按「发布前还缺」清单补拍。

---

## 3. GitHub 仓库

### 建议结构

本仓库**直接推即可**，无需拆分（`sdmods.py` / `gui.py` / `selftest.sh` / `tests/` 是同一工具的桌面版，
与 `mod/` 并列放在仓库根）。推荐：

```
<repo>/
├── README.md            # 仓库总览：桌面版 Python 工具 + 游戏内模组
├── sdmods.py            # 桌面版 CLI（只读，不要改）
├── gui.py
├── selftest.sh
├── tests/
└── mod/                 # 本目录，游戏内 Mod Manager
    ├── README.md
    ├── PUBLISHING.md
    ├── LICENSE
    ├── build.sh / build.ps1
    └── ...
```

如果要拆成独立模组仓库，只推 `mod/` 的内容即可；`mod/` 自身可独立构建。

### Release

- Tag：`v2.0.0`（与 manifest `Version` 一致）
- Release 附件：**只上传 `dist/ModManager-2.0.0.zip`**，不要再套一层 zip 或附源码包
- Release notes：至少写清「新增 / 修复 / 破坏性变更」；UniqueID 变更必须单独标红

`.gitignore` 已经排除 `bin/`、`obj/`、`dist/`，别把构建产物提交进仓库。

---

## 4. SMAPI 收录（smapi.io/mods）

提交地址：<https://smapi.io/mods>

收录要求（逐条对照本模组）：

| 要求 | 本模组现状 |
|---|---|
| 游戏版本 **SDV 1.6.14+** | ✅ 1.6 实测通过 |
| `manifest.json` 合规（Name/Author/Version/Description/UniqueID/EntryDll） | ✅ 字段齐全，`MinimumApiVersion` = 4.5.0 |
| 有 **UpdateKeys** 才能做自动更新检查 | ✅ 已有 `"UpdateKeys": [ "Nexus:56906" ]` |
| 链接可公开访问（Nexus / GitHub） | 发布后补 |
| 不修改游戏安装目录、无恶意行为 | ✅ 只移动 `Mods/` 下的模组目录 |

### UpdateKeys（已写入）

`UpdateKeys` 形式：

```json
"UpdateKeys": [ "Nexus:56906" ]
```

`56906` 是 **Nexus 页面 ID**。它同时驱动三件事：SMAPI 的自动更新检查、本模组菜单里的「去更新」与 Nexus 链接、
以及菜单详情面板的 Nexus 主图抓取（`GitHub:owner/repo` 类型则生成 GitHub 链接）。Nexus 页面 ID 若变更，
要同步改 `Src/ModManager/manifest.json` 并重新构建、重打 zip、发一个 patch 版本——写错会让更新检查与主图指向错误页面。
SMAPI 收录本身**不要求** UpdateKeys；没有它也能被收录，只是用户不会收到自动更新提示。

---

## 5. 版本号策略

`manifest.json` 与 `Src/ModManager/ModManager.csproj` 的 `<Version>` 保持一致，语义化版本：

| 改动 | 版本位 | 例 |
|---|---|---|
| 游戏大版本升级（1.6 → 1.7，需要适配新 API / 重编译） | **minor** | `0.2.0` → `0.3.0` |
| 新功能（不破坏兼容） | **minor** | `0.2.0` → `0.3.0` |
| 修 bug、文案、兼容性小补 | **patch** | `0.2.0` → `0.2.1` |
| UniqueID / 配置结构破坏性变更 | **major** | `0.2.0` → `1.0.0` |

每次发版：改版本号 → 构建 → `scripts/package.sh` → 上传 zip → 打 tag。

---

## 6. 发布前自测清单

逐项打勾，全过再发：

- [ ] **干净存档启动**：新建一个从未装过模组的存档，进游戏、开菜单、关菜单、存档退出，无红字报错。
- [ ] **只装 SMAPI 启动**：`Mods/` 里只留 `ModManager`，SMAPI 控制台出现
      `[Mod Manager] 扫描到 1 个模组`，菜单能打开（空列表不崩）。
- [ ] **50+ 模组滚动性能**：装 50 个以上模组，左栏列表与右栏详情各自滚动不卡顿、滚动条比例正确、
      鼠标滚轮、点击与键盘上下移动一致；搜索框输入即时筛选，5 个筛选标签切换正确。
- [ ] **选中与启停**：点一行只选中（右栏刷新）不启停；点复选框、`Enter`/`Space`、右栏启用/禁用按钮才启停；
      `Esc` 三层顺序（退出搜索 → 清搜索与筛选 → 关菜单）正确；重开菜单搜索/筛选/选中重置。
- [ ] **更新检查与主图**：联网时列表出现 `新 版本` 徽标、`可更新` 筛选可用、详情显示最新版本与「去更新」（点击打开默认浏览器）；
      断网或接口不可用时显示「检查失败」/「暂无截图」，不影响扫描与启停。
- [ ] **Windows 游戏运行中启停的失败提示**：游戏运行中尝试启停，应看到红字
      「请完全退出游戏后再试」，且目录没有被移动坏、下次启动模组仍在。
- [ ] **config.json 损坏时不影响加载**：把 `Mods/ModManager/config.json` 改成非法 JSON
      （如 `{`），启动游戏：模组仍加载、菜单可用、日志给一条可读警告，不抛异常。
- [ ] **zip 内容检查**：`unzip -l dist/ModManager-<version>.zip` 共 17 个文件（5 个顶层文件 + 12 个 `i18n/*.json`），无
      `__MACOSX`、`.DS_Store`、`bin/`、`obj/`。
- [ ] **manifest 检查**：解压后的 `manifest.json` 里 Author / UniqueID 是最终值（作者 `wdltd`、`UniqueID` 为 `wdltd.ModManager`），
      `Description` 英文在前，`Version` = `2.0.0`，`UpdateKeys` = `Nexus:56906`。
- [ ] **README 截图更新**：`README.md` 里的界面截图与当前版本一致。
- [ ] **Nexus 首图**：1280×720，能看清三种状态徽标。

---

## 7. 自动上传（Nexus Upload API v3）

- **前提**：模组作者账号的 Personal API Key（Nexus → 设置 → API 密钥 → 页面最底部的「个人 API 密钥」）。
  只放本机 `~/.config/nexus_api_key`（`chmod 600`），**不要写进仓库、脚本或 zip**；也可以用环境变量 `NEXUS_API_KEY` 临时传入。
- **脚本**：`scripts/nexus_upload.py`，只调 `https://api.nexusmods.com/v3`，key 走 `apikey` 请求头，**不会发给预签名上传地址**。
  - 查现有文件条目：`python3 scripts/nexus_upload.py inspect`
    （游戏固定 `stardewvalley`、页面固定 `56906`；返回 v3 mod id 与 `mod_files[].id`）
  - 改页面摘要/描述：`python3 scripts/nexus_upload.py edit --summary "<≤350 字符>" --description-file nexus/description-<ver>.txt`
    （description 用页面编辑器同一套 BBCode/纯文本；只提交提供的字段；`summary` 上限 350）
  - 发版上传：
    `python3 scripts/nexus_upload.py upload --file dist/ModManager-<ver>.zip --file-id 8585121 --version <ver> --name "ModManager <ver>" --description "<≤255 字符>" --changelog-file nexus/changelog-<ver>.txt`
- **流程**：`POST /v3/uploads` → PUT 到 presigned URL → `POST /v3/uploads/{id}/finalise` → 轮询 `state=available`
  → `POST /v3/mod-files/{file_id}/versions`（`update_mod_version: true` 同时更新模组页版本号）
  → `POST /v3/mods/{mod_id}/changelogs`（**追加**，重复调用会多一条，只调一次）。
- 上传后 `security_scan_status` 先是 `unverified`，扫描通过变 `cleared`；到页面上确认一下。
- 仅支持 zip ≤ 100 MiB（更大的要走 multipart，脚本未实现）。
