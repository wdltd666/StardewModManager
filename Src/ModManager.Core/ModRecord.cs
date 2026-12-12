namespace ModManager.Core;

/// <summary>模组类型，口径与 Python 版 sdmods.py 的 type_label 一致。</summary>
public enum ModType
{
    /// <summary>有 EntryDll 的普通 C# 模组。</summary>
    CSharp,

    /// <summary>有 ContentPackFor 的内容包。</summary>
    ContentPack,

    /// <summary>既没有 EntryDll 也没有 ContentPackFor。</summary>
    Unknown,
}

/// <summary>模组状态，口径与 Python 版 sdmods.py 的 ST_* 一致。</summary>
public enum ModStatus
{
    Normal,
    Disabled,
    MissingDependency,
    LowVersion,
    UnknownType,
    BrokenManifest,
}

/// <summary>依赖问题的类别。</summary>
public enum ProblemKind
{
    /// <summary>前置模组根本没装。</summary>
    MissingDependency,

    /// <summary>前置模组装了，但躺在 Mods.disabled/ 里。</summary>
    DisabledDependency,

    /// <summary>manifest.json 解析失败（坏 JSON / 非 UTF-8 / 顶层不是对象）。</summary>
    BrokenManifest,

    /// <summary>manifest 写了 EntryDll，但目录里没有这个文件。</summary>
    MissingEntryDll,

    /// <summary>前置已启用，但版本低于 manifest 要求的 MinimumVersion。</summary>
    LowDependencyVersion,

    /// <summary>模组要求的 MinimumApiVersion 高于当前 SMAPI。</summary>
    MinimumApiVersion,

    /// <summary>ContentPackFor 指向的框架模组没装。</summary>
    MissingContentPackFramework,

    /// <summary>ContentPackFor 指向的框架模组装了但被禁用。</summary>
    DisabledContentPackFramework,
}

/// <summary>manifest 里声明的一条依赖。</summary>
public sealed class ModDependency
{
    public string UniqueId { get; init; } = string.Empty;

    public string? MinimumVersion { get; init; }

    /// <summary>manifest 里只有明确写 false 才算可选，缺省为必装（与 SMAPI 一致）。</summary>
    public bool IsRequired { get; init; } = true;
}

/// <summary>一条依赖 / 清单层面的问题。</summary>
public sealed class ModProblem
{
    public ProblemKind Kind { get; init; }

    /// <summary>直接可展示的中文描述（与 Python 版文案对齐，便于对拍）。</summary>
    public string Message { get; init; } = string.Empty;

    /// <summary>问题涉及的 UniqueID（缺前置 / 框架缺失 / 版本过低时有值）。</summary>
    public string? UniqueId { get; init; }
}

/// <summary>
/// 一个已安装模组的完整快照。字段对齐 Python 版 <c>sdmods.Mod</c>。
/// </summary>
public sealed class ModRecord
{
    public string UniqueId { get; set; } = string.Empty;

    /// <summary>manifest 没写 Name 时回落到目录名（与 Python 版一致）。已做 Trim。</summary>
    public string Name { get; set; } = string.Empty;

    public string Version { get; set; } = string.Empty;

    public string Author { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    /// <summary>没有 EntryDll 时为 null。</summary>
    public string? EntryDll { get; set; }

    /// <summary>ContentPackFor.UniqueID；非内容包为 null。</summary>
    public string? ContentPackFor { get; set; }

    public List<ModDependency> Dependencies { get; set; } = new();

    public List<string> UpdateKeys { get; set; } = new();

    /// <summary>manifest 的 MinimumApiVersion，缺失为 null。</summary>
    public string? MinimumApiVersion { get; set; }

    /// <summary>manifest 的 MinimumGameVersion，缺失为 null（Python 版也有这个字段）。</summary>
    public string? MinimumGameVersion { get; set; }

    /// <summary>模组目录绝对路径。</summary>
    public string FolderPath { get; set; } = string.Empty;

    /// <summary>模组目录名（= 标志位禁用时目录移动的最小单位）。</summary>
    public string FolderName { get; set; } = string.Empty;

    /// <summary>相对 <see cref="RootDir"/> 的路径，用 "/" 分隔（如 <c>ZZDeep/a/b</c>）。顶层模组等于目录名。</summary>
    public string RelPath { get; set; } = string.Empty;

    /// <summary>所在的根目录绝对路径（<c>Mods</c> 或 <c>Mods.disabled</c>）。</summary>
    public string RootDir { get; set; } = string.Empty;

    /// <summary>
    /// 仅游戏内使用：目录里有 manifest，但 SMAPI 没加载它（坏清单 / 重名 / 缺 EntryDll / API 版本不够）。
    /// Core 的 CLI 视角永远为 false。
    /// </summary>
    public bool NotLoaded { get; set; }

    /// <summary>true = 位于 Mods/，false = 位于 Mods.disabled/。</summary>
    public bool Enabled { get; set; }

    /// <summary>manifest 解析失败的原因；正常为 null。不为 null 时其余字段基本是空壳。</summary>
    public string? ManifestError { get; set; }

    /// <summary>.sdmods-meta.json 里的 package_key，缺失为空串。</summary>
    public string PackageKey { get; set; } = string.Empty;

    /// <summary>.sdmods-meta.json 里的 package_name，缺失为空串。</summary>
    public string PackageName { get; set; } = string.Empty;

    /// <summary>由 <see cref="DependencyChecker"/> 填充。</summary>
    public List<ModProblem> Problems { get; } = new();

    /// <summary>由 <see cref="DependencyChecker"/> 计算。</summary>
    public ModStatus Status { get; set; } = ModStatus.Normal;

    public bool Broken => ManifestError is not null;

    public ModType Type
    {
        get
        {
            if (Broken)
            {
                return ModType.Unknown;
            }

            if (!string.IsNullOrEmpty(EntryDll))
            {
                return ModType.CSharp;
            }

            return string.IsNullOrEmpty(ContentPackFor) ? ModType.Unknown : ModType.ContentPack;
        }
    }

    /// <summary>中文类型标签（"C#" / "内容包" / "未知"）。</summary>
    public string TypeLabel => Type switch
    {
        ModType.CSharp => "C#",
        ModType.ContentPack => "内容包",
        _ => "未知",
    };

    /// <summary>中文状态标签（"正常" / "已禁用" / "缺前置" / "版本过低" / "未知类型" / "清单损坏"）。</summary>
    public string StatusLabel => Status switch
    {
        ModStatus.Normal => "正常",
        ModStatus.Disabled => "已禁用",
        ModStatus.MissingDependency => "缺前置",
        ModStatus.LowVersion => "版本过低",
        ModStatus.UnknownType => "未知类型",
        ModStatus.BrokenManifest => "清单损坏",
        _ => "未知",
    };
}
