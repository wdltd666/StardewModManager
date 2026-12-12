namespace ModManager.Core;

/// <summary>
/// 依赖检查：填 <see cref="ModRecord.Problems"/> 并算 <see cref="ModRecord.Status"/>。
/// 判定口径与 Python 版 <c>sdmods.World.problems</c> / <c>World._status</c> 一致，
/// 额外补一个 Python 版没有的 MissingEntryDll（manifest 写了 EntryDll 但文件不在）。
/// 纯计算，不碰磁盘、不碰 Console。
/// </summary>
public static class DependencyChecker
{
    /// <summary>
    /// 对整张模组表做一次检查（会覆盖每个 record 的 Problems / Status）。
    /// </summary>
    /// <param name="mods">通常来自 <see cref="ModScanner.Scan"/>。</param>
    /// <param name="smapiVersion">当前 SMAPI 版本，用于 MinimumApiVersion 判定；null 则跳过该项。</param>
    public static void Check(IReadOnlyList<ModRecord> mods, string? smapiVersion = null)
    {
        ArgumentNullException.ThrowIfNull(mods);

        var index = BuildIndex(mods);
        foreach (var mod in mods)
        {
            CheckMod(mod, index, smapiVersion);
        }
    }

    /// <summary>检查单个模组（仍然需要整张表来解析依赖）。</summary>
    public static void CheckMod(
        ModRecord mod,
        IReadOnlyDictionary<string, ModRecord> index,
        string? smapiVersion = null)
    {
        mod.Problems.Clear();

        if (mod.Broken)
        {
            mod.Problems.Add(new ModProblem
            {
                Kind = ProblemKind.BrokenManifest,
                Message = $"manifest 读取失败: {mod.ManifestError}",
            });
            mod.Status = ModStatus.BrokenManifest;
            return;
        }

        // EntryDll 写了但文件不存在：SMAPI 会加载失败，先在这里点出来
        if (!string.IsNullOrEmpty(mod.EntryDll))
        {
            var dllPath = Path.Combine(mod.FolderPath, mod.EntryDll);
            if (!File.Exists(dllPath))
            {
                mod.Problems.Add(new ModProblem
                {
                    Kind = ProblemKind.MissingEntryDll,
                    Message = $"缺少 EntryDll 文件: {mod.EntryDll}",
                });
            }
        }

        foreach (var dependency in mod.Dependencies)
        {
            if (!dependency.IsRequired)
            {
                continue;
            }

            if (!index.TryGetValue(dependency.UniqueId, out var target))
            {
                mod.Problems.Add(new ModProblem
                {
                    Kind = ProblemKind.MissingDependency,
                    Message = $"缺前置: {dependency.UniqueId}",
                    UniqueId = dependency.UniqueId,
                });
                continue;
            }

            if (!target.Enabled)
            {
                mod.Problems.Add(new ModProblem
                {
                    Kind = ProblemKind.DisabledDependency,
                    Message = $"缺前置: {dependency.UniqueId}（已安装但被禁用，位于 {ModScanner.DisabledDirName}/）",
                    UniqueId = dependency.UniqueId,
                });
                continue;
            }

            var need = dependency.MinimumVersion;
            if (!string.IsNullOrEmpty(need) && VersionHelper.Compare(target.Version, need) < 0)
            {
                mod.Problems.Add(new ModProblem
                {
                    Kind = ProblemKind.LowDependencyVersion,
                    Message = $"版本过低: {dependency.UniqueId} 需要 >= {need}，"
                              + $"装了 {(string.IsNullOrEmpty(target.Version) ? "未知" : target.Version)}",
                    UniqueId = dependency.UniqueId,
                });
            }
        }

        if (!string.IsNullOrEmpty(mod.MinimumApiVersion)
            && !string.IsNullOrEmpty(smapiVersion)
            && VersionHelper.Compare(mod.MinimumApiVersion, smapiVersion) > 0)
        {
            mod.Problems.Add(new ModProblem
            {
                Kind = ProblemKind.MinimumApiVersion,
                Message = $"需要 SMAPI >= {mod.MinimumApiVersion}（当前 {smapiVersion}）",
            });
        }

        if (!string.IsNullOrEmpty(mod.ContentPackFor))
        {
            if (!index.TryGetValue(mod.ContentPackFor, out var framework))
            {
                mod.Problems.Add(new ModProblem
                {
                    Kind = ProblemKind.MissingContentPackFramework,
                    Message = $"框架缺失: {mod.ContentPackFor}",
                    UniqueId = mod.ContentPackFor,
                });
            }
            else if (!framework.Enabled)
            {
                mod.Problems.Add(new ModProblem
                {
                    Kind = ProblemKind.DisabledContentPackFramework,
                    Message = $"框架缺失: {mod.ContentPackFor}（已安装但被禁用）",
                    UniqueId = mod.ContentPackFor,
                });
            }
        }

        mod.Status = EvaluateStatus(mod);
    }

    /// <summary>按 Python 版 _status 的优先级算状态。</summary>
    private static ModStatus EvaluateStatus(ModRecord mod)
    {
        if (!mod.Enabled)
        {
            return ModStatus.Disabled;
        }

        var kinds = mod.Problems.Select(p => p.Kind).ToHashSet();
        if (kinds.Contains(ProblemKind.MissingDependency)
            || kinds.Contains(ProblemKind.DisabledDependency)
            || kinds.Contains(ProblemKind.MissingContentPackFramework)
            || kinds.Contains(ProblemKind.DisabledContentPackFramework))
        {
            return ModStatus.MissingDependency;
        }

        if (kinds.Contains(ProblemKind.LowDependencyVersion) || kinds.Contains(ProblemKind.MinimumApiVersion))
        {
            return ModStatus.LowVersion;
        }

        if (mod.Type == ModType.Unknown)
        {
            return ModStatus.UnknownType;
        }

        return ModStatus.Normal;
    }

    /// <summary>UniqueId → 已安装模组（同名时优先启用中的那份，与 Python 版 index() 一致）。</summary>
    public static IReadOnlyDictionary<string, ModRecord> BuildIndex(IReadOnlyList<ModRecord> mods)
    {
        var index = new Dictionary<string, ModRecord>(StringComparer.Ordinal);
        foreach (var mod in mods)
        {
            if (string.IsNullOrEmpty(mod.UniqueId))
            {
                continue;
            }

            if (!index.TryGetValue(mod.UniqueId, out var current) || (mod.Enabled && !current.Enabled))
            {
                index[mod.UniqueId] = mod;
            }
        }

        return index;
    }

    /// <summary>已启用模组里所有问题的扁平列表（CLI 的 check 子命令用）。</summary>
    public static IReadOnlyList<ModProblem> CollectEnabledProblems(IReadOnlyList<ModRecord> mods)
        => mods.Where(m => m.Enabled).SelectMany(m => m.Problems).ToList();
}
