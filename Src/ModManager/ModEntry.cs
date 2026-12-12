using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Xna.Framework;
using ModManager.Core;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Menus;

namespace ModManager;

/// <summary>
/// SMAPI 入口：扫描/日志/控制台命令 + 游戏内菜单入口（标题界面按钮、F9）。
/// </summary>
public sealed class ModEntry : Mod
{
    private const string ListCommand = "modmgr";
    private const string CheckCommand = "modmgr_check";
    private const string DisableCommand = "modmgr_disable";
    private const string EnableCommand = "modmgr_enable";

    private const int DebugAutoOpenDelayTicks = 120; // 60 tick/秒 × 2 秒

    private string _gameDir = string.Empty;
    private ModConfig _config = new();
    private bool _debugAutoOpened;
    private bool _startupDone;
    private string? _configError;
    private int _titleSeenTicks;
    /// <summary>本次启动时真的加载了哪些模组（UniqueID）。整个会话不变，用来算「下次启动与这次的差集」。</summary>
    private readonly HashSet<string> _baselineLoaded = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _baselineUids = new(StringComparer.OrdinalIgnoreCase);
    private bool _baselineCaptured;
    private ScanResult? _lastScan;

    /// <summary>待重启项 = 下次启动会加载的集合 与 本次启动已加载集合 的对称差（未加载的模组不参与）。</summary>
    internal int PendingRestartCount => _lastScan is null ? 0 : CountPending(_lastScan.Mods);

