using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ModManager.Core;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Menus;

namespace ModManager;

/// <summary>
/// 游戏内模组列表：分组 / 滚动 / 悬停 / 逐条与整组启停 / 重启提示。
/// 刻意只用游戏自带贴图与字体（menuTexture + smallFont/dialogueFont），
/// 不画扁平卡片，保持和原版菜单一致的一体感。
/// </summary>
public sealed class ModMenu : IClickableMenu
{
    private const int Pad = 32;
    private const int MemberRowHeight = 58;
    private const int HeaderRowHeight = 44;
    private const int IndentWidth = 24;
    private const int Gap = 12;
    private const int HeaderBlockHeight = 176;
    private const int FooterBlockHeight = 64;

    // 状态列只要文字，不需要胶囊底板
    private const int StatusWidth = 84;

    // Game1.mouseCursors 里原版选项菜单的复选框（9×9，原版按 4 倍画成 36×36）
    private const int CheckboxSize = 36;

    private static readonly Rectangle CheckboxChecked = StardewValley.Menus.OptionsCheckbox.sourceRectChecked;

    private static readonly Rectangle CheckboxUnchecked = StardewValley.Menus.OptionsCheckbox.sourceRectUnchecked;
    private const int VersionWidth = 96;
    private const int ToggleWidth = 36;
    private const int ScrollBarWidth = 6;

    // 60 tick/秒 × 3 秒
    private const int ErrorErrorFrames = 180;
    private const int NoticeFrames = 360; // 6 秒：整句提示给人留出读完的时间

    private readonly ModEntry _owner;
    private readonly bool _returnToTitle;
    private readonly List<ModRecord> _mods;
    private readonly List<Row> _rows = new();
    private Dictionary<ModRecord, int> _depCounts = new(ReferenceEqualityComparer.Instance);
    private string _modsDir;

    private int _selected;
    private int _scroll;
    private int _lastScrollWheelValue;
    private bool _keyboardFocus;
    private int _hoverRow = -1;
    private string? _error;
    private int _errorFramesLeft;
    private string? _notice;
    private int _noticeFramesLeft;
    private Color _noticeColor = Color.Gray;
    private bool _awaitingKey;

    public ModMenu(ModEntry owner, ScanResult? scan, bool returnToTitle)
        : base(CalcX(), CalcY(), CalcWidth(), CalcHeight(), showUpperRightCloseButton: false)
    {
        _owner = owner;
        _returnToTitle = returnToTitle;
        _mods = scan?.Mods ?? new List<ModRecord>();
        _modsDir = scan?.ModsDir ?? string.Empty;

        RebuildRows();
        FitToContent();
        xPositionOnScreen = (Game1.uiViewport.Width - width) / 2;
        yPositionOnScreen = (Game1.uiViewport.Height - height) / 2;
    }

    /// <summary>打开时若替换掉的是标题菜单，关闭时要还原回标题菜单。</summary>
    public bool ReturnToTitle => _returnToTitle;

    /// <summary>一行：组头（44px）或模组行（58px，组员缩进 24px）。</summary>
    private sealed class Row
    {
        public ModGroup? Group { get; init; }

        public ModRecord? Mod { get; init; }

        public bool Indented { get; init; }

        public bool IsHeader => Group is not null;

        public int Height => IsHeader ? HeaderRowHeight : MemberRowHeight;
    }

