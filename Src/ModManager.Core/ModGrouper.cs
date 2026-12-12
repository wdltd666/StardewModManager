using System;
using System.Collections.Generic;
using System.Linq;

namespace ModManager.Core;

/// <summary>分组来源，口径与 Python 版 group_mods() 一致。</summary>
public enum GroupKind
{
    /// <summary>有共同安装来源记录（.sdmods-meta.json 的 package_key 相同）。</summary>
    Package,

    /// <summary>同一 UniqueID 家族，且有依赖边 / 共享 UpdateKeys 这类结构证据。</summary>
    Family,

    /// <summary>单体模组，不归组。</summary>
    Single,
}

/// <summary>组内启用状态：全开 / 全关 / 部分。</summary>
public enum GroupState
{
    All,
    None,
    Partial,
}

/// <summary>一个显示层分组。不合并目录，只决定列表怎么排版。</summary>
public sealed class ModGroup
{
    public string Key { get; init; } = string.Empty;

    public GroupKind Kind { get; init; }

    /// <summary>组名：优先 package_name，其次 UniqueID 家族前缀，最后模组名。</summary>
    public string Label { get; init; } = string.Empty;

    /// <summary>组内成员，按 (名称, 目录名) 排序；单体组长度为 1。</summary>
    public List<ModRecord> Members { get; init; } = new();

    public GroupState State { get; init; }

    public int EnabledCount => Members.Count(m => m.Enabled);
}

