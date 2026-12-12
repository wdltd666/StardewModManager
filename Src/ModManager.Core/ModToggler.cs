namespace ModManager.Core;

/// <summary>单条启用 / 禁用操作的结果。</summary>
public sealed class ToggleResult
{
    public bool Success { get; init; }

    /// <summary>失败原因（成功时为 null）。</summary>
    public string? Error { get; init; }

    public string ModName { get; init; } = string.Empty;

    public string UniqueId { get; init; } = string.Empty;

    public string? SourcePath { get; init; }

    public string? TargetPath { get; init; }

    /// <summary>模组相对 Mods/ 或 Mods.disabled/ 的路径（`/` 分隔），消息里用它而不是叶子目录名。</summary>
    public string RelPath { get; init; } = string.Empty;

    /// <summary>操作后的状态（成功时有意义）。</summary>
    public bool Enabled { get; init; }

    internal static ToggleResult Ok(ModRecord mod, string source, string target, bool enabled) => new()
    {
        Success = true,
        ModName = mod.Name,
        UniqueId = mod.UniqueId,
        SourcePath = source,
        TargetPath = target,
        RelPath = string.IsNullOrEmpty(mod.RelPath) ? mod.FolderName : mod.RelPath,
        Enabled = enabled,
    };

    internal static ToggleResult Fail(ModRecord mod, string error) => new()
    {
        Success = false,
        Error = error,
        ModName = mod.Name,
        UniqueId = mod.UniqueId,
        Enabled = mod.Enabled,
    };
}

/// <summary>整组启停的结果：成功时 <see cref="Moved"/> 是实际移动顺序（依赖优先/反向）。</summary>
public sealed class BatchToggleResult
{
    public bool Success { get; init; }

    /// <summary>失败原因（含回滚信息），成功时为 null。</summary>
    public string? Error { get; init; }

    /// <summary>失败的那个模组名（成功时为 null）。</summary>
    public string? FailedModName { get; init; }

    /// <summary>已移动的模组（失败时是从回滚后剩下的，通常为空）。</summary>
    public IReadOnlyList<ToggleResult> Moved { get; init; } = Array.Empty<ToggleResult>();

    internal static BatchToggleResult Ok(List<ToggleResult> moved) => new() { Success = true, Moved = moved };

    internal static BatchToggleResult Fail(ToggleResult failed, string? rollbackNote) => new()
    {
        Success = false,
        Error = rollbackNote is null
            ? $"{failed.ModName}: {failed.Error}"
            : $"{failed.ModName}: {failed.Error}（{rollbackNote}）",
        FailedModName = failed.ModName,
    };
}

/// <summary>
/// 在 <c>Mods/</c> ↔ <c>Mods.disabled/</c> 之间移动整个模组目录。
/// 只做单条操作：批量由调用方循环，便于部分成功与逐条回滚。
/// 目录移动不依赖游戏类型，也不读写 Console。
/// </summary>
public static class ModToggler
{
    public static ToggleResult Disable(ModRecord mod) => Move(mod, enable: false);

    public static ToggleResult Enable(ModRecord mod) => Move(mod, enable: true);

    /// <summary>
    /// 整组启用：按依赖顺序（被依赖的先启用）。任何一步失败就回滚已移动的，保持原子性。
    /// </summary>
    public static BatchToggleResult EnableMany(IReadOnlyList<ModRecord> mods) => MoveMany(mods, enable: true);

    /// <summary>
    /// 整组禁用：按依赖顺序的逆向（先禁依赖方，再禁被依赖方）；失败同样回滚。
    /// </summary>
    public static BatchToggleResult DisableMany(IReadOnlyList<ModRecord> mods) => MoveMany(mods, enable: false);