    private void RebuildRows()
    {
        _rows.Clear();
        var groups = ModGrouper.Group(_mods);
        _depCounts = ModGrouper.DependentCounts(_mods, groups);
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

    private int RowsHeight()
    {
        var total = 0;
        foreach (var row in _rows)
        {
            total += row.Height;
        }

        return total;
    }

    private int MaxListHeight() => Math.Max(3 * MemberRowHeight, Game1.uiViewport.Height - 160 - HeaderBlockHeight);

    private int ListAreaHeight => Math.Min(MaxListHeight(), Math.Max(3 * MemberRowHeight, RowsHeight()));

    private void FitToContent()
    {
        width = CalcWidth();
        height = Math.Min(Game1.uiViewport.Height - 160, HeaderBlockHeight + ListAreaHeight);
    }

    // ------------------------------------------------------------ geometry

    private static int CalcWidth() => Math.Min(1000, Math.Max(520, Game1.uiViewport.Width - 160));

    private static int CalcHeight() => Math.Min(640, Math.Max(360, Game1.uiViewport.Height - 160));

    private static int CalcX() => (Game1.uiViewport.Width - CalcWidth()) / 2;

    private static int CalcY() => (Game1.uiViewport.Height - CalcHeight()) / 2;

    private int TitleY => yPositionOnScreen + 18;

    private int HeaderY => yPositionOnScreen + 76;

    private int ListTop => yPositionOnScreen + 112;

    private int ListBottom => yPositionOnScreen + height - FooterBlockHeight;

    private int ContentLeft => xPositionOnScreen + Pad;

    // 右边留出滚动条与它的间距
    private int ContentRight => xPositionOnScreen + width - Pad - 16;

    private Rectangle CloseRect => new(xPositionOnScreen + width - 64, yPositionOnScreen + 16, 40, 40);

    private Rectangle ListRect => new(ContentLeft - 8, ListTop, ContentRight - ContentLeft + 16, ListBottom - ListTop);

    private int FooterY => yPositionOnScreen + height - 58;

    /// <summary>底部左侧的「快捷键：F9 › 点击改键」按钮，点一下进入改键。</summary>
    private Rectangle HotkeyRect()
    {
        var label = _owner.Translate("footer.hotkey", new { key = _owner.OpenKey.ToString() });
        var hint = _owner.Translate("footer.hotkeyHint");
        var size = Game1.smallFont.MeasureString(label);
        var hintSize = Game1.smallFont.MeasureString(hint);
        var width = HotkeyArrowWidth + (int)size.X + 6 + (int)hintSize.X + 12;
        return new Rectangle(ContentLeft - 6, FooterY + 6, width, 32);
    }

    private const int HotkeyArrowWidth = 14;

    /// <summary>从 <paramref name="scroll"/> 起能完整放进列表区的行数。</summary>
    private int VisibleRowCount(int scroll)
    {
        var used = 0;
        var count = 0;
        for (var i = scroll; i < _rows.Count; i++)
        {
            if (used + _rows[i].Height > ListAreaHeight)
            {
                break;
            }

            used += _rows[i].Height;
            count++;
        }

        return count;
    }

    private int MaxScroll
    {
        get
        {
            if (_rows.Count == 0)
            {
                return 0;
            }

            var used = 0;
            var index = _rows.Count - 1;
            for (; index >= 0; index--)
            {
                used += _rows[index].Height;
                if (used >= ListAreaHeight)
                {
                    return index;
                }
            }

            return 0;
        }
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

    // ------------------------------------------------------------ text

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

    private static void DrawText(SpriteBatch b, string text, Vector2 position, Color color)
    {
        Utility.drawTextWithShadow(b, text, Game1.smallFont, position, color);
    }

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

    // ------------------------------------------------------------ layout helpers

    private void Columns(out int nameWidth, out int versionX, out int versionWidth, out int authorX, out int authorWidth, out int badgeX, out int toggleX)
    {
        var contentWidth = ContentRight - ContentLeft;
        toggleX = ContentRight - ToggleWidth;
        badgeX = toggleX - 24 - StatusWidth;
        versionWidth = VersionWidth;
        nameWidth = Math.Clamp((int)(contentWidth * 0.44f), 140, Math.Max(141, contentWidth - versionWidth - 70 - (4 * Gap)));
        versionX = ContentLeft + nameWidth + Gap;
        authorX = versionX + versionWidth + Gap;
        authorWidth = Math.Max(70, badgeX - Gap - authorX);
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

    // ------------------------------------------------------------ input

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

        if (HotkeyRect().Contains(x, y))
        {
            StartKeyCapture();
            return;
        }

        var row = RowAt(x, y);
        if (row < 0)
        {
            return;
        }

        _keyboardFocus = true;
        _selected = row;
        ActivateRow(row);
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

        // 滚轮：自己比对鼠标状态的累计值（120 = 一格），每格滚 3 行。
        var scrollNow = Game1.input.GetMouseState().ScrollWheelValue;
        if (scrollNow != _lastScrollWheelValue)
        {
            var delta = scrollNow - _lastScrollWheelValue;
            _lastScrollWheelValue = scrollNow;
            if (MaxScroll > 0)
            {
                _scroll = Math.Clamp(_scroll - Math.Sign(delta) * 3, 0, MaxScroll);
            }
        }
    }

    public override void gameWindowSizeChanged(Rectangle oldBounds, Rectangle newBounds)
    {
        base.gameWindowSizeChanged(oldBounds, newBounds);
        FitToContent();
        xPositionOnScreen = (Game1.uiViewport.Width - width) / 2;
        yPositionOnScreen = (Game1.uiViewport.Height - height) / 2;
        _scroll = Math.Clamp(_scroll, 0, MaxScroll);
        _selected = Math.Clamp(_selected, 0, Math.Max(0, _rows.Count - 1));
    }

    // ------------------------------------------------------------ keys (由 ModEntry 的 Input.ButtonPressed 转发)

    internal void MoveSelection(int delta)
    {
        if (_rows.Count == 0)
        {
            return;
        }

        _keyboardFocus = true;
        _selected = (_selected + delta + _rows.Count) % _rows.Count;
        EnsureSelectedVisible();
    }

    internal void ToggleSelected()
    {
        if (_rows.Count > 0)
        {
            ActivateRow(_selected);
        }
    }

    // ------------------------------------------------------------ 改键

    internal bool AwaitingKey => _awaitingKey;

    private void StartKeyCapture()
    {
        Game1.playSound("smallSelect");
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
            _errorFramesLeft = ErrorErrorFrames;
            return;
        }

        var uniqueId = mod.UniqueId;
        if (!_owner.ToggleMod(mod, out var error, out var notice))
        {
            Game1.playSound("cancel");
            _error = error ?? _owner.Translate("error.operationFailed");
            _errorFramesLeft = ErrorErrorFrames;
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
            _errorFramesLeft = ErrorErrorFrames;
            return;
        }

        var result = _owner.ToggleGroup(group);
        if (!result.Success)
        {
            Game1.playSound("cancel");
            _error = _owner.Translate("group.failed", new { error = result.Error });
            _errorFramesLeft = ErrorErrorFrames;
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
            _errorFramesLeft = ErrorErrorFrames;
            return;
        }

        _mods.Clear();
        _mods.AddRange(rescan.Mods);
        _modsDir = rescan.ModsDir;
        RebuildRows();
        FitToContent();

        var index = -1;
        if (uniqueId is not null)
        {
            index = _rows.FindIndex(r => r.Mod is not null && string.Equals(r.Mod.UniqueId, uniqueId, StringComparison.OrdinalIgnoreCase));
        }
        else if (groupKey is not null)
        {
            index = _rows.FindIndex(r => r.Group is not null && string.Equals(r.Group.Key, groupKey, StringComparison.Ordinal));
        }

        _selected = index >= 0 ? index : Math.Min(_selected, Math.Max(0, _rows.Count - 1));
        _scroll = Math.Clamp(_scroll, 0, MaxScroll);
        EnsureSelectedVisible();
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
        DrawHeader(b);

        if (_mods.Count == 0)
        {
            DrawEmpty(b);
        }
        else
        {
            DrawRows(b);
            DrawScrollBar(b);
            b.Draw(
                Game1.staminaRect,
                new Rectangle(ContentLeft, ListBottom + 2, ContentRight - ContentLeft, 1),
                Color.Black * 0.15f);
        }

        DrawFooter(b);
        DrawCloseButton(b);

        drawMouse(b);
    }

    private void DrawTitle(SpriteBatch b)
    {
        var title = _owner.Translate("menu.title");
        var titleSize = Game1.dialogueFont.MeasureString(title);
        Utility.drawTextWithShadow(b, title, Game1.dialogueFont, new Vector2(ContentLeft, TitleY), Game1.textColor);

        var normal = 0;
        var disabled = 0;
        var problem = 0;
        foreach (var mod in _mods)
        {
            // 摘要必须和行上的状态同口径：NotLoaded 是独立标志，manifest 好的重名副本也在这里进「有问题」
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
        var summaryY = TitleY + titleSize.Y - summarySize.Y - 8;
        DrawText(b, summary, new Vector2(ContentRight - 40 - summarySize.X, summaryY), Color.Gray);
    }

    private void DrawHeader(SpriteBatch b)
    {
        Columns(out _, out var versionX, out var versionWidth, out var authorX, out _, out var badgeX, out var toggleX);

        var headerY = HeaderY;
        DrawText(b, _owner.Translate("column.name"), new Vector2(ContentLeft, headerY), Color.Gray);
        DrawText(b, Fit(Game1.smallFont, _owner.Translate("column.version"), versionWidth), new Vector2(versionX, headerY), Color.Gray);
        DrawText(b, _owner.Translate("column.author"), new Vector2(authorX, headerY), Color.Gray);
        DrawText(b, _owner.Translate("column.status"), new Vector2(badgeX, headerY), Color.Gray);
        var toggleHeaderText = _owner.Translate("column.enabled");
        var toggleHeader = Game1.smallFont.MeasureString(toggleHeaderText);
        DrawText(b, toggleHeaderText, new Vector2(toggleX + CheckboxSize - toggleHeader.X, headerY), Color.Gray);

        b.Draw(Game1.staminaRect, new Rectangle(ContentLeft, headerY + 26, ContentRight - ContentLeft, 1), Color.Gray * 0.5f);
    }

    private void DrawRows(SpriteBatch b)
    {
        Columns(out var nameWidth, out var versionX, out var versionWidth, out var authorX, out var authorWidth, out var badgeX, out var toggleX);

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
                // 组头常驻淡底色 + 左侧更淡的竖线，和成员行区分开
                b.Draw(Game1.staminaRect, new Rectangle(ContentLeft - 8, top, ContentRight - ContentLeft + 16, rowHeight), Color.Wheat * 0.2f);
                b.Draw(Game1.staminaRect, new Rectangle(ContentLeft - 8, top, 2, rowHeight), Color.ForestGreen * 0.5f);
            }

            var hovered = i == _hoverRow;
            var selected = _keyboardFocus && i == _selected;
            if (hovered || selected)
            {
                b.Draw(Game1.staminaRect, new Rectangle(ContentLeft - 8, top, ContentRight - ContentLeft + 16, rowHeight), Color.Wheat * 0.4f);
                // 先铺底色再画竖线，否则会被行底色盖住
                b.Draw(Game1.staminaRect, new Rectangle(ContentLeft - 8, top, 3, rowHeight), Color.ForestGreen);
            }

            if (row.IsHeader)
            {
                DrawGroupRow(b, row.Group!, top, toggleX);
            }
            else
            {
                DrawModRow(b, row.Mod!, row.Indented, top, nameWidth, versionX, versionWidth, authorX, authorWidth, badgeX, toggleX);
            }

            top += rowHeight;
        }
    }

