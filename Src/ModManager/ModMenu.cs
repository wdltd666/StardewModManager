using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ModManager.Core;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Menus;

namespace ModManager;

/// <summary>
/// 游戏内模组管理器 v2：左边模组列表（搜索 / 筛选 / 分组 / 启停），
/// 右边选中模组的详情（Nexus 主图 / 简介 / 依赖 / 链接 / 更新状态）。
/// 只用游戏自带字体与贴图，不引入外部素材，保持和原版菜单的一体感。
/// </summary>
public sealed class ModMenu : IClickableMenu
{
    private const int Pad = 28;
    private const int SearchBoxHeight = 40;
    private const int FilterRowHeight = 30;
    private const int FooterBlockHeight = 50;
    private const int ColumnGap = 16;
    private const int MemberRowHeight = 56;
    private const int HeaderRowHeight = 40;
    private const int IndentWidth = 20;
    private const int CheckboxSize = 36;
    private const int ScrollBarWidth = 6;
    private const int TitleBlockHeight = 56;

    private static readonly Rectangle CheckboxChecked = StardewValley.Menus.OptionsCheckbox.sourceRectChecked;
    private static readonly Rectangle CheckboxUnchecked = StardewValley.Menus.OptionsCheckbox.sourceRectUnchecked;

    // 60 tick/秒 × 3 秒 / 6 秒
    private const int ErrorFrames = 180;
    private const int NoticeFrames = 360;

    private enum ListFilter
    {
        All,
        Updatable,
        Issues,
        Enabled,
        Disabled,
    }

    private enum DetailKind
    {
        Text,
        Image,
        Button,
        Line,
    }

    private readonly ModEntry _owner;
    private readonly bool _returnToTitle;
    private readonly List<ModRecord> _mods;
    private readonly ModScreenshotCache _screenshots = new();
    private readonly List<Row> _rows = new();
    private readonly List<DetailItem> _detailItems = new();
    private Dictionary<ModRecord, int> _depCounts = new(ReferenceEqualityComparer.Instance);
    private string _modsDir;

    private int _selected = -1;
    private int _scroll;
    private int _lastScrollWheelValue;
    private int _hoverRow = -1;
    private string? _error;
    private int _errorFramesLeft;
    private string? _notice;
    private int _noticeFramesLeft;
    private Color _noticeColor = Color.Gray;
    private bool _awaitingKey;

    private string _searchText = string.Empty;
    private bool _searchFocused;
    private int _caretFrames;
    private ListFilter _filter = ListFilter.All;

    private int _detailScroll;
    private int _detailHeight;
    private ModRecord? _detailMod;
    private int _lastUpdateRevision;


    /// <summary>一行：组头（40px）或模组行（56px，组员缩进）。</summary>
    private sealed class Row
    {
        public ModGroup? Group { get; init; }

        public ModRecord? Mod { get; init; }

        public bool Indented { get; init; }

        public bool IsHeader => Group is not null;

        public int Height => IsHeader ? HeaderRowHeight : MemberRowHeight;
    }

    /// <summary>右侧详情里的一块内容（文本行 / 图片 / 按钮 / 分隔线），坐标相对内容区左上角。</summary>
    private sealed class DetailItem
    {
        public DetailKind Kind { get; init; }

        public int X { get; init; }

        public int Y { get; init; }

        public int W { get; init; }

        public int H { get; init; }

        public string Text { get; init; } = string.Empty;

        public SpriteFont? Font { get; init; }

        public Color Color { get; init; } = Color.Black;

        public Action? OnClick { get; init; }
    }

    public ModMenu(ModEntry owner, ScanResult? scan, bool returnToTitle)
        : base(CalcX(), CalcY(), CalcWidth(), CalcHeight(), showUpperRightCloseButton: false)
    {
        _owner = owner;
        _returnToTitle = returnToTitle;
        _mods = scan?.Mods ?? new List<ModRecord>();
        _modsDir = scan?.ModsDir ?? string.Empty;

        try
        {
            _lastScrollWheelValue = Game1.input.GetMouseState().ScrollWheelValue;
        }
        catch (Exception)
        {
            _lastScrollWheelValue = 0;
        }

        RebuildRows();
        if (_rows.Count > 0)
        {
            var firstMod = _rows.FindIndex(r => r.Mod is not null);
            _selected = firstMod >= 0 ? firstMod : 0;
        }

        RebuildDetail();
        _owner.EnsureUpdateCheck(_mods);
        _lastUpdateRevision = _owner.UpdateRevision;
    }

    /// <summary>打开时若替换掉的是标题菜单，关闭时要还原回标题菜单。</summary>
    public bool ReturnToTitle => _returnToTitle;

    /// <summary>菜单关闭时由 ModEntry 调：释放截图缓存持有的纹理。</summary>
    internal void DisposeResources()
    {
        _screenshots.Dispose();
    }

    // ------------------------------------------------------------ geometry

    private static int CalcWidth()
    {
        var viewport = Game1.uiViewport.Width;
        var width = Math.Min(1240, Math.Max(760, viewport - 120));
        return Math.Max(320, Math.Min(width, viewport - 16));
    }

    private static int CalcHeight()
    {
        var viewport = Game1.uiViewport.Height;
        var height = Math.Min(700, Math.Max(460, viewport - 120));
        return Math.Max(320, Math.Min(height, viewport - 16));
    }

    private static int CalcX() => (Game1.uiViewport.Width - CalcWidth()) / 2;

    private static int CalcY() => (Game1.uiViewport.Height - CalcHeight()) / 2;

    private int TitleY => yPositionOnScreen + 8;

    private int SearchTop => yPositionOnScreen + TitleBlockHeight + 8;

    private int FilterTop => SearchTop + SearchBoxHeight + 4;

    private int ContentTop => FilterTop + FilterRowHeight + 4;

    private int FooterTop => yPositionOnScreen + height - FooterBlockHeight;

    private int FooterY => FooterTop + 8;

    private int ListTop => ContentTop;

    private int ListBottom => FooterTop - 6;

    private int ContentLeft => xPositionOnScreen + Pad;

    private int ContentRight => xPositionOnScreen + width - Pad;

    private int RightTop => SearchTop;

    private int RightBottom => ListBottom;

    private int LeftWidth
    {
        get
        {
            var total = ContentRight - ContentLeft;
            var left = Math.Clamp((int)(total * 0.44f), 340, 520);
            // 窄窗口时给右栏保底，宁可左栏再挤一点
            left = Math.Min(left, total - ColumnGap - 240);
            return Math.Max(160, left);
        }
    }

    /// <summary>左栏列表内容的右边界（滚动条左侧）。</summary>
    private int LeftRight => ContentLeft + LeftWidth - 14;

    private int RightX => ContentLeft + LeftWidth + ColumnGap;

    private int RightW => Math.Max(120, ContentRight - RightX);

    private int DetailClipTop => RightTop + 8;

    private int DetailContentTop => DetailClipTop + 8;

    private int DetailViewHeight => Math.Max(1, RightBottom - 8 - DetailContentTop);

    private int DetailInnerX => RightX + 18;

    private int DetailInnerWidth => Math.Max(80, RightW - 18 * 2 - 14);

    private int MaxDetailScroll => Math.Max(0, _detailHeight - DetailViewHeight);

    private int MaxScroll
    {
        get
        {
            if (_rows.Count == 0)
            {
                return 0;
            }

            var used = 0;
            for (var index = _rows.Count - 1; index >= 0; index--)
            {
                used += _rows[index].Height;
                if (used >= ListBottom - ListTop)
                {
                    return index;
                }
            }

            return 0;
        }
    }

    private Rectangle CloseRect => new(xPositionOnScreen + width - 62, yPositionOnScreen + 10, 40, 40);

    private Rectangle SearchRect => new(ContentLeft, SearchTop, LeftWidth, SearchBoxHeight);

    private Rectangle ListRect => new(ContentLeft - 8, ListTop, LeftWidth + 8, Math.Max(1, ListBottom - ListTop));

    private Rectangle DetailRect => new(RightX, RightTop, RightW, Math.Max(1, RightBottom - RightTop));

    // ------------------------------------------------------------ rows

    private ModRecord? SelectedMod
        => _selected >= 0 && _selected < _rows.Count ? _rows[_selected].Mod : null;

    private string? SelectedGroupKey
        => _selected >= 0 && _selected < _rows.Count ? _rows[_selected].Group?.Key : null;

    private void RebuildRows()
    {
        _rows.Clear();
        var visible = new List<ModRecord>();
        foreach (var mod in _mods)
        {
            if (Matches(mod))
            {
                visible.Add(mod);
            }
        }

        var groups = ModGrouper.Group(visible);
        _depCounts = ModGrouper.DependentCounts(_mods, ModGrouper.Group(_mods));
        foreach (var group in groups)
        {
            if (group.Kind == GroupKind.Single || group.Members.Count < 2)
            {
                _rows.Add(new Row { Mod = group.Members[0] });
                continue;
            }

            _rows.Add(new Row { Group = group });
            foreach (var member in group.Members)
            {
                _rows.Add(new Row { Mod = member, Indented = true });
            }
        }
    }