/// <summary>
/// 把平铺的模组列表聚合成分组，规则移植自 <c>../sdmods.py</c> 的 group_mods()：
/// 1) package_key 相同 → 组；
/// 2) 同 UniqueID 父前缀 + 同作者 + 至少一条结构证据 → 组；
/// 3) 其余单体；
/// 4) 被组外模组依赖 / 当框架用的成员拆出来强制单独成组（公共前置）。
/// 输出顺序：组按 label 排序，组内按名字排序。
/// </summary>
public static class ModGrouper
{
    public static List<ModGroup> Group(IEnumerable<ModRecord> mods)
    {
        var all = (mods ?? Enumerable.Empty<ModRecord>()).ToList();
        var (dependents, cpTargets) = BuildUsageIndex(all);

        var candidates = new List<(string Key, GroupKind Kind, string Label, List<ModRecord> Members)>();

        // 1) 安装来源相同：只认 .sdmods-meta.json 里的 package_key，不从目录名推断。
        //    整组启停会一次改动多个模组，猜错来源会连带启停无关模组，所以两边都不猜。
        var consumed = new HashSet<ModRecord>(ReferenceEqualityComparer.Instance);
        foreach (var bucket in all
                     .Where(m => !string.IsNullOrWhiteSpace(m.PackageKey))
                     .GroupBy(m => m.PackageKey.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            var members = bucket.ToList();
            foreach (var member in members)
            {
                consumed.Add(member);
            }

            var packageName = members
                .Select(m => m.PackageName)
                .FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
            var label = !string.IsNullOrWhiteSpace(packageName)
                ? packageName!
                : !string.IsNullOrWhiteSpace(members[0].Name) ? members[0].Name : bucket.Key;
            candidates.Add((bucket.Key, GroupKind.Package, label, members));
        }

        // 2) UniqueID 家族
        var rest = all.Where(m => !consumed.Contains(m)).ToList();
        var familyConsumed = new HashSet<ModRecord>(ReferenceEqualityComparer.Instance);
        foreach (var bucket in rest
                     .Where(m => !string.IsNullOrEmpty(UidFamily(m.UniqueId)))
                     .GroupBy(m => (Family: UidFamily(m.UniqueId).ToLowerInvariant(), Author: (m.Author ?? string.Empty).Trim().ToLowerInvariant())))
        {
            var members = bucket.ToList();
            if (members.Count < 2 || !HasStrongEvidence(members))
            {
                continue;
            }

            foreach (var member in members)
            {
                familyConsumed.Add(member);
            }

            candidates.Add(($"family:{UidFamily(members[0].UniqueId)}", GroupKind.Family,
                UidFamily(members[0].UniqueId), members));
        }

        // 3) 剩下的单体
        foreach (var mod in rest.Where(m => !familyConsumed.Contains(m)))
        {
            candidates.Add(($"mod:{mod.UniqueId ?? mod.FolderName}", GroupKind.Single, LabelOf(mod), new List<ModRecord> { mod }));
        }

        // 4) 公共前置拆出
        var groups = new List<ModGroup>();
        foreach (var (key, kind, label, members) in candidates)
        {
            var groupIds = new HashSet<ModRecord>(members, ReferenceEqualityComparer.Instance);
            if (members.Count == 1)
            {
                groups.Add(MakeGroup(key, kind, label, members));
                continue;
            }

            var kept = new List<ModRecord>();
            foreach (var mod in members)
            {
                if (OutsideUsage(mod, groupIds, dependents, cpTargets) > 0)
                {
                    groups.Add(MakeGroup($"mod:{mod.UniqueId ?? mod.FolderName}", GroupKind.Single, LabelOf(mod),
                        new List<ModRecord> { mod }));
                }
                else
                {
                    kept.Add(mod);
                }
            }

            if (kept.Count >= 2)
            {
                groups.Add(MakeGroup(key, kind, label, kept));
            }
            else if (kept.Count == 1)
            {
                groups.Add(MakeGroup($"mod:{kept[0].UniqueId ?? kept[0].FolderName}", GroupKind.Single, LabelOf(kept[0]),
                    new List<ModRecord> { kept[0] }));
            }
        }

        groups.Sort((a, b) =>
        {
            var byLabel = string.Compare(a.Label, b.Label, StringComparison.OrdinalIgnoreCase);
            return byLabel != 0 ? byLabel : string.Compare(a.Key, b.Key, StringComparison.OrdinalIgnoreCase);
        });
        return groups;
    }

    /// <summary>
    /// 每个模组被多少个「已安装模组」依赖（Dependencies / ContentPackFor 指向它，含被禁用的，不含自己）。
    /// 用来在列表里提示公共前置，口径与桌面版一致。
    /// </summary>
    public static Dictionary<ModRecord, int> DependentCounts(IEnumerable<ModRecord> mods, IEnumerable<ModGroup>? groups = null)
    {
        var all = (mods ?? Enumerable.Empty<ModRecord>()).ToList();
        var sameGroup = new Dictionary<ModRecord, HashSet<ModRecord>>(ReferenceEqualityComparer.Instance);
        foreach (var group in groups ?? Enumerable.Empty<ModGroup>())
        {
            var members = new HashSet<ModRecord>(group.Members, ReferenceEqualityComparer.Instance);
            foreach (var member in members)
            {
                sameGroup[member] = members;
            }
        }

        var (dependents, cpTargets) = BuildUsageIndex(all);
        var counts = new Dictionary<ModRecord, int>(ReferenceEqualityComparer.Instance);
        foreach (var mod in all)
        {
            var uid = (mod.UniqueId ?? string.Empty).Trim().ToLowerInvariant();
            var users = new HashSet<ModRecord>(ReferenceEqualityComparer.Instance);
            if (uid.Length > 0)
            {
                if (dependents.TryGetValue(uid, out var direct))
                {
                    users.UnionWith(direct);
                }

                if (cpTargets.TryGetValue(uid, out var frameworks))
                {
                    users.UnionWith(frameworks);
                }
            }

            users.Remove(mod);
            if (sameGroup.TryGetValue(mod, out var members))
            {
                // 与桌面版一致：同组内部互相依赖不提示（组头已经是整组开关），只提示组外使用者
                users.ExceptWith(members);
            }

            counts[mod] = users.Count;
        }

        return counts;
    }

    /// <summary>启用顺序：被依赖的在前（依赖边 + ContentPackFor），组内封闭，环用名字兜底。</summary>
    public static List<ModRecord> OrderForEnable(IReadOnlyList<ModRecord> members)
    {
        var set = new HashSet<ModRecord>(members, ReferenceEqualityComparer.Instance);
        var byUid = members
            .Where(m => !string.IsNullOrWhiteSpace(m.UniqueId))
            .GroupBy(m => m.UniqueId.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var state = new Dictionary<ModRecord, bool>(ReferenceEqualityComparer.Instance);
        var ordered = new List<ModRecord>();

        void Visit(ModRecord mod)
        {
            if (!state.TryAdd(mod, true))
            {
                return; // 已访问，或正在访问（成环）时直接跳过
            }

            foreach (var dependency in DependenciesOf(mod, byUid, set))
            {
                Visit(dependency);
            }

            ordered.Add(mod);
        }

        foreach (var mod in members.OrderBy(LabelOf, StringComparer.OrdinalIgnoreCase))
        {
            Visit(mod);
        }

        return ordered;
    }

    /// <summary>禁用顺序 = 启用顺序反过来：先动依赖方，再动被依赖方。</summary>
    public static List<ModRecord> OrderForDisable(IReadOnlyList<ModRecord> members)
    {
        var ordered = OrderForEnable(members);
        ordered.Reverse();
        return ordered;
    }

    private static IEnumerable<ModRecord> DependenciesOf(
        ModRecord mod,
        IReadOnlyDictionary<string, ModRecord> byUid,
        HashSet<ModRecord> set)
    {
        foreach (var dependency in mod.Dependencies)
        {
            var uid = (dependency.UniqueId ?? string.Empty).Trim();
            if (uid.Length > 0
                && byUid.TryGetValue(uid, out var target)
                && !ReferenceEquals(target, mod)
                && set.Contains(target))
            {
                yield return target;
            }
        }

        var framework = (mod.ContentPackFor ?? string.Empty).Trim();
        if (framework.Length > 0
            && byUid.TryGetValue(framework, out var frameworkMod)
            && !ReferenceEquals(frameworkMod, mod)
            && set.Contains(frameworkMod))
        {
            yield return frameworkMod;
        }
    }

    private static (Dictionary<string, HashSet<ModRecord>> Dependents, Dictionary<string, HashSet<ModRecord>> CpTargets)
        BuildUsageIndex(IEnumerable<ModRecord> mods)
    {
        var dependents = new Dictionary<string, HashSet<ModRecord>>(StringComparer.OrdinalIgnoreCase);
        var cpTargets = new Dictionary<string, HashSet<ModRecord>>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in mods)
        {
            foreach (var dependency in mod.Dependencies)
            {
                var uid = (dependency.UniqueId ?? string.Empty).Trim().ToLowerInvariant();
                if (uid.Length == 0)
                {
                    continue;
                }

                if (!dependents.TryGetValue(uid, out var set))
                {
                    dependents[uid] = set = new HashSet<ModRecord>(ReferenceEqualityComparer.Instance);
                }

                set.Add(mod);
            }

            var target = (mod.ContentPackFor ?? string.Empty).Trim().ToLowerInvariant();
            if (target.Length > 0)
            {
                if (!cpTargets.TryGetValue(target, out var set))
                {
                    cpTargets[target] = set = new HashSet<ModRecord>(ReferenceEqualityComparer.Instance);
                }

                set.Add(mod);
            }
        }

        return (dependents, cpTargets);
    }

    private static int OutsideUsage(
        ModRecord mod,
        HashSet<ModRecord> groupIds,
        Dictionary<string, HashSet<ModRecord>> dependents,
        Dictionary<string, HashSet<ModRecord>> cpTargets)
    {
        var uid = (mod.UniqueId ?? string.Empty).Trim().ToLowerInvariant();
        if (uid.Length == 0)
        {
            return 0;
        }

        var users = new HashSet<ModRecord>(ReferenceEqualityComparer.Instance);
        if (dependents.TryGetValue(uid, out var direct))
        {
            users.UnionWith(direct);
        }

        if (cpTargets.TryGetValue(uid, out var frameworks))
        {
            users.UnionWith(frameworks);
        }

        users.ExceptWith(groupIds);
        return users.Count;
    }

    private static bool HasStrongEvidence(List<ModRecord> members)
    {
        var uids = members
            .Where(m => !string.IsNullOrEmpty(m.UniqueId))
            .Select(m => m.UniqueId.ToLowerInvariant())
            .ToHashSet();
        foreach (var mod in members)
        {
            var own = (mod.UniqueId ?? string.Empty).ToLowerInvariant();
            if (mod.Dependencies.Any(d =>
                    (d.UniqueId ?? string.Empty).Length > 0
                    && !string.Equals(d.UniqueId?.Trim(), own, StringComparison.OrdinalIgnoreCase)
                    && uids.Contains(d.UniqueId!.Trim().ToLowerInvariant())))
            {
                return true;
            }
        }

        HashSet<string>? shared = null;
        foreach (var mod in members)
        {
            var keys = mod.UpdateKeys
                .Where(k => !string.IsNullOrWhiteSpace(k))
                .Select(k => k.Trim().ToLowerInvariant())
                .ToHashSet();
            shared = shared is null ? keys : shared.Intersect(keys).ToHashSet();
        }

        return shared is { Count: > 0 };
    }

    private static ModGroup MakeGroup(string key, GroupKind kind, string label, List<ModRecord> members)
    {
        var ordered = members.OrderBy(LabelOf, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.FolderName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var enabled = ordered.Count(m => m.Enabled);
        var state = enabled == ordered.Count ? GroupState.All
            : enabled == 0 ? GroupState.None
            : GroupState.Partial;
        return new ModGroup { Key = key, Kind = kind, Label = label, Members = ordered, State = state };
    }

    private static string LabelOf(ModRecord mod) =>
        string.IsNullOrWhiteSpace(mod.Name) ? mod.FolderName : mod.Name;

    private static string UidFamily(string? uniqueId)
    {
        var text = (uniqueId ?? string.Empty).Trim();
        var dot = text.LastIndexOf('.');
        return dot <= 0 ? string.Empty : text[..dot];
    }
}