    private void DrawGroupRow(SpriteBatch b, ModGroup group, int top, int toggleX)
    {
        var indent = 4;
        DrawText(b, Fit(Game1.smallFont, group.Label, ContentRight - ContentLeft - 260), new Vector2(ContentLeft + indent, top + 6), Game1.textColor);

        var parts = _owner.Translate("group.parts", new { count = group.Members.Count });
        var partsWidth = Game1.smallFont.MeasureString(parts).X;
        var partsX = toggleX - 8 - partsWidth;
        DrawText(b, parts, new Vector2(partsX, top + 6), Color.Gray);

        if (group.State == GroupState.Partial)
        {
            var partial = _owner.Translate("group.partial", new
            {
                enabled = group.EnabledCount,
                total = group.Members.Count,
            });
            var partialWidth = Game1.smallFont.MeasureString(partial).X;
            DrawText(b, partial, new Vector2(partsX - 12 - partialWidth, top + 6), Color.Gray);
        }

        // 三态用原版勾选 + 文字表达，不新造图形
        var checkboxSource = group.State == GroupState.None ? CheckboxUnchecked : CheckboxChecked;
        b.Draw(
            Game1.mouseCursors,
            new Rectangle(toggleX, top + (HeaderRowHeight - CheckboxSize) / 2, CheckboxSize, CheckboxSize),
            checkboxSource,
            Color.White);
    }

