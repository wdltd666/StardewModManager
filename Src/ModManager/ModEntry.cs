using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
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

    /// <summary>默认打开菜单的键；config.json 里可以改，游戏内菜单也能改。</summary>
    internal const SButton DefaultOpenKey = SButton.F9;

    private string _gameDir = string.Empty;
    private ModConfig _config = new();
    private SButton _openKey = DefaultOpenKey;
    private bool _debugAutoOpened;
    private bool _startupDone;
    private string? _configError;
    private int _titleSeenTicks;
    /// <summary>本次启动时真的加载了哪些模组（UniqueID）。整个会话不变，用来算「下次启动与这次的差集」。</summary>
    private readonly HashSet<string> _baselineLoaded = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _baselineUids = new(StringComparer.OrdinalIgnoreCase);
    private bool _baselineCaptured;
    private ScanResult? _lastScan;

    // ---- 更新检查：结果按「UniqueID + 版本」缓存，同一份结果不重复请求 ----
    private readonly Dictionary<string, ModUpdateInfo> _updateCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<PendingUpdateCheck> _pendingUpdateChecks = new();
    private int _updateRevision;

    private sealed class PendingUpdateCheck
    {
        public Task<Dictionary<string, ModUpdateInfo>> Task { get; init; } = null!;

        public List<(string Key, string UniqueId)> Mods { get; init; } = new();
    }

    /// <summary>待重启项 = 下次启动会加载的集合 与 本次启动已加载集合 的对称差（未加载的模组不参与）。</summary>
    internal int PendingRestartCount => _lastScan is null ? 0 : CountPending(_lastScan.Mods);

    /// <summary>当前生效的菜单快捷键（config.json 的 OpenMenuKey）。</summary>
    internal SButton OpenKey => _openKey;

    /// <summary>更新检查结果（只读视图，由 OnUpdateTicked 在主线程写入）。</summary>
    internal IReadOnlyDictionary<string, ModUpdateInfo> UpdateCache => _updateCache;

    /// <summary>结果或待查状态变化时 +1，界面据此刷新。</summary>
    internal int UpdateRevision => _updateRevision;

    /// <summary>缓存键：UniqueID + 版本号，重扫后版本没变就能复用。</summary>
    internal static string UpdateCacheKey(ModRecord mod)
    {
        var uid = string.IsNullOrWhiteSpace(mod.UniqueId) ? "path:" + mod.RelPath : mod.UniqueId;
        return uid + "@" + (mod.Version ?? string.Empty).Trim();
    }

    /// <summary>这个模组的检查是否正排队/在跑。</summary>
    internal bool IsUpdatePending(ModRecord mod)
    {
        var key = UpdateCacheKey(mod);
        return _pendingUpdateChecks.Any(p => p.Mods.Any(m => string.Equals(m.Key, key, StringComparison.Ordinal)));
    }

    /// <summary>
    /// 菜单打开/重扫后调用：给还没查过（或版本变了）的已启用模组发一次后台检查。
    /// 已有缓存、正在检查、没有 UpdateKeys 的都不再发请求。
    /// </summary>
    internal void EnsureUpdateCheck(IReadOnlyList<ModRecord> mods)
    {
        try
        {
            var toCheck = new List<ModRecord>();
            var keys = new List<(string Key, string UniqueId)>();
            var seenUids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var mod in mods)
            {
                if (!mod.Enabled || mod.NotLoaded || mod.Broken)
                {
                    continue;
                }

                if (mod.UpdateKeys.Count == 0 || string.IsNullOrWhiteSpace(mod.UniqueId))
                {
                    continue;
                }

                var key = UpdateCacheKey(mod);
                if (_updateCache.ContainsKey(key) || IsUpdatePending(mod) || !seenUids.Add(mod.UniqueId))
                {
                    continue;
                }

                toCheck.Add(mod);
                keys.Add((key, mod.UniqueId));
            }

            if (toCheck.Count == 0)
            {
                return;
            }

            var task = ModUpdateClient.CheckAsync(toCheck);
            _pendingUpdateChecks.Add(new PendingUpdateCheck { Task = task, Mods = keys });
            _updateRevision++;
        }
        catch (Exception ex)
        {
            // 契约上 CheckAsync 不抛，这里只兜底，出错就当检查失败，不打扰游戏
            Monitor.Log(Translate("log.updateFailed", new { message = ex.Message }), LogLevel.Warn);
        }
    }

    /// <summary>手动重试某个模组：丢掉它的缓存再查一次。</summary>
    internal void RetryUpdate(ModRecord mod)
    {
        _updateCache.Remove(UpdateCacheKey(mod));
        _updateRevision++;
        EnsureUpdateCheck(new[] { mod });
    }

    /// <summary>每 tick 在主线程收一次后台检查的结果（Task 的续体跑在线程池，不能去动 UI 状态）。</summary>
    private void PollUpdateChecks()
    {
        if (_pendingUpdateChecks.Count == 0)
        {
            return;
        }

        for (var i = _pendingUpdateChecks.Count - 1; i >= 0; i--)
        {
            var pending = _pendingUpdateChecks[i];
            if (!pending.Task.IsCompleted)
            {
                continue;
            }

            _pendingUpdateChecks.RemoveAt(i);
            Dictionary<string, ModUpdateInfo>? results = null;
            try
            {
                results = pending.Task.Result;
            }
            catch (Exception ex)
            {
                Monitor.Log(Translate("log.updateFailed", new { message = ex.Message }), LogLevel.Warn);
            }

            var available = 0;
            foreach (var (key, uid) in pending.Mods)
            {
                var info = results is not null && results.TryGetValue(uid, out var found)
                    ? found
                    : new ModUpdateInfo { State = ModUpdateState.Failed };
                _updateCache[key] = info;
                if (info.State == ModUpdateState.Available)
                {
                    available++;
                }
            }

            _updateRevision++;
            Monitor.Log(
                Translate("log.updateSummary", new { count = pending.Mods.Count, available }),
                LogLevel.Info);
        }
    }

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
        _openKey = ParseKey(_config.OpenMenuKey);

        helper.Events.Display.RenderedActiveMenu += OnRenderedActiveMenu;
        helper.Events.Display.MenuChanged += OnMenuChanged;
        helper.Events.Input.ButtonPressed += OnButtonPressed;
        helper.Events.GameLoop.UpdateTicked += OnUpdateTicked;
    }

    // ------------------------------------------------------------ 快捷键

    /// <summary>把 config 里读到的字符串转成 SButton；解析不出来就回落默认键。</summary>
    private SButton ParseKey(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return DefaultOpenKey;
        }

        if (Enum.TryParse<SButton>(text.Trim(), ignoreCase: true, out var key) && key != SButton.None)
        {
            return key;
        }

        Monitor.Log(Translate("log.hotkeyInvalid", new { key = text }), LogLevel.Warn);
        return DefaultOpenKey;
    }

    /// <summary>修饰键和鼠标键不能当菜单键（按下去只为组合用，绑上会打架）。</summary>
    internal static bool IsUsableOpenKey(SButton key)
    {
        var name = key.ToString();
        if (name.StartsWith("Mouse", StringComparison.Ordinal))
        {
            return false;
        }

        // 菜单自己用掉的键也不许绑：否则按一下既关闭又当导航，行为说不清
        return name is not ("LeftShift" or "RightShift" or "LeftControl" or "RightControl"
            or "LeftAlt" or "RightAlt" or "LeftWindows" or "RightWindows"
            or "None" or "Escape" or "Up" or "Down" or "W" or "S"
            or "Enter" or "Space" or "Delete" or "Back");
    }

    /// <summary>游戏内改键：立刻生效、写回 config.json，并给菜单一行提示。</summary>
    internal string SetOpenKey(SButton key)
    {
        _openKey = key;
        _config.OpenMenuKey = key.ToString();
        TrySaveConfig(_config);

        Monitor.Log(Translate("log.hotkeySaved", new { key = key.ToString() }), LogLevel.Info);
        return Translate("hotkey.saved", new { key = key.ToString() });
    }

    internal string ResetOpenKey() => SetOpenKey(DefaultOpenKey);

    /// <summary>F 键之外的键多半会和游戏操作或其他模组撞车，只提醒、不阻止。</summary>
    internal static bool LooksConflictFree(SButton key)
    {
        var name = key.ToString();
        return name.Length >= 2 && name[0] == 'F' && int.TryParse(name[1..], out var n) && n is >= 1 and <= 24;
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

        public string? OpenMenuKey { get; set; }
    }

    private ModConfig LoadConfig()
    {
        ModConfig config;
        try
        {
            config = Helper.Data.ReadJsonFile<ModConfig>("config.json") ?? new ModConfig();
        }
        catch (Exception ex)
        {
            _configError = ex.Message;
            config = new ModConfig();
        }

        // 老配置里没有这一项：补上默认值并写回，玩家打开 config.json 就能看到怎么改
        if (string.IsNullOrWhiteSpace(config.OpenMenuKey))
        {
            config.OpenMenuKey = DefaultOpenKey.ToString();
            TrySaveConfig(config);
        }

        return config;
    }

    private void TrySaveConfig(ModConfig config)
    {
        try
        {
            Helper.Data.WriteJsonFile("config.json", config);
        }
        catch (Exception ex)
        {
            Monitor.Log(Translate("log.configSaveError", new { message = ex.Message }), LogLevel.Warn);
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

        // 菜单关了：它自己的图片纹理、裁剪用的 SpriteBatch 都归它释放
        closed.DisposeResources();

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
            // 改键模式：这一下按键归改键用，别的操作一律不响应
            if (menu.AwaitingKey)
            {
                menu.HandleKeyCapture(e.Button);
                Helper.Input.Suppress(e.Button);
                return;
            }

            // Esc 优先退搜索框 / 清筛选，最后才关菜单
            if (e.Button == SButton.Escape)
            {
                if (!menu.HandleEscape())
                {
                    menu.CloseMenu();
                }

                Helper.Input.Suppress(e.Button);
                return;
            }

            // 搜索框聚焦时：字母 / 数字 / 空格 / 退格归搜索框
            if (menu.SearchFocused && menu.HandleSearchKey(e.Button))
            {
                Helper.Input.Suppress(e.Button);
                return;
            }

            // 搜索框里按 Enter：先退出输入框，保留关键词
            if (menu.SearchFocused && e.Button == SButton.Enter)
            {
                menu.LeaveSearch();
                Helper.Input.Suppress(e.Button);
                return;
            }

            // 打开状态下再按同一个快捷键 = 关闭（与 Esc 并存）
            if (e.Button == _openKey)
            {
                menu.CloseMenu();
                Helper.Input.Suppress(e.Button);
                return;
            }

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
            }

            return;
        }

        // 快捷键（默认 F9）：标题界面或游戏进行中（无其他菜单时）打开
        if (e.Button != _openKey)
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
        PollUpdateChecks();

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

    internal bool ToggleMod(ModRecord mod, out string? error, out string? notice)
    {
        error = null;
        notice = null;

        // 本次启动真的加载过它 → 停用只是把文件夹挪走，这一局它照常跑，得说清楚
        var loadedThisSession = mod.Enabled && IsLoadedThisSession(mod);
        var result = mod.Enabled ? ModToggler.Disable(mod) : ModToggler.Enable(mod);
        if (!result.Success)
        {
            error = result.Error;
            return false;
        }

        if (!result.Enabled && loadedThisSession)
        {
            notice = Translate("notice.sessionLoaded");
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

    private bool IsLoadedThisSession(ModRecord mod)
        => _baselineLoaded.Contains(IdentityOf(mod.UniqueId, mod.RelPath));

    internal bool AnyLoadedThisSession(IEnumerable<ModRecord> mods)
        => mods.Any(m => m.Enabled && !m.NotLoaded && IsLoadedThisSession(m));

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

        if (!enable && IsLoadedThisSession(matches[0]))
        {
            Monitor.Log(Translate("notice.sessionLoaded"), LogLevel.Info);
        }
    }
}