    private int CountPending(IEnumerable<ModRecord> mods)
    {
        var list = mods.ToList();
        // 同一 UniqueID 装了多份：SMAPI 会把这些副本全部拒载，开关哪一份都不会改变结果
        var duplicatedUids = list
            .Where(m => !string.IsNullOrWhiteSpace(m.UniqueId))
            .GroupBy(m => m.UniqueId, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var count = 0;
        foreach (var mod in list)
        {
            // SMAPI 根本加载不了的模组不参与：开关它不会改变下次启动的结果，算了就是永久假警报
            if (CannotLoad(mod))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(mod.UniqueId) && duplicatedUids.Contains(mod.UniqueId))
            {
                continue;
            }

            // 同一 UniqueID 已经在基线里（另一个路径）→ 重名的这份下次启动仍会被 SMAPI 拒载，也不会变
            if (mod.NotLoaded && !string.IsNullOrWhiteSpace(mod.UniqueId) && _baselineUids.Contains(mod.UniqueId))
            {
                continue;
            }

            var inBaseline = _baselineLoaded.Contains(IdentityOf(mod.UniqueId, mod.RelPath));
            if (mod.Enabled != inBaseline)
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>坏清单 / 缺前置 / 缺 EntryDll：无论启用与否，下次启动都加载不了，不参与待重启差分。</summary>
    private static bool CannotLoad(ModRecord mod)
    {
        if (mod.Status is ModStatus.BrokenManifest or ModStatus.MissingDependency)
        {
            return true;
        }

        foreach (var problem in mod.Problems)
        {
            if (problem.Kind is ProblemKind.BrokenManifest
                or ProblemKind.MissingEntryDll
                or ProblemKind.MissingDependency
                or ProblemKind.MissingContentPackFramework)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>比对用的身份：优先 UniqueID，没有就退回相对路径（坏清单也能与基线对上号）。</summary>
    private static string IdentityOf(string? uniqueId, string? relPath)
        => string.IsNullOrWhiteSpace(uniqueId) ? "path:" + relPath : "uid:" + uniqueId;

    /// <summary>取 i18n 文案：跟随游戏内语言，英文走 default.json，简中走 zh.json。</summary>
    internal string Translate(string key, object? tokens = null) => Helper.Translation.Get(key, tokens);


    internal static string StatusKey(ModStatus status) => status switch
    {
        ModStatus.Normal => "status.normal",
        ModStatus.Disabled => "status.disabled",
        _ => "status.problem",
    };

    public override void Entry(IModHelper helper)
    {
        _gameDir = ResolveGameDir();
        _config = LoadConfig();

        helper.Events.Display.RenderedActiveMenu += OnRenderedActiveMenu;
        helper.Events.Display.MenuChanged += OnMenuChanged;
        helper.Events.Input.ButtonPressed += OnButtonPressed;
        helper.Events.GameLoop.UpdateTicked += OnUpdateTicked;
    }

    /// <summary>
    /// Entry / GameLaunched 阶段游戏还没选定界面语言，Translation 会一律回落英文，
    /// 所以所有面向用户的文案推迟到标题界面第一次 Tick（此时语言已就绪）。
    /// </summary>
    private void TryStartup()
    {
        // 标题界面出现后 SMAPI 还要等游戏把界面语言初始化完（约 2 秒），
        // 这段时间里 Translation.Get 一律回落英文，所以多等 120 tick 再输出日志。
        if (_startupDone || Game1.activeClickableMenu is not TitleMenu || _titleSeenTicks < DebugAutoOpenDelayTicks)
        {
            return;
        }

        _startupDone = true;

        if (string.IsNullOrEmpty(_gameDir))
        {
            Monitor.Log(Translate("log.noGameDir"), LogLevel.Error);
        }
        else
        {
            Monitor.Log(Translate("log.gameDir", new { dir = _gameDir }), LogLevel.Trace);
        }

        if (_configError is not null)
        {
            Monitor.Log(Translate("log.configError", new { message = _configError }), LogLevel.Warn);
        }

        if (_config.DebugAutoOpen)
        {
            Monitor.Log(Translate("log.debugAutoOpenOn"), LogLevel.Info);
        }

        Helper.ConsoleCommands.Add(ListCommand, Translate("command.list.description"), OnList);
        Helper.ConsoleCommands.Add(CheckCommand, Translate("command.check.description"), OnCheck);
        Helper.ConsoleCommands.Add(DisableCommand, Translate("command.disable.description"), OnDisable);
        Helper.ConsoleCommands.Add(EnableCommand, Translate("command.enable.description"), OnEnable);

        LogScan(ScanNow(), announceCount: true);
    }

    // ------------------------------------------------------------ 配置

    private sealed class ModConfig
    {
        public bool DebugAutoOpen { get; set; }
    }

    private ModConfig LoadConfig()
    {
        try
        {
            return Helper.Data.ReadJsonFile<ModConfig>("config.json") ?? new ModConfig();
        }
        catch (Exception ex)
        {
            _configError = ex.Message;
            return new ModConfig();
        }
    }

    // ------------------------------------------------------------ 菜单入口

    private static Rectangle TitleButtonBounds()
    {
        var viewport = Game1.uiViewport;
        return new Rectangle(viewport.Width - 32 - 104, 92, 104, 44);
    }

    private static bool IsOverTitleButton()
    {
        return Game1.activeClickableMenu is TitleMenu && TitleButtonBounds().Contains(Game1.getMouseX(), Game1.getMouseY());
    }

    private void OpenModMenu(bool returnToTitle)
    {
        Game1.playSound("bigSelect");
        Game1.activeClickableMenu = new ModMenu(this, ScanNow(), returnToTitle);
    }

    private void OnRenderedActiveMenu(object? sender, RenderedActiveMenuEventArgs e)
    {
        // 只在标题界面画入口按钮；菜单被我们替换后这里自然不再画
        if (Game1.activeClickableMenu is not TitleMenu)
        {
            return;
        }

        var bounds = TitleButtonBounds();
        var hovered = bounds.Contains(Game1.getMouseX(), Game1.getMouseY());

        IClickableMenu.drawTextureBox(
            e.SpriteBatch,
            Game1.menuTexture,
            new Rectangle(0, 256, 60, 60),
            bounds.X,
            bounds.Y,
            bounds.Width,
            bounds.Height,
            hovered ? Color.Wheat : Color.White,
            1f,
            false,
            -1f);

        var label = Translate("button.mod");
        var size = Game1.smallFont.MeasureString(label);
        Utility.drawTextWithShadow(
            e.SpriteBatch,
            label,
            Game1.smallFont,
            new Vector2(bounds.Center.X - size.X / 2f, bounds.Center.Y - size.Y / 2f),
            Game1.textColor);
    }

    private void OnMenuChanged(object? sender, MenuChangedEventArgs e)
    {
        if (e.OldMenu is not ModMenu closed)
        {
            return;
        }

        var pending = PendingRestartCount;
        if (pending > 0)
        {
            Monitor.Log($"[Mod Manager] {Translate("log.pendingRestart", new { count = pending })}", LogLevel.Info);
        }

        // 兜底：如果菜单是被游戏自己关掉的（或别处把 activeClickableMenu 置空），
        // 从标题界面打开的情况必须还原标题菜单，否则回不到主菜单。
        if (e.NewMenu is null && closed.ReturnToTitle)
        {
            Game1.activeClickableMenu = new TitleMenu();
        }
    }

    private void OnButtonPressed(object? sender, ButtonPressedEventArgs e)
    {
        // 标题界面：左键点右上角「模组」按钮
        if (e.Button == SButton.MouseLeft && IsOverTitleButton())
        {
            OpenModMenu(returnToTitle: true);
            Helper.Input.Suppress(e.Button);
            return;
        }

        // 游戏菜单打开时：键盘操作
        if (Game1.activeClickableMenu is ModMenu menu)
        {
            switch (e.Button)
            {
                case SButton.Up:
                case SButton.W:
                    menu.MoveSelection(-1);
                    Helper.Input.Suppress(e.Button);
                    return;
                case SButton.Down:
                case SButton.S:
                    menu.MoveSelection(1);
                    Helper.Input.Suppress(e.Button);
                    return;
                case SButton.Enter:
                case SButton.Space:
                    menu.ToggleSelected();
                    Helper.Input.Suppress(e.Button);
                    return;
                case SButton.Escape:
                    menu.CloseMenu();
                    Helper.Input.Suppress(e.Button);
                    return;
            }

            return;
        }

        // F9：标题界面或游戏进行中（无其他菜单时）打开
        if (e.Button != SButton.F9)
        {
            return;
        }

        if (Game1.activeClickableMenu is null)
        {
            OpenModMenu(returnToTitle: false);
            Helper.Input.Suppress(e.Button);
        }
        else if (Game1.activeClickableMenu is TitleMenu)
        {
            OpenModMenu(returnToTitle: true);
            Helper.Input.Suppress(e.Button);
        }
    }

    private void OnUpdateTicked(object? sender, UpdateTickedEventArgs e)
    {
        if (Game1.activeClickableMenu is TitleMenu)
        {
            _titleSeenTicks++;
        }
        else
        {
            _titleSeenTicks = 0;
        }

        TryStartup();

        if (!_config.DebugAutoOpen || _debugAutoOpened)
        {
            return;
        }

        if (Game1.activeClickableMenu is not TitleMenu || _titleSeenTicks < DebugAutoOpenDelayTicks)
        {
            return;
        }

        _debugAutoOpened = true;
        Monitor.Log($"[Mod Manager] {Translate("log.debugAutoOpenOpened")}", LogLevel.Info);
        OpenModMenu(returnToTitle: true);
    }

    // ------------------------------------------------------------ 菜单回调

    internal ScanResult? Rescan() => ScanNow();

    internal bool ToggleMod(ModRecord mod, out string? error)
    {
        error = null;
        var result = mod.Enabled ? ModToggler.Disable(mod) : ModToggler.Enable(mod);
        if (!result.Success)
        {
            error = result.Error;
            return false;
        }

        Monitor.Log(
            Translate("log.toggleDone", new
            {
                state = Translate(result.Enabled ? "command.state.enabled" : "command.state.disabled"),
                name = result.ModName,
                uid = result.UniqueId,
                path = TogglePath(result.Enabled, result.RelPath),
            }),
            LogLevel.Info);
        return true;
    }

    private static string TogglePath(bool enabled, string relPath)
        => $"{(enabled ? ModScanner.ModsDirName : ModScanner.DisabledDirName)}/{relPath}";

    /// <summary>整组启停：Core 负责依赖顺序与失败回滚，这里只记日志与重启提醒。</summary>
    internal BatchToggleResult ToggleGroup(ModGroup group)
    {
        var enable = group.State != GroupState.All;
        var result = enable ? ModToggler.EnableMany(group.Members) : ModToggler.DisableMany(group.Members);
        if (!result.Success)
        {
            Monitor.Log(Translate("log.groupFailed", new { error = result.Error }), LogLevel.Warn);
            return result;
        }

        foreach (var moved in result.Moved)
        {
            Monitor.Log(
                Translate("log.toggleDone", new
                {
                    state = Translate(moved.Enabled ? "command.state.enabled" : "command.state.disabled"),
                    name = moved.ModName,
                    uid = moved.UniqueId,
                    path = TogglePath(moved.Enabled, moved.RelPath),
                }),
                LogLevel.Info);
        }

        return result;
    }

    // ------------------------------------------------------------ 扫描 / 日志

    /// <summary>
    /// 优先用 SMAPI 的 Constants.GamePath；取不到就从自己的安装位置回推：
    /// &lt;game&gt;/Mods/ModManager → 上两级就是 &lt;game&gt;。绝不写死绝对路径。
    /// </summary>
    private string ResolveGameDir()
    {
        try
        {
            var fromRuntime = Constants.GamePath;
            if (!string.IsNullOrWhiteSpace(fromRuntime) && Directory.Exists(fromRuntime))
            {
                return Path.GetFullPath(fromRuntime);
            }
        }
        catch (Exception)
        {
            // 某些 SMAPI 版本 / 环境下这个属性不可用，走回退路径
        }

        try
        {
            // Helper.DirectoryPath = <game>/Mods/ModManager
            var modsDir = Path.GetDirectoryName(Path.GetFullPath(Helper.DirectoryPath).TrimEnd(Path.DirectorySeparatorChar));
            var gameDir = modsDir is null ? null : Path.GetDirectoryName(modsDir);
            return gameDir is not null && Directory.Exists(gameDir) ? gameDir : string.Empty;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    private ScanResult? ScanNow()
    {
        if (string.IsNullOrEmpty(_gameDir))
        {
            return null;
        }

        try
        {
            var modsDir = Path.Combine(_gameDir, ModScanner.ModsDirName);
            var disabledDir = Path.Combine(_gameDir, ModScanner.DisabledDirName);
            var mods = new List<ModRecord>();

            // 文件系统扫描只用来拿"路径 + UniqueID"用于对账；展示字段一律来自 SMAPI 注册表
            var scanned = ModScanner.ScanFolder(modsDir, enabled: true);
            var byUid = new Dictionary<string, List<ModRecord>>(StringComparer.OrdinalIgnoreCase);
            foreach (var record in scanned)
            {
                if (string.IsNullOrWhiteSpace(record.UniqueId))
                {
                    continue;
                }

                if (!byUid.TryGetValue(record.UniqueId, out var bucket))
                {
                    byUid[record.UniqueId] = bucket = new List<ModRecord>();
                }

                bucket.Add(record);
            }

            var matched = new HashSet<ModRecord>(ReferenceEqualityComparer.Instance);

            // 已加载：取 SMAPI 眼里的真相（名称/版本/依赖都是它校验过的），不信任本地解析结果
            foreach (var info in Helper.ModRegistry.GetAll())
            {
                var uid = info.Manifest.UniqueID;
                if (!_baselineCaptured && !string.IsNullOrWhiteSpace(uid))
                {
                    _baselineUids.Add(uid);
                    if (byUid.TryGetValue(uid, out var baselineCandidates))
                    {
                        _baselineLoaded.Add(IdentityOf(uid, baselineCandidates[0].RelPath));
                    }
                }

                if (string.IsNullOrWhiteSpace(uid) || !byUid.TryGetValue(uid, out var candidates))
                {
                    continue;
                }

                var folder = candidates.FirstOrDefault(c => !matched.Contains(c));
                if (folder is null)
                {
                    continue;
                }

                matched.Add(folder);
                mods.Add(MapLoaded(info, folder));
            }

            // 已禁用：SMAPI 看不到，仍靠扫描 + 容错解析
            mods.AddRange(ModScanner.ScanFolder(disabledDir, enabled: false));

            // 装了但 SMAPI 没加载（坏清单 / ID 重名 / 缺 EntryDll / API 版本不够）
            foreach (var record in scanned.Where(r => !matched.Contains(r)))
            {
                record.Enabled = true;
                record.NotLoaded = true;
                mods.Add(record);
            }

            _baselineCaptured = true;
            var smapiVersion = ReadSmapiVersion();
            DependencyChecker.Check(mods, smapiVersion);

            // 已加载的模组以 SMAPI 为准，不让本地检查器再给它贴别的状态
            foreach (var mod in mods)
            {
                if (!mod.NotLoaded && mod.Enabled)
                {
                    mod.Status = ModStatus.Normal;
                    mod.Problems.Clear();
                }
            }

            var result = new ScanResult
            {
                GameDir = _gameDir,
                ModsDir = modsDir,
                DisabledDir = disabledDir,
                Mods = mods
                    .OrderBy(m => m.Enabled ? 0 : 1)
                    .ThenBy(m => m.Name.ToLowerInvariant(), StringComparer.Ordinal)
                    .ToList(),
                SmapiVersion = smapiVersion,
            };
            _lastScan = result;
            return result;
        }
        catch (Exception ex)
        {
            Monitor.Log(Translate("log.scanFailed", new { message = ex.Message }), LogLevel.Error);
            return null;
        }
    }

    /// <summary>SMAPI 注册表里的模组 → <see cref="ModRecord"/>（名称/版本/依赖都是 SMAPI 校验过的）。</summary>
    private static ModRecord MapLoaded(IModInfo info, ModRecord folder)
    {
        var manifest = info.Manifest;
        var record = new ModRecord
        {
            Name = manifest.Name ?? string.Empty,
            Author = manifest.Author ?? string.Empty,
            Version = manifest.Version?.ToString() ?? string.Empty,
            Description = manifest.Description ?? string.Empty,
            UniqueId = manifest.UniqueID ?? string.Empty,
            EntryDll = manifest.EntryDll,
            ContentPackFor = manifest.ContentPackFor?.UniqueID,
            MinimumApiVersion = manifest.MinimumApiVersion?.ToString(),
            MinimumGameVersion = manifest.MinimumGameVersion?.ToString(),
            Dependencies = (manifest.Dependencies ?? Array.Empty<IManifestDependency>())
                .Select(d => new ModDependency
                {
                    UniqueId = d.UniqueID ?? string.Empty,
                    IsRequired = d.IsRequired,
                    MinimumVersion = d.MinimumVersion?.ToString(),
                })
                .ToList(),
            UpdateKeys = (manifest.UpdateKeys ?? Array.Empty<string>()).ToList(),
            FolderPath = folder.FolderPath,
            FolderName = folder.FolderName,
            RelPath = folder.RelPath,
            RootDir = folder.RootDir,
            Enabled = true,
            Status = ModStatus.Normal,
        };
        // 展示字段用 SMAPI 的，安装来源（分组用）仍从 sidecar 回读，别让分组口径和桌面版裂开
        ModScanner.LoadSidecar(record);
        return record;
    }

    /// <summary>SMAPI 版本（Core 的 <c>ModScanner</c> 是从自带模组版本里读的，数值一致）。</summary>
    private static string? ReadSmapiVersion()
    {
        try
        {
            return Constants.ApiVersion?.ToString();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void LogScan(ScanResult? scan, bool announceCount)
    {
        if (scan is null)
        {
            return;
        }

        var enabled = scan.Mods.Count(m => m.Enabled);
        var disabled = scan.Mods.Count - enabled;
        var bad = scan.Mods.Count(m => m.Status is not (ModStatus.Normal or ModStatus.Disabled));

        if (announceCount)
        {
            Monitor.Log(
                Translate("log.scanSummary", new { count = scan.Mods.Count, enabled, disabled, problem = bad }),
                LogLevel.Info);
        }

        foreach (var mod in scan.Mods.Where(m => m.Status is not (ModStatus.Normal or ModStatus.Disabled)))
        {
            Monitor.Log(Translate("log.modProblem", new { name = mod.Name, status = Translate(StatusKey(mod.Status)), problem = mod.Problems.FirstOrDefault()?.Message ?? Translate("log.unknownProblem") }), LogLevel.Warn);
        }

        foreach (var mod in scan.Mods.Where(m => m.Status is ModStatus.Normal or ModStatus.Disabled)
                     .Where(m => m.Problems.Count > 0))
        {
            foreach (var problem in mod.Problems)
            {
                Monitor.Log($"{mod.Name}: {problem.Message}", LogLevel.Warn);
            }
        }

        foreach (var orphan in scan.FoldersWithoutManifest)
        {
            Monitor.Log(Translate("log.orphan", new { folder = Path.GetFileName(Path.GetDirectoryName(orphan) ?? string.Empty), name = Path.GetFileName(orphan) }), LogLevel.Info);
        }
    }

    // ------------------------------------------------------------ commands

    private void OnList(string command, string[] args)
    {
        var scan = ScanNow();
        if (scan is null)
        {
            return;
        }

        if (scan.Mods.Count == 0)
        {
            Monitor.Log(Translate("command.list.empty"), LogLevel.Info);
            return;
        }

        var normal = scan.Mods.Count(m => m.Status == ModStatus.Normal);
        var disabled = scan.Mods.Count(m => m.Status == ModStatus.Disabled);
        Monitor.Log(Translate("command.list.summary", new { count = scan.Mods.Count, normal, disabled, problem = scan.Mods.Count - normal - disabled }), LogLevel.Info);
        foreach (var mod in scan.Mods)
        {
            var version = string.IsNullOrEmpty(mod.Version) ? "-" : mod.Version;
            var uid = string.IsNullOrEmpty(mod.UniqueId) ? "-" : mod.UniqueId;
            Monitor.Log(Translate("command.list.row", new { state = Translate(mod.Enabled ? "command.state.enabled" : "command.state.disabled"), name = mod.Name, version, status = Translate(StatusKey(mod.Status)), uid }), LogLevel.Info);
        }
    }

    private void OnCheck(string command, string[] args)
    {
        var scan = ScanNow();
        if (scan is null)
        {
            return;
        }

        var issueCount = 0;
        foreach (var mod in scan.Mods.Where(m => m.Enabled))
        {
            foreach (var problem in mod.Problems)
            {
                issueCount++;
                Monitor.Log($"{mod.Name} ({mod.UniqueId}): {problem.Message}", LogLevel.Info);
            }
        }

        if (issueCount == 0)
        {
            Monitor.Log(Translate("command.check.ok", new { enabled = scan.EnabledCount, version = scan.SmapiVersion ?? "unknown" }), LogLevel.Info);
        }
        else
        {
            Monitor.Log(Translate("command.check.issues", new { count = issueCount }), LogLevel.Warn);
        }
    }

    private void OnDisable(string command, string[] args) => Toggle(args, enable: false);

    private void OnEnable(string command, string[] args) => Toggle(args, enable: true);

    private void Toggle(string[] args, bool enable)
    {
        var usage = enable ? "modmgr_enable <UniqueID>" : "modmgr_disable <UniqueID>";
        if (args.Length != 1)
        {
            Monitor.Log(Translate("command.usage", new { usage }), LogLevel.Info);
            return;
        }

        var scan = ScanNow();
        if (scan is null)
        {
            return;
        }

        var keyword = args[0];
        var matches = scan.Mods
            .Where(m => string.Equals(m.UniqueId, keyword, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (matches.Count == 0)
        {
            matches = scan.Mods
                .Where(m => string.Equals(m.FolderName, keyword, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        if (matches.Count == 0)
        {
            Monitor.Log(Translate("command.notFound", new { keyword }), LogLevel.Warn);
            return;
        }

        if (matches.Count > 1)
        {
            Monitor.Log(Translate("command.ambiguous", new { keyword, count = matches.Count }), LogLevel.Warn);
            foreach (var candidate in matches)
            {
                Monitor.Log(Translate("command.ambiguousItem", new { name = candidate.Name, uid = candidate.UniqueId, folder = candidate.FolderName }), LogLevel.Warn);
            }

            return;
        }

        var result = enable ? ModToggler.Enable(matches[0]) : ModToggler.Disable(matches[0]);
        if (!result.Success)
        {
            Monitor.Log(Translate("command.failed", new { error = result.Error }), LogLevel.Error);
            return;
        }

        var where = enable ? ModScanner.ModsDirName : ModScanner.DisabledDirName;
        Monitor.Log(
            Translate("command.done", new
            {
                state = Translate(enable ? "command.state.enabled" : "command.state.disabled"),
                name = result.ModName,
                uid = result.UniqueId,
                where,
                folder = matches[0].FolderName,
            }),
            LogLevel.Info);
    }
}