    private void DrawModRow(
        SpriteBatch b,
        ModRecord mod,
        bool indented,
        int top,
        int nameWidth,
        int versionX,
        int versionWidth,
        int authorX,
        int authorWidth,
        int badgeX,
        int toggleX)
    {
        var nameX = ContentLeft + (indented ? IndentWidth : 0);
        // 未加载不是「坏了」：名称保持正常色，只有状态列与提示用暗红，避免看起来像可点开的链接
        var nameColor = !mod.Enabled
            ? Color.Gray
            : mod.NotLoaded || mod.Status is ModStatus.Normal or ModStatus.Disabled
                ? Game1.textColor
                : Color.DarkRed;

        DrawText(b, Fit(Game1.smallFont, mod.Name, nameWidth - 8 - (nameX - ContentLeft)), new Vector2(nameX + 4, top + 8), nameColor);

        // 次行：UniqueID；组内成员由组头表明来源，不再重复包名
        var uid = string.IsNullOrEmpty(mod.UniqueId) ? "-" : mod.UniqueId;
        var uidText = !indented && !string.IsNullOrEmpty(mod.PackageName) && mod.PackageName != mod.Name
            ? $"[{mod.PackageName}] · {uid}"
            : uid;

        // 被依赖提示接在 UniqueID 后面，同一条基线、不改行高
        // 第二行只放 UID + 被依赖提示，右侧到作者列前的区域都是空的，可以放心用到作者列起点
        Columns(out _, out _, out _, out var authorColX, out _, out _, out _);
        var maxUidWidth = authorColX - (nameX - ContentLeft) - 8;
        var dependents = _depCounts.TryGetValue(mod, out var count) ? count : 0;
        var suffixParts = new List<string>();
        if (dependents > 0)
        {
            suffixParts.Add(_owner.Translate("row.requiredBy", new { count = dependents }));
        }

        if (mod.RelPath.Contains('/'))
        {
            suffixParts.Add(_owner.Translate("row.modPath", new { path = mod.RelPath }));
        }

        if (mod.NotLoaded)
        {
            suffixParts.Add(_owner.Translate("row.seeLog"));
        }

        var suffix = string.Concat(suffixParts);
        if (suffix.Length == 0)
        {
            DrawText(b, Fit(Game1.smallFont, uidText, maxUidWidth), new Vector2(nameX + 18, top + 32), Color.Gray);
        }
        else
        {
            // 优先保证 UniqueID 完整，被依赖提示占用剩余宽度（真放不下就整段省略，不挤坏 UID）
            var uidFitted = Fit(Game1.smallFont, uidText, maxUidWidth);
            var uidSize = Game1.smallFont.MeasureString(uidFitted);
            DrawText(b, uidFitted, new Vector2(nameX + 18, top + 32), Color.Gray);
            var suffixSpace = maxUidWidth - uidSize.X - 4;
            if (suffixSpace > 24)
            {
                DrawText(b, Fit(Game1.smallFont, suffix, suffixSpace), new Vector2(nameX + 18 + uidSize.X, top + 32), Game1.textColor * 0.6f);
            }
        }

        var singleLineY = top + 15;
        DrawText(b, Fit(Game1.smallFont, string.IsNullOrEmpty(mod.Version) ? "-" : mod.Version, versionWidth), new Vector2(versionX, singleLineY), Color.Gray);
        DrawText(b, Fit(Game1.smallFont, string.IsNullOrEmpty(mod.Author) ? "-" : mod.Author, authorWidth), new Vector2(authorX, singleLineY), Color.Gray);

        // 状态：纯文字 + 颜色（原版表达），不画彩色胶囊
        var (statusText, statusColor) = mod.NotLoaded
            ? (_owner.Translate("status.notLoaded"), Color.DarkRed)
            : mod.Status switch
            {
                ModStatus.Normal => (_owner.Translate("status.normal"), Game1.textColor),
                ModStatus.Disabled => (_owner.Translate("status.disabled"), Color.Gray),
                _ => (_owner.Translate("status.problem"), Color.DarkRed),
            };
        DrawText(b, statusText, new Vector2(badgeX, singleLineY), statusColor);

        // 启用：游戏原生复选框精灵，4 倍放大
        b.Draw(
            Game1.mouseCursors,
            new Rectangle(toggleX, top + (MemberRowHeight - CheckboxSize) / 2, CheckboxSize, CheckboxSize),
            mod.Enabled && !mod.NotLoaded ? CheckboxChecked : CheckboxUnchecked,
            Color.White);
    }