    private bool Matches(ModRecord mod)
    {
        switch (_filter)
        {
            case ListFilter.Updatable:
                var info = UpdateInfoOf(mod);
                if (info is null || info.State != ModUpdateState.Available)
                {
                    return false;
                }

                break;
            case ListFilter.Issues:
                if (!HasIssue(mod))
                {
                    return false;
                }

                break;
            case ListFilter.Enabled:
                if (!mod.Enabled)
                {
                    return false;
                }

                break;
            case ListFilter.Disabled:
                if (mod.Enabled)
                {
                    return false;
                }

                break;
        }

        if (_searchText.Length == 0)
        {
            return true;
        }

        var query = _searchText;
        return mod.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || mod.UniqueId.Contains(query, StringComparison.OrdinalIgnoreCase)
            || mod.Author.Contains(query, StringComparison.OrdinalIgnoreCase)
            || mod.PackageName.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasIssue(ModRecord mod)
        => mod.NotLoaded
            || mod.Broken
            || mod.Status is not (ModStatus.Normal or ModStatus.Disabled)
            || mod.Problems.Count > 0;

    /// <summary>筛选/搜索/更新状态变化后重建行，并尽量保持原来选中的模组。</summary>
    private void RebuildRowsKeepingSelection()
    {
        var mod = SelectedMod;
        var groupKey = SelectedGroupKey;
        RebuildRows();
        RestoreSelection(mod?.UniqueId, mod?.RelPath, groupKey);
    }

    private void RestoreSelection(string? uniqueId, string? relPath, string? groupKey)
    {
        var index = -1;
        if (!string.IsNullOrEmpty(uniqueId))
        {
            index = _rows.FindIndex(r => r.Mod is not null
                && string.Equals(r.Mod.UniqueId, uniqueId, StringComparison.OrdinalIgnoreCase)
                && (relPath is null || r.Mod.RelPath == relPath));
            if (index < 0)
            {
                index = _rows.FindIndex(r => r.Mod is not null
                    && string.Equals(r.Mod.UniqueId, uniqueId, StringComparison.OrdinalIgnoreCase));
            }
        }

        if (index < 0 && !string.IsNullOrEmpty(groupKey))
        {
            index = _rows.FindIndex(r => r.Group is not null && string.Equals(r.Group.Key, groupKey, StringComparison.Ordinal));
        }

        if (index < 0 && _rows.Count > 0)
        {
            index = 0;
        }

        _selected = index;
        _scroll = Math.Clamp(_scroll, 0, MaxScroll);
        if (_selected >= 0)
        {
            EnsureSelectedVisible();
        }

        RebuildDetail();
    }

    private int RowTop(int row)
    {
        var top = ListTop;
        for (var i = _scroll; i < row && i < _rows.Count; i++)
        {
            top += _rows[i].Height;
        }

        return top;
    }

    private int RowAt(int x, int y)
    {
        if (!ListRect.Contains(x, y))
        {
            return -1;
        }

        var top = ListTop;
        for (var i = _scroll; i < _rows.Count; i++)
        {
            var bottom = top + _rows[i].Height;
            if (y >= top && y < bottom)
            {
                return i;
            }

            top = bottom;
            if (top >= ListBottom)
            {
                break;
            }
        }

        return -1;
    }

    private bool IsToggleHit(int row, int x, int y)
    {
        if (row < 0 || row >= _rows.Count)
        {
            return false;
        }

        var top = RowTop(row);
        var rect = new Rectangle(LeftRight - CheckboxSize - 6, top, CheckboxSize + 12, _rows[row].Height);
        return rect.Contains(x, y);
    }

    private void EnsureSelectedVisible()
    {
        if (_rows.Count == 0)
        {
            return;
        }

        _selected = Math.Clamp(_selected, 0, _rows.Count - 1);
        if (_selected < _scroll)
        {
            _scroll = _selected;
        }

        while (_scroll < _selected && RowTop(_selected) + _rows[_selected].Height > ListBottom)
        {
            _scroll++;
        }

        _scroll = Math.Clamp(_scroll, 0, MaxScroll);
    }

    // ------------------------------------------------------------ update state

    private ModUpdateInfo? UpdateInfoOf(ModRecord mod)
        => _owner.UpdateCache.TryGetValue(ModEntry.UpdateCacheKey(mod), out var info) ? info : null;

    private string? UpdateBadge(ModRecord mod)
    {
        var info = UpdateInfoOf(mod);
        return info is { State: ModUpdateState.Available }
            ? T("update.badge", new { version = info.LatestVersion ?? "?" })
            : null;
    }

    private (string Text, Color Color) DescribeUpdate(ModRecord mod)
    {
        if (mod.NotLoaded || mod.Broken)
        {
            return (T("update.state.notChecked"), Color.Gray);
        }

        var info = UpdateInfoOf(mod);
        if (info is not null)
        {
            return info.State switch
            {
                ModUpdateState.Available => (T("update.state.available", new { version = info.LatestVersion ?? "?" }), Color.ForestGreen),
                ModUpdateState.Latest => (T("update.state.latest"), Game1.textColor),
                ModUpdateState.NoSource => (T("update.state.noSource"), Color.Gray),
                ModUpdateState.Failed => (T("update.state.failed"), Color.DarkRed),
                _ => (T("update.state.notChecked"), Color.Gray),
            };
        }

        if (mod.UpdateKeys.Count == 0)
        {
            return (T("update.state.noSource"), Color.Gray);
        }

        if (!mod.Enabled)
        {
            return (T("update.state.notChecked"), Color.Gray);
        }

        return _owner.IsUpdatePending(mod)
            ? (T("update.state.checking"), Color.Gray)
            : (T("update.state.notChecked"), Color.Gray);
    }

    // ------------------------------------------------------------ detail layout

    private void RebuildDetail()
    {
        _detailItems.Clear();
        _detailMod = null;
        var innerW = DetailInnerWidth;
        var y = 0;

        var selected = _selected >= 0 && _selected < _rows.Count ? _rows[_selected] : null;
        if (selected?.Mod is { } mod)
        {
            _detailMod = mod;
            BuildModDetail(mod, innerW, ref y);
        }
        else if (selected?.Group is { } group)
        {
            AddWrapped(Game1.dialogueFont, group.Label, Game1.textColor, innerW, ref y);
            y += 6;
            AddWrapped(Game1.smallFont, T("group.parts", new { count = group.Members.Count }), Color.Gray, innerW, ref y);
            y += 8;
            AddWrapped(Game1.smallFont, T("detail.empty"), Color.Gray, innerW, ref y);
        }
        else
        {
            y = 24;
            AddWrapped(Game1.smallFont, T("detail.empty"), Color.Gray, innerW, ref y);
        }

        _detailHeight = y;
        _detailScroll = Math.Clamp(_detailScroll, 0, MaxDetailScroll);
    }

    private void BuildModDetail(ModRecord mod, int innerW, ref int y)
    {
        // 图片区（16:9，限制高度，完整显示不裁切）
        var imageH = Math.Clamp(innerW * 9 / 16, 110, 200);
        _detailItems.Add(new DetailItem { Kind = DetailKind.Image, X = 0, Y = y, W = innerW, H = imageH });
        y += imageH + 12;

        // 标题
        AddWrapped(Game1.dialogueFont, string.IsNullOrWhiteSpace(mod.Name) ? mod.FolderName : mod.Name, Game1.textColor, innerW, ref y);
        y += 2;

        // 作者 / 版本 / 类型
        var author = string.IsNullOrWhiteSpace(mod.Author) ? "-" : mod.Author;
        var version = string.IsNullOrWhiteSpace(mod.Version) ? "-" : mod.Version;
        AddWrapped(Game1.smallFont, T("detail.meta", new { author, version, type = TypeText(mod) }), Color.Gray, innerW, ref y);
        AddWrapped(Game1.smallFont, T("detail.uniqueId", new { uid = string.IsNullOrEmpty(mod.UniqueId) ? "-" : mod.UniqueId }), Color.Gray, innerW, ref y);
        AddWrapped(Game1.smallFont, T("detail.path", new { path = string.IsNullOrEmpty(mod.RelPath) ? mod.FolderName : mod.RelPath }), Color.Gray, innerW, ref y);
        y += 8;

        // 按钮行：启停 + 外部链接（放不下自动换行）
        const int btnH = 36;
        const int btnGap = 8;
        var flowX = 0;
        var flowY = y;
        void AddButton(string label, Action onClick)
        {
            if (string.IsNullOrWhiteSpace(label))
            {
                return;
            }

            var w = (int)Game1.smallFont.MeasureString(label).X + 28;
            if (flowX > 0 && flowX + w > innerW)
            {
                flowX = 0;
                flowY += btnH + btnGap;
            }

            _detailItems.Add(new DetailItem { Kind = DetailKind.Button, X = flowX, Y = flowY, W = w, H = btnH, Text = label, OnClick = onClick });
            flowX += w + btnGap;
        }

        AddButton(T(mod.Enabled ? "detail.disable" : "detail.enable"), () => ToggleModRow(mod));

        foreach (var link in SafeLinks(mod))
        {
            if (string.IsNullOrWhiteSpace(link.Label) || string.IsNullOrWhiteSpace(link.Url))
            {
                continue;
            }

            var url = link.Url;
            AddButton(link.Label, () => OpenLink(url));
        }

        y = flowY + btnH + 10;

        // 更新状态行（可更新时带「去更新」按钮，失败时可重试）
        var (stateText, stateColor) = DescribeUpdate(mod);
        var info = UpdateInfoOf(mod);
        string? actionLabel = null;
        Action? action = null;
        if (info is not null)
        {
            if (info.State == ModUpdateState.Available && !string.IsNullOrWhiteSpace(info.Url))
            {
                actionLabel = T("update.get");
                var url = info.Url!;
                action = () => OpenLink(url);
            }
            else if (info.State == ModUpdateState.Failed)
            {
                actionLabel = T("update.retry");
                action = () =>
                {
                    _owner.RetryUpdate(mod);
                    RebuildDetail();
                };
            }
        }

        var actionW = actionLabel is null ? 0 : (int)Game1.smallFont.MeasureString(actionLabel).X + 28;
        var textW = actionW > 0 ? Math.Max(80, innerW - actionW - 10) : innerW;
        var updateRowY = y;
        AddWrapped(Game1.smallFont, T("update.line", new { state = stateText }), stateColor, textW, ref y);
        if (actionLabel is not null && action is not null)
        {
            _detailItems.Add(new DetailItem
            {
                Kind = DetailKind.Button,
                X = Math.Max(0, innerW - actionW),
                Y = updateRowY,
                W = actionW,
                H = 34,
                Text = actionLabel,
                OnClick = action,
            });
            y = Math.Max(y, updateRowY + 34);
        }

        if (info is { State: ModUpdateState.Failed, Error: { Length: > 0 } error })
        {
            AddWrapped(Game1.smallFont, error, Color.Gray, innerW, ref y);
        }

        y += 8;
        AddDivider(innerW, ref y);

        // 简介
        AddHeading(T("detail.description"), innerW, ref y);
        var description = string.IsNullOrWhiteSpace(mod.Description) ? null : mod.Description.Trim();
        if (description is null)
        {
            AddWrapped(Game1.smallFont, T("detail.noDescription"), Color.Gray, innerW, ref y);
        }
        else
        {
            AddWrapped(Game1.smallFont, description, Game1.textColor, innerW, ref y);
        }

        y += 10;

        // 依赖 / 内容包框架
        var hasDependencies = mod.Dependencies.Count > 0 || !string.IsNullOrWhiteSpace(mod.ContentPackFor);
        if (hasDependencies)
        {
            AddHeading(T("detail.dependencies"), innerW, ref y);
            if (!string.IsNullOrWhiteSpace(mod.ContentPackFor))
            {
                AddWrapped(Game1.smallFont, T("detail.contentPackFor", new { uid = mod.ContentPackFor }), Game1.textColor, innerW, ref y);
            }

            foreach (var dependency in mod.Dependencies)
            {
                AddWrapped(Game1.smallFont, "• " + DependencyLine(dependency), Game1.textColor, innerW, ref y);
            }

            if (_depCounts.TryGetValue(mod, out var dependents) && dependents > 0)
            {
                AddWrapped(Game1.smallFont, T("row.requiredBy", new { count = dependents }), Color.Gray, innerW, ref y);
            }

            y += 10;
        }

        // 问题
        var hasProblems = mod.Problems.Count > 0 || mod.ManifestError is not null || mod.NotLoaded;
        if (hasProblems)
        {
            AddHeading(T("detail.problems"), innerW, ref y, Color.DarkRed);
            if (mod.NotLoaded)
            {
                AddWrapped(Game1.smallFont, T("detail.notLoadedHint"), Color.DarkRed, innerW, ref y);
            }

            if (!string.IsNullOrWhiteSpace(mod.ManifestError))
            {
                AddWrapped(Game1.smallFont, mod.ManifestError!.Trim(), Color.DarkRed, innerW, ref y);
            }

            foreach (var problem in mod.Problems)
            {
                // 坏清单的具体原因已经由 ManifestError 显示，不再重复一行
                if (problem.Kind == ProblemKind.BrokenManifest && !string.IsNullOrWhiteSpace(mod.ManifestError))
                {
                    continue;
                }

                AddWrapped(Game1.smallFont, "• " + ProblemText(mod, problem), Color.DarkRed, innerW, ref y);
            }

            y += 6;
        }
    }

    private string DependencyLine(ModDependency dependency)
    {
        var text = string.IsNullOrEmpty(dependency.UniqueId) ? "-" : dependency.UniqueId;
        if (!string.IsNullOrEmpty(dependency.MinimumVersion))
        {
            text += " " + T("detail.depVersion", new { version = dependency.MinimumVersion });
        }

        text += " " + T(dependency.IsRequired ? "detail.depRequired" : "detail.depOptional");
        return text;
    }

    private string TypeText(ModRecord mod)
    {
        if (mod.Broken)
        {
            return T("detail.type.broken");
        }

        return mod.Type switch
        {
            ModType.CSharp => T("detail.type.csharp"),
            ModType.ContentPack => T("detail.type.contentPack"),
            _ => T("detail.type.unknown"),
        };
    }

    private string ProblemText(ModRecord mod, ModProblem problem)
    {
        switch (problem.Kind)
        {
            case ProblemKind.MissingDependency:
            case ProblemKind.DisabledDependency:
            case ProblemKind.MissingEntryDll:
                return T(problem.Kind switch
                {
                    ProblemKind.MissingDependency => "problem.missingDependency",
                    ProblemKind.DisabledDependency => "problem.disabledDependency",
                    _ => "problem.missingEntryDll",
                }, new
                {
                    uid = problem.UniqueId
                        ?? (problem.Kind == ProblemKind.MissingEntryDll ? mod.EntryDll : null)
                        ?? "-",
                });
            case ProblemKind.LowDependencyVersion:
            {
                var dependency = mod.Dependencies.FirstOrDefault(d =>
                    string.Equals(d.UniqueId, problem.UniqueId, StringComparison.OrdinalIgnoreCase));
                return T("problem.lowDependencyVersion", new
                {
                    uid = problem.UniqueId ?? "-",
                    version = dependency?.MinimumVersion ?? "?",
                });
            }
            case ProblemKind.MinimumApiVersion:
                return T("problem.minimumApiVersion", new { version = mod.MinimumApiVersion ?? "?" });
            case ProblemKind.MissingContentPackFramework:
            case ProblemKind.DisabledContentPackFramework:
                return T(problem.Kind == ProblemKind.MissingContentPackFramework
                        ? "problem.missingContentPackFramework"
                        : "problem.disabledContentPackFramework", new
                {
                    uid = problem.UniqueId ?? mod.ContentPackFor ?? "-",
                });
            default:
                // 未知类别：Core 给的是中文说明，直接兜底显示，至少不丢信息
                return problem.Message;
        }
    }

    private void AddWrapped(SpriteFont font, string text, Color color, int width, ref int y)
    {
        var lineHeight = font.LineSpacing + 1;
        var lines = Wrap(font, text, Math.Max(40, width));
        if (lines.Count == 0)
        {
            y += lineHeight;
            return;
        }

        foreach (var line in lines)
        {
            if (line.Length > 0)
            {
                _detailItems.Add(new DetailItem
                {
                    Kind = DetailKind.Text,
                    X = 0,
                    Y = y,
                    W = width,
                    H = lineHeight,
                    Text = line,
                    Font = font,
                    Color = color,
                });
            }

            y += lineHeight;
        }
    }

    private void AddHeading(string text, int width, ref int y, Color? color = null)
    {
        _detailItems.Add(new DetailItem
        {
            Kind = DetailKind.Text,
            X = 0,
            Y = y,
            W = width,
            H = Game1.smallFont.LineSpacing,
            Text = text,
            Font = Game1.smallFont,
            Color = color ?? Game1.textColor,
        });
        y += Game1.smallFont.LineSpacing + 2;
        _detailItems.Add(new DetailItem
        {
            Kind = DetailKind.Line,
            X = 0,
            Y = y,
            W = width,
            H = 1,
            Color = Color.Gray * 0.35f,
        });
        y += 8;
    }

    private void AddDivider(int width, ref int y)
    {
        _detailItems.Add(new DetailItem
        {
            Kind = DetailKind.Line,
            X = 0,
            Y = y,
            W = width,
            H = 1,
            Color = Color.Gray * 0.4f,
        });
        y += 12;
    }

    /// <summary>按宽度自动换行：英文按词断，中文/长串按字符断，显式换行保留。</summary>
    private static List<string> Wrap(SpriteFont font, string text, float maxWidth)
    {
        var result = new List<string>();
        if (string.IsNullOrEmpty(text))
        {
            return result;
        }

        foreach (var paragraph in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            if (paragraph.Length == 0)
            {
                result.Add(string.Empty);
                continue;
            }

            var line = new StringBuilder();
            var lineWidth = 0f;
            var i = 0;
            while (i < paragraph.Length)
            {
                var start = i;
                var isSpace = paragraph[i] == ' ';
                while (i < paragraph.Length && (paragraph[i] == ' ') == isSpace)
                {
                    i++;
                }

                var token = paragraph.Substring(start, i - start);
                var tokenWidth = font.MeasureString(token).X;

                if (lineWidth + tokenWidth <= maxWidth || (isSpace && line.Length == 0))
                {
                    line.Append(token);
                    lineWidth += tokenWidth;
                    continue;
                }

                if (isSpace)
                {
                    result.Add(line.ToString().TrimEnd());
                    line.Clear();
                    lineWidth = 0;
                    continue;
                }

                if (line.Length > 0)
                {
                    result.Add(line.ToString().TrimEnd());
                    line.Clear();
                    lineWidth = 0;
                }

                if (tokenWidth <= maxWidth)
                {
                    line.Append(token);
                    lineWidth = tokenWidth;
                    continue;
                }

                // 一个词比整行还宽：逐字断
                foreach (var ch in token)
                {
                    var charWidth = font.MeasureString(ch.ToString()).X;
                    if (lineWidth + charWidth > maxWidth && line.Length > 0)
                    {
                        result.Add(line.ToString());
                        line.Clear();
                        lineWidth = 0;
                    }

                    line.Append(ch);
                    lineWidth += charWidth;
                }
            }

            result.Add(line.ToString().TrimEnd());
        }

        return result;
    }

    // ------------------------------------------------------------ text helpers

    private string T(string key, object? tokens = null) => _owner.Translate(key, tokens);

    private static string Fit(SpriteFont font, string text, float maxWidth)
    {
        if (string.IsNullOrEmpty(text) || font.MeasureString(text).X <= maxWidth)
        {
            return text;
        }

        const string ellipsis = "...";
        var ellipsisWidth = font.MeasureString(ellipsis).X;
        var builder = new StringBuilder();
        var used = 0f;
        foreach (var ch in text)
        {
            var charWidth = font.MeasureString(ch.ToString()).X;
            if (used + charWidth + ellipsisWidth > maxWidth)
            {
                break;
            }

            builder.Append(ch);
            used += charWidth;
        }

        return builder.Append(ellipsis).ToString();
    }

    /// <summary>从尾部截断（搜索框里显示刚输入的内容）。</summary>
    private static string FitTail(SpriteFont font, string text, float maxWidth)
    {
        if (string.IsNullOrEmpty(text) || font.MeasureString(text).X <= maxWidth)
        {
            return text;
        }

        var builder = new StringBuilder();
        var used = 0f;
        for (var i = text.Length - 1; i >= 0; i--)
        {
            var charWidth = font.MeasureString(text[i].ToString()).X;
            if (used + charWidth > maxWidth)
            {
                break;
            }

            builder.Insert(0, text[i]);
            used += charWidth;
        }

        return builder.ToString();
    }

    private static void DrawText(SpriteBatch b, string text, Vector2 position, Color color)
        => Utility.drawTextWithShadow(b, text, Game1.smallFont, position, color);

    private static void DrawLine(SpriteBatch b, Vector2 start, Vector2 end, Color color, float thickness)
    {
        var edge = end - start;
        b.Draw(
            Game1.staminaRect,
            start,
            null,
            color,
            (float)Math.Atan2(edge.Y, edge.X),
            new Vector2(0f, 0.5f),
            new Vector2(edge.Length(), thickness),
            SpriteEffects.None,
            1f);
    }

    private static void DrawCircle(SpriteBatch b, Vector2 center, float radius, Color color, float thickness)
    {
        const int segments = 12;
        var previous = center + new Vector2(radius, 0f);
        for (var i = 1; i <= segments; i++)
        {
            var angle = MathF.PI * 2f * i / segments;
            var point = center + new Vector2(radius * MathF.Cos(angle), radius * MathF.Sin(angle));
            DrawLine(b, previous, point, color, thickness);
            previous = point;
        }
    }

    private static void DrawBox(SpriteBatch b, Rectangle rect, Color color, bool shadow = false)
        => IClickableMenu.drawTextureBox(
            b,
            Game1.menuTexture,
            new Rectangle(0, 256, 60, 60),
            rect.X,
            rect.Y,
            rect.Width,
            rect.Height,
            color,
            1f,
            shadow,
            -1f);

    // ------------------------------------------------------------ input

    internal bool SearchFocused => _searchFocused;

    /// <summary>Esc：先退出搜索框，再清搜索与筛选，最后才交给 ModEntry 关菜单。</summary>
    internal bool HandleEscape()
    {
        if (_searchFocused)
        {
            _searchFocused = false;
            Game1.playSound("cancel");
            return true;
        }

        if (_searchText.Length > 0 || _filter != ListFilter.All)
        {
            _searchText = string.Empty;
            _filter = ListFilter.All;
            _scroll = 0;
            Game1.playSound("cancel");
            RebuildRowsKeepingSelection();
            return true;
        }

        return false;
    }

    /// <summary>搜索框聚焦时的文本输入（字母 / 数字 / 空格 / 退格）。返回是否已消费这个按键。</summary>
    internal bool HandleSearchKey(SButton key)
    {
        if (!_searchFocused)
        {
            return false;
        }

        if (key is SButton.Back or SButton.Delete)
        {
            if (_searchText.Length > 0)
            {
                _searchText = _searchText[..^1];
                OnSearchChanged();
            }

            return true;
        }

        var ch = CharOf(key);
        if (ch == '\0')
        {
            return false;
        }

        if (_searchText.Length >= 48)
        {
            return true;
        }

        _searchText += ch;
        OnSearchChanged();
        return true;
    }

    private static char CharOf(SButton key)
    {
        var name = key.ToString();
        if (name.Length == 1)
        {
            var c = name[0];
            if (c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                return char.ToLowerInvariant(c);
            }
        }

        if (name.Length == 2 && name[0] == 'D' && char.IsDigit(name[1]))
        {
            return name[1];
        }

        if (name.Length == 7 && name.StartsWith("NumPad", StringComparison.Ordinal) && char.IsDigit(name[6]))
        {
            return name[6];
        }

        if (key == SButton.Space)
        {
            return ' ';
        }

        // 常见符号（名字里偶尔会有）
        if (key == SButton.OemPeriod) return '.';
        if (key == SButton.OemMinus) return '-';
        if (key == SButton.OemPipe) return '\\';
        if (key == SButton.OemOpenBrackets) return '[';
        if (key == SButton.OemCloseBrackets) return ']';
        return '\0';
    }

    internal void LeaveSearch()
    {
        _searchFocused = false;
    }

    private void OnSearchChanged()
    {
        _scroll = 0;
        RebuildRowsKeepingSelection();
    }

    public override void receiveLeftClick(int x, int y, bool playSound = true)
    {
        // 改键等待中：点哪儿都算取消，避免顺手把模组开关了
        if (_awaitingKey)
        {
            CancelKeyCapture();
            return;
        }

        if (CloseRect.Contains(x, y))
        {
            CloseMenu();
            return;
        }

        var hotkey = HotkeyRect();
        if (hotkey.Contains(x, y))
        {
            _searchFocused = false;
            StartKeyCapture();
            return;
        }

        if (SearchRect.Contains(x, y))
        {
            _searchFocused = true;
            return;
        }

        foreach (var (filter, _, rect) in FilterChips())
        {
            if (!rect.Contains(x, y))
            {
                continue;
            }

            _searchFocused = false;
            if (_filter != filter)
            {
                _filter = filter;
                _scroll = 0;
                Game1.playSound("smallSelect");
                RebuildRowsKeepingSelection();
            }

            return;
        }

        _searchFocused = false;

        if (DetailRect.Contains(x, y))
        {
            foreach (var item in _detailItems)
            {
                if (item.Kind != DetailKind.Button || item.OnClick is null)
                {
                    continue;
                }

                var rect = new Rectangle(DetailInnerX + item.X, DetailContentTop + item.Y - _detailScroll, item.W, item.H);
                if (rect.Contains(x, y))
                {
                    Game1.playSound("smallSelect");
                    item.OnClick();
                    return;
                }
            }

            return;
        }

        var row = RowAt(x, y);
        if (row < 0)
        {
            return;
        }

        var toggle = IsToggleHit(row, x, y);
        SelectRow(row);
        if (toggle)
        {
            ActivateRow(row);
        }
    }

    public override void performHoverAction(int x, int y)
    {
        _hoverRow = RowAt(x, y);
    }

    public override void update(GameTime time)
    {
        base.update(time);
        if (_errorFramesLeft > 0)
        {
            _errorFramesLeft--;
        }

        if (_noticeFramesLeft > 0)
        {
            _noticeFramesLeft--;
        }

        _caretFrames++;
        _screenshots.Update();

        // 后台更新检查完成后刷新左右两栏
        var revision = _owner.UpdateRevision;
        if (revision != _lastUpdateRevision)
        {
            _lastUpdateRevision = revision;
            if (_filter == ListFilter.Updatable)
            {
                RebuildRowsKeepingSelection();
            }
            else
            {
                RebuildDetail();
            }
        }

        // 滚轮：鼠标在右栏就滚详情，否则滚列表
        var scrollNow = Game1.input.GetMouseState().ScrollWheelValue;
        if (scrollNow != _lastScrollWheelValue)
        {
            var delta = scrollNow - _lastScrollWheelValue;
            _lastScrollWheelValue = scrollNow;
            if (delta != 0)
            {
                var mx = Game1.getMouseX();
                var my = Game1.getMouseY();
                if (RightX <= mx && mx < RightX + RightW && RightTop <= my && my < RightBottom)
                {
                    if (MaxDetailScroll > 0)
                    {
                        _detailScroll = Math.Clamp(_detailScroll - Math.Sign(delta) * 72, 0, MaxDetailScroll);
                    }
                }
                else if (MaxScroll > 0)
                {
                    _scroll = Math.Clamp(_scroll - Math.Sign(delta) * 2, 0, MaxScroll);
                }
            }
        }
    }

    public override void gameWindowSizeChanged(Rectangle oldBounds, Rectangle newBounds)
    {
        base.gameWindowSizeChanged(oldBounds, newBounds);
        width = CalcWidth();
        height = CalcHeight();
        xPositionOnScreen = (Game1.uiViewport.Width - width) / 2;
        yPositionOnScreen = (Game1.uiViewport.Height - height) / 2;
        _scroll = Math.Clamp(_scroll, 0, MaxScroll);
        _selected = Math.Clamp(_selected, 0, Math.Max(0, _rows.Count - 1));
        RebuildDetail();
    }

    // ------------------------------------------------------------ keys

    internal void MoveSelection(int delta)
    {
        if (_rows.Count == 0)
        {
            return;
        }

        _searchFocused = false;
        var index = _selected < 0
            ? (delta >= 0 ? 0 : _rows.Count - 1)
            : (_selected + delta + _rows.Count) % _rows.Count;
        if (index != _selected)
        {
            _selected = index;
            _detailScroll = 0;
            RebuildDetail();
        }

        EnsureSelectedVisible();
    }

    internal void ToggleSelected()
    {
        if (_rows.Count > 0 && _selected >= 0)
        {
            ActivateRow(_selected);
        }
    }

    private void SelectRow(int row)
    {
        if (row < 0 || row >= _rows.Count)
        {
            return;
        }

        if (_selected != row)
        {
            _selected = row;
            _detailScroll = 0;
            RebuildDetail();
        }
    }

    // ------------------------------------------------------------ 改键

    internal bool AwaitingKey => _awaitingKey;

    private void StartKeyCapture()
    {
        Game1.playSound("smallSelect");
        _searchFocused = false;
        _awaitingKey = true;
        _error = null;
        _errorFramesLeft = 0;
        ShowNotice(_owner.Translate("hotkey.capture"), Color.Wheat);
    }

    private void CancelKeyCapture()
    {
        if (!_awaitingKey)
        {
            return;
        }

        _awaitingKey = false;
        ShowNotice(_owner.Translate("hotkey.cancelled"), Color.Gray);
    }

    /// <summary>改键模式下收到的按键：Esc 取消、Delete 恢复默认、修饰键忽略、其余立即生效。</summary>
    internal void HandleKeyCapture(SButton key)
    {
        if (!_awaitingKey)
        {
            return;
        }

        if (key == SButton.Escape)
        {
            Game1.playSound("bigDeSelect");
            CancelKeyCapture();
            return;
        }

        if (key is SButton.Delete or SButton.Back)
        {
            _awaitingKey = false;
            Game1.playSound("drumkit6");
            ShowNotice(_owner.ResetOpenKey(), Color.DarkOrange);
            return;
        }

        if (!ModEntry.IsUsableOpenKey(key))
        {
            return;
        }

        _awaitingKey = false;
        _owner.SetOpenKey(key);
        Game1.playSound("drumkit6");
        ShowNotice(
            ModEntry.LooksConflictFree(key)
                ? _owner.Translate("hotkey.saved", new { key = key.ToString() })
                : _owner.Translate("hotkey.savedConflict", new { key = key.ToString() }),
            Color.DarkOrange);
    }

    private void ShowNotice(string text, Color color)
    {
        _notice = text;
        _noticeFramesLeft = NoticeFrames;
        _noticeColor = color;
    }

    internal void CloseMenu()
    {
        Game1.playSound("bigDeSelect");
        Game1.activeClickableMenu = _returnToTitle ? new TitleMenu() : null;
    }

    private void ActivateRow(int index)
    {
        if (index < 0 || index >= _rows.Count)
        {
            return;
        }

        var row = _rows[index];
        if (row.IsHeader)
        {
            ToggleGroup(row.Group!);
        }
        else if (row.Mod is not null)
        {
            ToggleModRow(row.Mod);
        }
    }

    private void ToggleModRow(ModRecord mod)
    {
        if (mod.NotLoaded)
        {
            Game1.playSound("cancel");
            _error = _owner.Translate("notice.notLoaded");
            _errorFramesLeft = ErrorFrames;
            return;
        }

        var uniqueId = mod.UniqueId;
        if (!_owner.ToggleMod(mod, out var error, out var notice))
        {
            Game1.playSound("cancel");
            _error = error ?? _owner.Translate("error.operationFailed");
            _errorFramesLeft = ErrorFrames;
            return;
        }

        Game1.playSound("drumkit6");
        _error = null;
        _errorFramesLeft = 0;
        if (!string.IsNullOrEmpty(notice))
        {
            ShowNotice(notice!, Color.DarkOrange);
        }

        RescanAndSelect(null, uniqueId);
    }

    private void ToggleGroup(ModGroup group)
    {
        var groupKey = group.Key;
        var actionable = group.Members.Where(m => !m.NotLoaded).ToList();
        var disabling = group.State == GroupState.All;
        if (actionable.Count == 0)
        {
            Game1.playSound("cancel");
            _error = _owner.Translate("notice.notLoaded");
            _errorFramesLeft = ErrorFrames;
            return;
        }

        var result = _owner.ToggleGroup(group);
        if (!result.Success)
        {
            Game1.playSound("cancel");
            _error = _owner.Translate("group.failed", new { error = result.Error });
            _errorFramesLeft = ErrorFrames;
            return;
        }

        // 多个模组只响一次
        Game1.playSound("drumkit6");
        _error = null;
        _errorFramesLeft = 0;
        if (disabling && _owner.AnyLoadedThisSession(actionable))
        {
            ShowNotice(_owner.Translate("notice.sessionLoaded"), Color.DarkOrange);
        }

        RescanAndSelect(groupKey, null);
    }

    private void RescanAndSelect(string? groupKey, string? uniqueId)
    {
        var rescan = _owner.Rescan();
        if (rescan is null)
        {
            _error = _owner.Translate("error.rescanFailed");
            _errorFramesLeft = ErrorFrames;
            return;
        }

        _mods.Clear();
        _mods.AddRange(rescan.Mods);
        _modsDir = rescan.ModsDir;
        RebuildRows();
        RestoreSelection(uniqueId, null, groupKey);
        _owner.EnsureUpdateCheck(_mods);
        _lastUpdateRevision = _owner.UpdateRevision;
    }

    private void OpenLink(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        if (!ModLinks.OpenUrl(url))
        {
            Game1.playSound("cancel");
            _error = T("error.openUrl");
            _errorFramesLeft = ErrorFrames;
            return;
        }

        Game1.playSound("bigSelect");
    }

    private static IReadOnlyList<ModLink> SafeLinks(ModRecord mod)
    {
        try
        {
            return ModLinks.GetLinks(mod) ?? Array.Empty<ModLink>();
        }
        catch (Exception)
        {
            return Array.Empty<ModLink>();
        }
    }

    // ------------------------------------------------------------ filter chips

    private static string FilterKey(ListFilter filter) => filter switch
    {
        ListFilter.Updatable => "filter.updates",
        ListFilter.Issues => "filter.issues",
        ListFilter.Enabled => "filter.enabled",
        ListFilter.Disabled => "filter.disabled",
        _ => "filter.all",
    };

    private static readonly ListFilter[] FilterOrder =
    {
        ListFilter.All,
        ListFilter.Updatable,
        ListFilter.Issues,
        ListFilter.Enabled,
        ListFilter.Disabled,
    };

    private List<(ListFilter Filter, string Label, Rectangle Rect)> FilterChips()
    {
        var list = new List<(ListFilter, string, Rectangle)>();
        var x = ContentLeft;
        foreach (var filter in FilterOrder)
        {
            var label = T(FilterKey(filter));
            var w = (int)Game1.smallFont.MeasureString(label).X + 20;
            if (x + w > ContentLeft + LeftWidth)
            {
                break;
            }

            list.Add((filter, label, new Rectangle(x, FilterTop, w, FilterRowHeight - 2)));
            x += w + 6;
        }

        return list;
    }

    // ------------------------------------------------------------ drawing

    public override void draw(SpriteBatch b)
    {
        _hoverRow = RowAt(Game1.getMouseX(), Game1.getMouseY());

        IClickableMenu.drawTextureBox(
            b,
            Game1.menuTexture,
            new Rectangle(0, 256, 60, 60),
            xPositionOnScreen,
            yPositionOnScreen,
            width,
            height,
            Color.White,
            1f,
            false,
            -1f);

        DrawTitle(b);
        DrawSearch(b);
        DrawFilters(b);
        DrawDetailPanel(b);

        if (_mods.Count == 0)
        {
            DrawListEmpty(b, _owner.Translate("empty.title"), string.IsNullOrEmpty(_modsDir) ? _owner.Translate("empty.missingDir") : _modsDir);
        }
        else if (_rows.Count == 0)
        {
            DrawListEmpty(b, T("empty.filtered"), T("empty.filteredHint"));
        }
        else
        {
            DrawRows(b);
            DrawScrollBar(b);
        }

        DrawFooter(b);
        DrawCloseButton(b);

        drawMouse(b);
    }

    private void DrawTitle(SpriteBatch b)
    {
        var title = _owner.Translate("menu.title");
        Utility.drawTextWithShadow(b, title, Game1.dialogueFont, new Vector2(ContentLeft, TitleY), Game1.textColor);

        var normal = 0;
        var disabled = 0;
        var problem = 0;
        foreach (var mod in _mods)
        {
            if (mod.NotLoaded)
            {
                problem++;
            }
            else if (mod.Status == ModStatus.Normal)
            {
                normal++;
            }
            else if (mod.Status == ModStatus.Disabled)
            {
                disabled++;
            }
            else
            {
                problem++;
            }
        }

        var summary = _owner.Translate("menu.summary", new { count = _mods.Count, normal, disabled, problem });
        var summarySize = Game1.smallFont.MeasureString(summary);
        var titleSize = Game1.dialogueFont.MeasureString(title);
        var summaryX = CloseRect.X - 14 - summarySize.X;
        var summaryY = yPositionOnScreen + TitleBlockHeight - summarySize.Y - 10;
        if (summaryX > ContentLeft + titleSize.X + 12)
        {
            DrawText(b, summary, new Vector2(summaryX, summaryY), Color.Gray);
        }

        b.Draw(Game1.staminaRect, new Rectangle(ContentLeft, yPositionOnScreen + TitleBlockHeight, ContentRight - ContentLeft, 1), Color.Gray * 0.45f);
    }

    private void DrawSearch(SpriteBatch b)
    {
        var rect = SearchRect;
        DrawBox(b, rect, _searchFocused ? Color.Wheat : Color.White * 0.92f);

        var iconCenter = new Vector2(rect.X + 22, rect.Center.Y - 2);
        DrawCircle(b, iconCenter, 5f, Color.Gray * 0.9f, 2f);
        DrawLine(b, iconCenter + new Vector2(4, 4), iconCenter + new Vector2(8, 8), Color.Gray * 0.9f, 2f);

        var textX = rect.X + 40;
        var textY = rect.Center.Y - Game1.smallFont.LineSpacing / 2f - 2f;
        var maxWidth = rect.Width - 52;

        if (_searchText.Length == 0)
        {
            DrawText(b, Fit(Game1.smallFont, T("search.placeholder"), maxWidth), new Vector2(textX, textY), Color.Gray * 0.85f);
            if (_searchFocused && _caretFrames % 60 < 36)
            {
                b.Draw(Game1.staminaRect, new Rectangle((int)textX, (int)textY + 3, 2, Game1.smallFont.LineSpacing - 4), Game1.textColor);
            }
        }
        else
        {
            var shown = FitTail(Game1.smallFont, _searchText, _searchFocused ? maxWidth - 10 : maxWidth);
            DrawText(b, shown, new Vector2(textX, textY), Game1.textColor);
            if (_searchFocused && _caretFrames % 60 < 36)
            {
                var used = Game1.smallFont.MeasureString(shown).X;
                b.Draw(Game1.staminaRect, new Rectangle((int)(textX + used + 2), (int)textY + 3, 2, Game1.smallFont.LineSpacing - 4), Game1.textColor);
            }
        }
    }

    private void DrawFilters(SpriteBatch b)
    {
        var mouseX = Game1.getMouseX();
        var mouseY = Game1.getMouseY();
        foreach (var (filter, label, rect) in FilterChips())
        {
            var selected = _filter == filter;
            var hovered = rect.Contains(mouseX, mouseY);
            if (selected || hovered)
            {
                b.Draw(Game1.staminaRect, rect, Color.Wheat * (selected ? 0.6f : 0.3f));
            }

            var size = Game1.smallFont.MeasureString(label);
            Utility.drawTextWithShadow(
                b,
                label,
                Game1.smallFont,
                new Vector2(rect.Center.X - size.X / 2f, rect.Center.Y - size.Y / 2f - 1f),
                selected ? Game1.textColor : Color.Gray);

            if (selected)
            {
                b.Draw(Game1.staminaRect, new Rectangle(rect.X + 2, rect.Bottom - 2, rect.Width - 4, 2), Color.ForestGreen);
            }
        }
    }

    private void DrawRows(SpriteBatch b)
    {
        var top = ListTop;
        for (var i = _scroll; i < _rows.Count; i++)
        {
            var row = _rows[i];
            var rowHeight = row.Height;
            if (top + rowHeight > ListBottom)
            {
                break; // 只画完整行
            }

            if (row.IsHeader)
            {
                b.Draw(Game1.staminaRect, new Rectangle(ContentLeft - 6, top + 2, LeftWidth - 4, rowHeight - 4), Color.Wheat * 0.2f);
                b.Draw(Game1.staminaRect, new Rectangle(ContentLeft - 6, top + 2, 2, rowHeight - 4), Color.ForestGreen * 0.5f);
            }

            var hovered = i == _hoverRow;
            var selected = i == _selected;
            if (hovered || selected)
            {
                b.Draw(Game1.staminaRect, new Rectangle(ContentLeft - 6, top + 2, LeftWidth - 4, rowHeight - 4), Color.Wheat * (selected ? 0.45f : 0.25f));
                if (selected)
                {
                    b.Draw(Game1.staminaRect, new Rectangle(ContentLeft - 6, top + 2, 3, rowHeight - 4), Color.ForestGreen);
                }
            }

            if (row.IsHeader)
            {
                DrawGroupRow(b, row.Group!, top);
            }
            else
            {
                DrawModRow(b, row.Mod!, row.Indented, top);
            }

            top += rowHeight;
        }
    }

    private void DrawGroupRow(SpriteBatch b, ModGroup group, int top)
    {
        var rowTextRight = LeftRight - CheckboxSize - 8;

        var parts = _owner.Translate("group.parts", new { count = group.Members.Count });
        var partsWidth = Game1.smallFont.MeasureString(parts).X;
        var partsX = rowTextRight - partsWidth;
        DrawText(b, parts, new Vector2(partsX, top + 10), Color.Gray);

        var labelRight = partsX - 10;
        if (group.State == GroupState.Partial)
        {
            var partial = _owner.Translate("group.partial", new
            {
                enabled = group.EnabledCount,
                total = group.Members.Count,
            });
            var partialWidth = Game1.smallFont.MeasureString(partial).X;
            var partialX = partsX - 10 - partialWidth;
            DrawText(b, partial, new Vector2(partialX, top + 10), Color.Gray);
            labelRight = partialX - 10;
        }

        var label = Fit(Game1.smallFont, group.Label, Math.Max(40, labelRight - (ContentLeft + 8)));
        DrawText(b, label, new Vector2(ContentLeft + 8, top + 10), Game1.textColor);

        var checkboxSource = group.State == GroupState.None ? CheckboxUnchecked : CheckboxChecked;
        b.Draw(
            Game1.mouseCursors,
            new Rectangle(LeftRight - CheckboxSize, top + (HeaderRowHeight - CheckboxSize) / 2, CheckboxSize, CheckboxSize),
            checkboxSource,
            Color.White);
    }

    private void DrawModRow(SpriteBatch b, ModRecord mod, bool indented, int top)
    {
        var rowTextRight = LeftRight - CheckboxSize - 8;
        var nameX = ContentLeft + 42 + (indented ? IndentWidth : 0);

        // 未加载不是「坏了」：名称保持正常色，只有状态列与提示用暗红
        var nameColor = !mod.Enabled
            ? Color.Gray
            : mod.NotLoaded || mod.Status is ModStatus.Normal or ModStatus.Disabled
                ? Game1.textColor
                : Color.DarkRed;

        var (statusText, statusColor) = StatusOf(mod);
        var statusWidth = (int)Game1.smallFont.MeasureString(statusText).X;
        var nameWidth = Math.Max(40, rowTextRight - nameX - 8 - statusWidth);
        DrawText(b, Fit(Game1.smallFont, mod.Name, nameWidth), new Vector2(nameX, top + 8), nameColor);
        DrawText(b, statusText, new Vector2(rowTextRight - statusWidth, top + 8), statusColor);

        var author = string.IsNullOrWhiteSpace(mod.Author) ? "-" : mod.Author;
        var version = string.IsNullOrWhiteSpace(mod.Version) ? null : mod.Version;
        var line2 = version is null ? author : $"{author} · v{version}";

        var badge = UpdateBadge(mod);
        var badgeWidth = badge is null ? 0 : (int)Game1.smallFont.MeasureString(badge).X + 8;
        var line2Width = Math.Max(40, rowTextRight - nameX - 6 - badgeWidth);
        DrawText(b, Fit(Game1.smallFont, line2, line2Width), new Vector2(nameX, top + 32), Color.Gray);
        if (badge is not null)
        {
            DrawText(b, badge, new Vector2(rowTextRight - badgeWidth + 8, top + 32), Color.ForestGreen);
        }

        // 启用：游戏原生复选框精灵，4 倍放大
        b.Draw(
            Game1.mouseCursors,
            new Rectangle(LeftRight - CheckboxSize, top + (MemberRowHeight - CheckboxSize) / 2, CheckboxSize, CheckboxSize),
            mod.Enabled && !mod.NotLoaded ? CheckboxChecked : CheckboxUnchecked,
            Color.White);
    }

    private (string Text, Color Color) StatusOf(ModRecord mod)
    {
        if (mod.NotLoaded)
        {
            return (_owner.Translate("status.notLoaded"), Color.DarkRed);
        }

        return mod.Status switch
        {
            ModStatus.Normal => (_owner.Translate("status.normal"), Game1.textColor),
            ModStatus.Disabled => (_owner.Translate("status.disabled"), Color.Gray),
            _ => (_owner.Translate("status.problem"), Color.DarkRed),
        };
    }

    private void DrawScrollBar(SpriteBatch b)
    {
        if (MaxScroll <= 0)
        {
            return;
        }

        var trackX = ContentLeft + LeftWidth - ScrollBarWidth;
        var trackHeight = Math.Max(1, ListBottom - ListTop);
        b.Draw(Game1.staminaRect, new Rectangle(trackX, ListTop, ScrollBarWidth, trackHeight), Color.Gray * 0.35f);

        // 可完整显示的行数
        var used = 0;
        var visible = 0;
        for (var i = _scroll; i < _rows.Count; i++)
        {
            if (used + _rows[i].Height > ListBottom - ListTop)
            {
                break;
            }

            used += _rows[i].Height;
            visible++;
        }

        visible = Math.Max(1, visible);
        var thumbHeight = Math.Max(24, trackHeight * visible / _rows.Count);
        thumbHeight = Math.Min(trackHeight, thumbHeight);
        var thumbY = ListTop + (trackHeight - thumbHeight) * _scroll / Math.Max(1, MaxScroll);
        b.Draw(Game1.staminaRect, new Rectangle(trackX, thumbY, ScrollBarWidth, thumbHeight), Color.Wheat);
    }

    private void DrawDetailPanel(SpriteBatch b)
    {
        var panel = DetailRect;
        DrawBox(b, panel, Color.White);

        var texture = _detailMod is null ? null : _screenshots.TextureFor(_detailMod);
        var loading = _detailMod is not null && texture is null && _screenshots.IsLoading(_detailMod);

        var clip = new Rectangle(RightX + 8, RightTop + 8, RightW - 16, Math.Max(1, RightBottom - RightTop - 16));
        DrawDetailContent(b, clip, texture, loading);
        DrawDetailScrollBar(b);
    }

    private void DrawDetailContent(SpriteBatch b, Rectangle clip, Texture2D? texture, bool loading)
    {
        // 直接画在主 SpriteBatch 上（和面板边框同一套坐标），手动裁掉滚动窗口外的内容：
        // 文本行 / 分隔线 / 按钮只在完整落在可见区内时画；图片区按上下的可见部分裁剪源码矩形。
        var mouseX = Game1.getMouseX();
        var mouseY = Game1.getMouseY();
        foreach (var item in _detailItems)
        {
            var ax = DetailInnerX + item.X;
            var ay = DetailContentTop + item.Y - _detailScroll;
            var rect = new Rectangle(ax, ay, item.W, item.H);
            if (item.Kind == DetailKind.Image)
            {
                if (rect.Bottom <= clip.Top || rect.Top >= clip.Bottom)
                {
                    continue;
                }

                DrawImageArea(b, rect, texture, loading, clip.Top, clip.Bottom);
                continue;
            }

            if (rect.Top < clip.Top || rect.Bottom > clip.Bottom)
            {
                continue;
            }

            switch (item.Kind)
            {
                case DetailKind.Text:
                    if (item.Font is not null && item.Text.Length > 0)
                    {
                        Utility.drawTextWithShadow(b, item.Text, item.Font, new Vector2(ax, ay), item.Color);
                    }

                    break;
                case DetailKind.Line:
                    b.Draw(
                        Game1.staminaRect,
                        new Rectangle(ax, rect.Y + item.H / 2, Math.Max(1, item.W), Math.Max(1, item.H)),
                        item.Color);
                    break;
                case DetailKind.Button:
                    DrawButton(b, rect, item.Text, clip, mouseX, mouseY);
                    break;
            }
        }
    }

    private static void DrawButton(SpriteBatch b, Rectangle rect, string label, Rectangle clip, int mouseX, int mouseY)
    {
        var hovered = rect.Contains(mouseX, mouseY) && clip.Contains(mouseX, mouseY);
        DrawBox(b, rect, hovered ? Color.Wheat : Color.White);
        var size = Game1.smallFont.MeasureString(label);
        Utility.drawTextWithShadow(
            b,
            label,
            Game1.smallFont,
            new Vector2(rect.Center.X - size.X / 2f, rect.Center.Y - size.Y / 2f - 2f),
            Game1.textColor);
    }

    private void DrawImageArea(SpriteBatch b, Rectangle area, Texture2D? texture, bool loading, int clipTop, int clipBottom)
    {
        var visibleTop = Math.Max(area.Top, clipTop);
        var visibleBottom = Math.Min(area.Bottom, clipBottom);
        if (visibleBottom <= visibleTop)
        {
            return;
        }

        // 内凹的底：比面板底色暗一点（只铺可见部分）
        b.Draw(Game1.staminaRect, new Rectangle(area.X, visibleTop, area.Width, visibleBottom - visibleTop), new Color(40, 30, 20) * 0.18f);
        var border = Color.Black * 0.25f;
        if (area.Top >= clipTop)
        {
            b.Draw(Game1.staminaRect, new Rectangle(area.X, area.Y, area.Width, 1), border);
        }

        if (area.Bottom <= clipBottom)
        {
            b.Draw(Game1.staminaRect, new Rectangle(area.X, area.Bottom - 1, area.Width, 1), border);
        }

        b.Draw(Game1.staminaRect, new Rectangle(area.X, visibleTop, 1, visibleBottom - visibleTop), border);
        b.Draw(Game1.staminaRect, new Rectangle(area.Right - 1, visibleTop, 1, visibleBottom - visibleTop), border);

        if (texture is not null)
        {
            var fit = FitImage(texture.Width, texture.Height, area);
            var dest = Rectangle.Intersect(fit, new Rectangle(area.X, visibleTop, area.Width, visibleBottom - visibleTop));
            if (dest.Width <= 0 || dest.Height <= 0)
            {
                return;
            }

            var src = new Rectangle(
                (int)Math.Floor((dest.X - fit.X) * (float)texture.Width / fit.Width),
                (int)Math.Floor((dest.Y - fit.Y) * (float)texture.Height / fit.Height),
                (int)Math.Ceiling(dest.Width * (float)texture.Width / fit.Width),
                (int)Math.Ceiling(dest.Height * (float)texture.Height / fit.Height));
            src = Rectangle.Intersect(src, new Rectangle(0, 0, texture.Width, texture.Height));
            if (src.Width <= 0 || src.Height <= 0)
            {
                return;
            }

            b.Draw(texture, dest, src, Color.White);
            return;
        }

        // 占位内容只在整块可见时画，避免露出半截图标或文字
        if (area.Top < clipTop || area.Bottom > clipBottom)
        {
            return;
        }

        // 占位：一张画出来的小画框（原版线条风格），不加外部素材
        var iconW = 64;
        var iconH = 44;
        var ix = area.Center.X - iconW / 2;
        var iy = area.Center.Y - iconH / 2 - 14;
        var frame = new Rectangle(ix, iy, iconW, iconH);
        var gray = Color.Gray * 0.85f;
        b.Draw(Game1.staminaRect, new Rectangle(frame.X, frame.Y, frame.Width, 2), gray);
        b.Draw(Game1.staminaRect, new Rectangle(frame.X, frame.Bottom - 2, frame.Width, 2), gray);
        b.Draw(Game1.staminaRect, new Rectangle(frame.X, frame.Y, 2, frame.Height), gray);
        b.Draw(Game1.staminaRect, new Rectangle(frame.Right - 2, frame.Y, 2, frame.Height), gray);
        DrawLine(b, new Vector2(ix + 8, iy + iconH - 8), new Vector2(ix + 24, iy + 16), gray, 2f);
        DrawLine(b, new Vector2(ix + 24, iy + 16), new Vector2(ix + 38, iy + iconH - 8), gray, 2f);
        DrawLine(b, new Vector2(ix + 34, iy + iconH - 14), new Vector2(ix + 46, iy + 22), gray, 2f);
        DrawLine(b, new Vector2(ix + 46, iy + 22), new Vector2(ix + 58, iy + iconH - 8), gray, 2f);
        b.Draw(Game1.staminaRect, new Rectangle(ix + iconW - 20, iy + 8, 8, 8), gray);

        var text = loading ? T("detail.imageLoading") : T("detail.noImage");
        text = Fit(Game1.smallFont, text, area.Width - 24);
        var size = Game1.smallFont.MeasureString(text);
        DrawText(b, text, new Vector2(area.Center.X - size.X / 2f, area.Center.Y + 14), Color.Gray);
    }

    private static Rectangle FitImage(int textureWidth, int textureHeight, Rectangle area)
    {
        if (textureWidth <= 0 || textureHeight <= 0)
        {
            return area;
        }

        if (textureWidth * area.Height > textureHeight * area.Width)
        {
            var w = area.Width;
            var h = Math.Max(1, (int)(w * (float)textureHeight / textureWidth));
            return new Rectangle(area.Center.X - w / 2, area.Center.Y - h / 2, w, h);
        }
        else
        {
            var h = area.Height;
            var w = Math.Max(1, (int)(h * (float)textureWidth / textureHeight));
            return new Rectangle(area.Center.X - w / 2, area.Center.Y - h / 2, w, h);
        }
    }

    private void DrawDetailScrollBar(SpriteBatch b)
    {
        if (MaxDetailScroll <= 0)
        {
            return;
        }

        var trackX = RightX + RightW - 16;
        var trackTop = DetailClipTop;
        var trackHeight = DetailViewHeight;
        b.Draw(Game1.staminaRect, new Rectangle(trackX, trackTop, ScrollBarWidth, trackHeight), Color.Gray * 0.35f);

        var thumbHeight = Math.Max(24, trackHeight * DetailViewHeight / Math.Max(1, _detailHeight));
        thumbHeight = Math.Min(trackHeight, thumbHeight);
        var thumbY = trackTop + (trackHeight - thumbHeight) * _detailScroll / Math.Max(1, MaxDetailScroll);
        b.Draw(Game1.staminaRect, new Rectangle(trackX, thumbY, ScrollBarWidth, thumbHeight), Color.Wheat);
    }

    /// <summary>底部左侧是快捷键入口，接着是按键提示，右侧是改动/失败提示。</summary>
    private void DrawFooter(SpriteBatch b)
    {
        DrawHotkey(b);

        var hotkey = HotkeyRect();
        var hintsX = hotkey.Right + 16;
        var hints = T("footer.hints");
        var hintsWidth = Game1.smallFont.MeasureString(hints).X;
        var showHints = hintsX + hintsWidth <= ContentRight - 80;
        if (showHints)
        {
            DrawText(b, hints, new Vector2(hintsX, FooterY + 4), Color.Gray * 0.85f);
        }

        string? right = null;
        var rightColor = Color.Gray;
        if (_error is not null && _errorFramesLeft > 0)
        {
            right = _error;
            rightColor = Color.DarkRed;
        }
        else if (_awaitingKey)
        {
            right = _owner.Translate("hotkey.capture");
            rightColor = Color.Wheat;
        }
        else if (_notice is not null && _noticeFramesLeft > 0)
        {
            right = _notice;
            rightColor = _noticeColor;
        }
        else if (_owner.PendingRestartCount > 0)
        {
            right = _owner.Translate("footer.pending", new { count = _owner.PendingRestartCount });
            rightColor = Color.DarkOrange;
        }

        if (string.IsNullOrEmpty(right))
        {
            return;
        }

        // 给左边留位置，窄窗口下两边不压字
        var rightStart = showHints ? hintsX + hintsWidth + 24 : hotkey.Right + 24;
        var rightLimit = Math.Max(100, ContentRight - rightStart);
        var rightText = Fit(Game1.smallFont, right!, rightLimit);
        var rightSize = Game1.smallFont.MeasureString(rightText);
        Utility.drawTextWithShadow(
            b,
            rightText,
            Game1.smallFont,
            new Vector2(ContentRight - rightSize.X, FooterY + 4),
            rightColor);
    }

    private Rectangle HotkeyRect()
    {
        var label = _owner.Translate("footer.hotkey", new { key = _owner.OpenKey.ToString() });
        var hint = _owner.Translate("footer.hotkeyHint");
        var size = Game1.smallFont.MeasureString(label);
        var hintSize = Game1.smallFont.MeasureString(hint);
        var width = HotkeyArrowWidth + (int)size.X + 6 + (int)hintSize.X + 12;
        return new Rectangle(ContentLeft - 6, FooterY, width, 32);
    }

    private const int HotkeyArrowWidth = 14;

    private void DrawHotkey(SpriteBatch b)
    {
        var rect = HotkeyRect();
        var hovered = rect.Contains(Game1.getMouseX(), Game1.getMouseY());
        if (hovered || _awaitingKey)
        {
            b.Draw(Game1.staminaRect, rect, (hovered ? Color.Wheat : Color.Wheat * 0.5f) * 0.35f);
        }

        var label = _owner.Translate("footer.hotkey", new { key = _owner.OpenKey.ToString() });
        var hint = _owner.Translate("footer.hotkeyHint");
        var active = hovered || _awaitingKey;
        var color = active ? Game1.textColor : Color.Gray;

        // 小箭头：提示这一行可以点。
        var arrowCenter = new Vector2(rect.X + 6 + HotkeyArrowWidth / 2f, rect.Y + 16);
        var arrowColor = active ? Game1.textColor : Color.Gray * 0.9f;
        DrawLine(b, arrowCenter + new Vector2(-3, -5), arrowCenter + new Vector2(2, 0), arrowColor, 2f);
        DrawLine(b, arrowCenter + new Vector2(2, 0), arrowCenter + new Vector2(-3, 5), arrowColor, 2f);

        Utility.drawTextWithShadow(
            b,
            label,
            Game1.smallFont,
            new Vector2(rect.X + 6 + HotkeyArrowWidth, FooterY + 4),
            color);

        if (!_awaitingKey)
        {
            var labelWidth = Game1.smallFont.MeasureString(label).X;
            Utility.drawTextWithShadow(
                b,
                hint,
                Game1.smallFont,
                new Vector2(rect.X + 6 + HotkeyArrowWidth + labelWidth + 6, FooterY + 4),
                active ? Game1.textColor * 0.85f : Color.Gray * 0.8f);
        }
    }

    private void DrawListEmpty(SpriteBatch b, string primary, string hint)
    {
        var centerX = (ContentLeft + LeftRight) / 2f;
        var centerY = (ListTop + ListBottom) / 2f;

        var primaryText = Fit(Game1.smallFont, primary, Math.Max(80, LeftWidth - 20));
        var primarySize = Game1.smallFont.MeasureString(primaryText);
        DrawText(b, primaryText, new Vector2(centerX - primarySize.X / 2f, centerY - 18), Game1.textColor);

        var hintText = Fit(Game1.smallFont, hint, Math.Max(60, LeftWidth - 20));
        var hintSize = Game1.smallFont.MeasureString(hintText);
        DrawText(b, hintText, new Vector2(centerX - hintSize.X / 2f, centerY + 10), Color.Gray);
    }

    private void DrawCloseButton(SpriteBatch b)
    {
        var rect = CloseRect;
        var hovered = rect.Contains(Game1.getMouseX(), Game1.getMouseY());
        if (hovered)
        {
            b.Draw(Game1.staminaRect, new Rectangle(rect.X, rect.Y, rect.Width, rect.Height), Color.Wheat * 0.5f);
        }

        var color = hovered ? Game1.textColor : Color.Gray;
        var center = new Vector2(rect.Center.X, rect.Center.Y);
        DrawLine(b, center + new Vector2(-8, -8), center + new Vector2(8, 8), color, 2f);
        DrawLine(b, center + new Vector2(-8, 8), center + new Vector2(8, -8), color, 2f);
    }
}
