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
| **Requirements** | `SMAPI 4.0.0 or later`；游戏版本 `1.6+`（当前实测 1.6.x） |
| **Version** | 与 `manifest.json` 的 `Version` 一致（当前 `1.1.0`） |
| **Filename** | `ModManager-1.1.0.zip`（`scripts/package.sh` 的产物，直接上传） |

### 包内容

`./scripts/package.sh` 产出的 zip 顶层是 `ModManager/`，必须含：

```
ModManager/ModManager.dll
ModManager/ModManager.Core.dll
ModManager/manifest.json
ModManager/config.json
ModManager/README.md
ModManager/i18n/default.json   ← 不能漏、不能打平
ModManager/i18n/zh.json
```

`i18n/` 缺了游戏里只剩 `(no translation: xxx)`；打平到根目录也不会被读取。
欢迎社区提翻译 PR（新增语言的做法见 `README.md` 的「翻译」一节）。

### Description（英文版，放在前面给 N 网用户看）

```
Mod Manager lets you see every mod installed in your Mods folder and turn it on or off
without leaving the game.

- Open from the title screen with the "Mods" button, or press F9 in-game.
- Each row shows name, version, author, status and a toggle switch.
- Click a row (or Enter/Space) to enable or disable it. Rows with missing dependencies,
  disabled requirements or broken manifests are marked so you can spot them at a glance.
- Changes apply on the next launch, because SMAPI only reads the Mods folder at startup.
- Also adds `modmgr`, `modmgr_check`, `modmgr_enable` and `modmgr_disable` console commands.

English and Simplified Chinese UI texts are included; the language follows the game setting.

No zip installing, no auto-update checks, no network access. It only moves mod folders
between Mods and Mods.disabled.

Requirements: SMAPI 4.0.0+, Stardew Valley 1.6+.
```

### Description（中文版，接在英文后面）

```
游戏内查看、启用或停用已安装的星露谷模组：

- 标题界面右上角「模组」按钮打开，或在游戏中按 F9。
- 每行显示名称、版本、作者、状态和开关；缺前置、前置被禁用、清单损坏会用颜色标出。
- 点一行（或 Enter / 空格）即时启停，改动在下次启动游戏时生效（SMAPI 只在启动时读 Mods）。
- 附带 `modmgr` / `modmgr_check` / `modmgr_enable` / `modmgr_disable` 控制台命令。

不联网、不检查更新、不做 zip 安装，只做「查看 + 启停」，只移动 Mods 与 Mods.disabled 里的目录。

前置：SMAPI 4.0.0+，游戏 1.6+。
```

### 图片

Nexus 首图建议 **1280×720**（16:9），内容：游戏内菜单打开、列表里同时有「正常 / 已禁用 / 有问题」
三种状态的截图。可以从仓库 `shots/` 里挑；没有合适的就按「发布前还缺」清单补拍。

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

- Tag：`v1.1.0`（与 manifest `Version` 一致）
- Release 附件：**只上传 `dist/ModManager-1.1.0.zip`**，不要再套一层 zip 或附源码包
- Release notes：至少写清「新增 / 修复 / 破坏性变更」；UniqueID 变更必须单独标红

`.gitignore` 已经排除 `bin/`、`obj/`、`dist/`，别把构建产物提交进仓库。

---

## 4. SMAPI 收录（smapi.io/mods）

提交地址：<https://smapi.io/mods>

收录要求（逐条对照本模组）：

| 要求 | 本模组现状 |
|---|---|
| 游戏版本 **SDV 1.6.14+** | ✅ 1.6 实测通过 |
| `manifest.json` 合规（Name/Author/Version/Description/UniqueID/EntryDll） | ✅ 字段齐全，`MinimumApiVersion` = 4.0.0 |
| 有 **UpdateKeys** 才能做自动更新检查 | ❌ 暂缺，见下 |
| 链接可公开访问（Nexus / GitHub） | 发布后补 |
| 不修改游戏安装目录、无恶意行为 | ✅ 只移动 `Mods/` 下的模组目录 |

### 为什么现在没有 `UpdateKeys`

`UpdateKeys` 常见形式：

```json
"UpdateKeys": [ "Nexus:12345" ]
```

`12345` 是 **Nexus 页面 ID**，页面创建之前拿不到；现在写死或写错会让 SMAPI 的更新检查
指向错误页面。因此：

1. 先发布 Nexus 页面，拿到 URL 里的数字 ID（如 `nexusmods.com/stardewvalley/mods/12345` → `12345`）；
2. 把 `"UpdateKeys": [ "Nexus:12345" ]` 加进 `Src/ModManager/manifest.json`；
3. 重新构建、重打 zip、发一个 patch 版本。

SMAPI 收录本身**不要求** UpdateKeys；没有它也能被收录，只是用户不会收到自动更新提示。
所以顺序是：先收录 → 再补 UpdateKeys → 之后每次发版都能自动提示更新。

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
- [ ] **50+ 模组滚动性能**：装 50 个以上模组，列表滚动到 300+ 行不卡顿、滚动条比例正确、
      鼠标点击与键盘上下移动一致。
- [ ] **Windows 游戏运行中启停的失败提示**：游戏运行中尝试启停，应看到红字
      「请完全退出游戏后再试」，且目录没有被移动坏、下次启动模组仍在。
- [ ] **config.json 损坏时不影响加载**：把 `Mods/ModManager/config.json` 改成非法 JSON
      （如 `{`），启动游戏：模组仍加载、菜单可用、日志给一条可读警告，不抛异常。
- [ ] **zip 内容检查**：`unzip -l dist/ModManager-<version>.zip` 只有 5 个文件，无
      `__MACOSX`、`.DS_Store`、`bin/`、`obj/`。
- [ ] **manifest 检查**：解压后的 `manifest.json` 里 Author / UniqueID 是最终值（作者 `wdltd`、`UniqueID` 为 `wdltd.ModManager`），
      `Description` 英文在前。
- [ ] **README 截图更新**：`README.md` 里的界面截图与当前版本一致。
- [ ] **Nexus 首图**：1280×720，能看清三种状态徽标。