    private static BatchToggleResult MoveMany(IReadOnlyList<ModRecord> mods, bool enable)
    {
        ArgumentNullException.ThrowIfNull(mods);

        var ordered = enable ? ModGrouper.OrderForEnable(mods) : ModGrouper.OrderForDisable(mods);
        var moved = new List<(ModRecord Mod, ToggleResult Result)>();

        foreach (var mod in ordered)
        {
            if (mod.Enabled == enable)
            {
                continue; // 已经是目标状态，跳过（整组操作允许部分启用）
            }

            var result = Move(mod, enable);
            if (!result.Success)
            {
                var rollbackFailures = new List<string>();
                for (var i = moved.Count - 1; i >= 0; i--)
                {
                    var undo = Move(moved[i].Mod, !enable);
                    if (!undo.Success)
                    {
                        rollbackFailures.Add(undo.ModName);
                    }
                }

                string? note = moved.Count == 0
                    ? null
                    : rollbackFailures.Count == 0
                        ? $"已回滚 {moved.Count} 项"
                        : $"已回滚 {moved.Count - rollbackFailures.Count} 项，回滚失败: {string.Join("、", rollbackFailures)}";
                return BatchToggleResult.Fail(result, note);
            }

            moved.Add((mod, result));
        }

        return BatchToggleResult.Ok(moved.Select(m => m.Result).ToList());
    }

    private static ToggleResult Move(ModRecord mod, bool enable)
    {
        ArgumentNullException.ThrowIfNull(mod);

        if (mod.Enabled == enable)
        {
            return ToggleResult.Fail(
                mod,
                enable ? $"{mod.Name} 已经处于启用状态" : $"{mod.Name} 已经处于禁用状态");
        }

        string? source;
        string? target = null;
        try
        {
            var folderPath = Path.GetFullPath(mod.FolderPath);
            var relPath = string.IsNullOrEmpty(mod.RelPath) ? mod.FolderName : mod.RelPath.Replace('/', Path.DirectorySeparatorChar);
            var sourceRoot = string.IsNullOrEmpty(mod.RootDir) ? Path.GetDirectoryName(folderPath) : Path.GetFullPath(mod.RootDir);
            var gameDir = sourceRoot is null ? null : Path.GetDirectoryName(sourceRoot);
            if (sourceRoot is null || gameDir is null)
            {
                return ToggleResult.Fail(mod, $"无法推断游戏目录: {mod.FolderPath}");
            }

            var targetRoot = Path.Combine(gameDir, enable ? ModScanner.ModsDirName : ModScanner.DisabledDirName);
            source = Path.Combine(sourceRoot, relPath);
            target = Path.Combine(targetRoot, relPath);

            if (!Directory.Exists(source))
            {
                return ToggleResult.Fail(mod, $"源目录不存在: {source}");
            }

            if (Directory.Exists(target) || File.Exists(target))
            {
                // 绝不覆盖已有目录
                return ToggleResult.Fail(mod, $"目标已存在，不覆盖: {target}");
            }

            var targetParent = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(targetParent))
            {
                Directory.CreateDirectory(targetParent);
            }

            Directory.Move(source, target);
            PruneEmptyParents(source, sourceRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Windows 上游戏运行时 DLL 被锁是这里最常见的失败
            return ToggleResult.Fail(
                mod,
                $"移动失败: {ex.Message}（请完全退出游戏后再试）");
        }

        mod.Enabled = enable;
        mod.FolderPath = target;
        mod.RootDir = Path.GetDirectoryName(target) is { } parent && parent.Length > 0
            ? FindRootOf(parent, enable)
            : mod.RootDir;
        return ToggleResult.Ok(mod, source, target, enable);
    }

    /// <summary>移动后逐级清掉变空的父目录；不删根目录本身，也不删还有内容的目录。</summary>
    private static void PruneEmptyParents(string source, string sourceRoot)
    {
        try
        {
            var current = Path.GetDirectoryName(source);
            while (!string.IsNullOrEmpty(current)
                   && !string.Equals(current, sourceRoot, StringComparison.OrdinalIgnoreCase)
                   && Directory.Exists(current)
                   && Directory.GetFileSystemEntries(current).Length == 0)
            {
                Directory.Delete(current);
                current = Path.GetDirectoryName(current);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 清理失败不影响启停本身
        }
    }

    /// <summary>从目标目录往上找回所在的根（<c>Mods</c> / <c>Mods.disabled</c>）。</summary>
    private static string FindRootOf(string start, bool enabled)
    {
        var rootName = enabled ? ModScanner.ModsDirName : ModScanner.DisabledDirName;
        var current = start;
        while (!string.IsNullOrEmpty(current))
        {
            if (string.Equals(Path.GetFileName(current), rootName, StringComparison.OrdinalIgnoreCase))
            {
                return current;
            }

            current = Path.GetDirectoryName(current);
        }

        return start;
    }
}