    private void DrawScrollBar(SpriteBatch b)
    {
        if (MaxScroll <= 0)
        {
            return;
        }

        var trackX = xPositionOnScreen + width - Pad - ScrollBarWidth;
        var trackHeight = ListBottom - ListTop;
        b.Draw(Game1.staminaRect, new Rectangle(trackX, ListTop, ScrollBarWidth, trackHeight), Color.Gray * 0.35f);

        var visible = Math.Max(1, VisibleRowCount(_scroll));
        var thumbHeight = Math.Max(24, trackHeight * visible / _rows.Count);
        var thumbY = ListTop + (trackHeight - thumbHeight) * _scroll / MaxScroll;
        b.Draw(Game1.staminaRect, new Rectangle(trackX, thumbY, ScrollBarWidth, thumbHeight), Color.Wheat);
    }

    /// <summary>底部左侧是快捷键入口，右侧是改动/失败提示；操作说明见 README。</summary>
    private void DrawFooter(SpriteBatch b)
    {
        DrawHotkey(b);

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

        // 给左边的快捷键入口留位置，窄窗口下两边不压字
        var rightLimit = Math.Max(120, ContentRight - HotkeyRect().Right - 24);
        var rightText = Fit(Game1.smallFont, right!, rightLimit);
        var rightSize = Game1.smallFont.MeasureString(rightText);
        Utility.drawTextWithShadow(
            b,
            rightText,
            Game1.smallFont,
            new Vector2(ContentRight - rightSize.X, FooterY + 12),
            rightColor);
    }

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
        var arrowCenter = new Vector2(rect.X + 6 + HotkeyArrowWidth / 2f, FooterY + 22);
        var arrowColor = active ? Game1.textColor : Color.Gray * 0.9f;
        DrawLine(b, arrowCenter + new Vector2(-3, -5), arrowCenter + new Vector2(2, 0), arrowColor, 2f);
        DrawLine(b, arrowCenter + new Vector2(2, 0), arrowCenter + new Vector2(-3, 5), arrowColor, 2f);

        Utility.drawTextWithShadow(
            b,
            label,
            Game1.smallFont,
            new Vector2(rect.X + 6 + HotkeyArrowWidth, FooterY + 12),
            color);

        if (!_awaitingKey)
        {
            var labelWidth = Game1.smallFont.MeasureString(label).X;
            Utility.drawTextWithShadow(
                b,
                hint,
                Game1.smallFont,
                new Vector2(rect.X + 6 + HotkeyArrowWidth + labelWidth + 6, FooterY + 12),
                active ? Game1.textColor * 0.85f : Color.Gray * 0.8f);
        }
    }

    private void DrawEmpty(SpriteBatch b)
    {
        var centerX = (ContentLeft + ContentRight) / 2f;
        var centerY = (ListTop + ListBottom) / 2f;

        var primary = _owner.Translate("empty.title");
        primary = Fit(Game1.smallFont, primary, (ContentRight - ContentLeft) * 0.9f);
        var primarySize = Game1.smallFont.MeasureString(primary);
        DrawText(b, primary, new Vector2(centerX - primarySize.X / 2f, centerY - 18), Game1.textColor);

        var hint = Fit(Game1.smallFont, string.IsNullOrEmpty(_modsDir) ? _owner.Translate("empty.missingDir") : _modsDir, (ContentRight - ContentLeft) * 0.8f);
        var hintSize = Game1.smallFont.MeasureString(hint);
        DrawText(b, hint, new Vector2(centerX - hintSize.X / 2f, centerY + 10), Color.Gray);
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
