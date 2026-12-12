using System.Text;
using System.Text.Json;

namespace ModManager.Core;

/// <summary>一次扫描的结果。</summary>
public sealed class ScanResult
{
    public string GameDir { get; init; } = string.Empty;

    public string ModsDir { get; init; } = string.Empty;

    public string DisabledDir { get; init; } = string.Empty;

    /// <summary>已启用在前、同状态按名称排序（与 Python 版 scan() 的排序一致）。</summary>
    public List<ModRecord> Mods { get; init; } = new();

    /// <summary>只有目录、没有 manifest.json 的路径（不当作模组，但 CLI 会提示）。</summary>
    public List<string> FoldersWithoutManifest { get; init; } = new();

    /// <summary>SMAPI 版本（取自带模组 ConsoleCommands / SaveBackup 的 Version），读不到为 null。</summary>
    public string? SmapiVersion { get; init; }

    public int EnabledCount => Mods.Count(m => m.Enabled);

    public int DisabledCount => Mods.Count(m => !m.Enabled);
}

/// <summary>
/// 扫描游戏目录下的 <c>Mods/</c> 与 <c>Mods.disabled/</c>。
/// 只做文件系统 + JSON 解析，不依赖游戏 / SMAPI，也不写任何文件。
/// </summary>
public static class ModScanner
{
    public const string ModsDirName = "Mods";
    public const string DisabledDirName = "Mods.disabled";
    public const string ManifestName = "manifest.json";
    public const string SidecarName = ".sdmods-meta.json";
    public const string BackupDirName = "_backup";

    private static readonly string[] SmapiBundledFolders = { "ConsoleCommands", "SaveBackup" };

    // SMAPI 用 Newtonsoft 读 manifest，允许 // 注释和尾逗号；这里保持一致。
    private static readonly JsonDocumentOptions ManifestOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static ScanResult Scan(string gameDir)
    {
        if (string.IsNullOrWhiteSpace(gameDir))
        {
            throw new ArgumentException("gameDir 不能为空", nameof(gameDir));
        }

        var root = Path.GetFullPath(gameDir);
        var modsDir = Path.Combine(root, ModsDirName);
        var disabledDir = Path.Combine(root, DisabledDirName);
        var mods = new List<ModRecord>();
        var orphans = new List<string>();

        foreach (var (dir, enabled) in new[] { (modsDir, true), (disabledDir, false) })
        {
            if (!Directory.Exists(dir))
            {
                continue;
            }

            Walk(dir, dir, string.Empty, enabled, mods, orphans, isRoot: true);
        }

        // 与 Python 版 scan() 的排序一致：启用在前，再按 name.lower() 升序（稳定排序）
        mods = mods
            .OrderBy(m => m.Enabled ? 0 : 1)
            .ThenBy(m => m.Name.ToLowerInvariant(), StringComparer.Ordinal)
            .ToList();

        return new ScanResult
        {
            GameDir = root,
            ModsDir = modsDir,
            DisabledDir = disabledDir,
            Mods = mods,
            FoldersWithoutManifest = orphans,
            SmapiVersion = ReadSmapiVersion(modsDir, disabledDir),
        };
    }

    /// <summary>
    /// 递归扫描单个根目录（<c>Mods</c> 或 <c>Mods.disabled</c>），返回其中的模组。
    /// 规则照抄 SMAPI：跳过 <c>.</c> 开头的目录与根下的 <c>_backup</c>；某目录一旦有 manifest.json
    /// 就是模组根，记录相对路径后不再下钻；没有 manifest 才继续往下找。
    /// </summary>
    public static List<ModRecord> ScanFolder(string rootDir, bool enabled)
    {
        var mods = new List<ModRecord>();
        if (string.IsNullOrWhiteSpace(rootDir) || !Directory.Exists(rootDir))
        {
            return mods;
        }

        Walk(Path.GetFullPath(rootDir), Path.GetFullPath(rootDir), string.Empty, enabled, mods, null, isRoot: true);
        mods.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return mods;
    }

    /// <summary>递归遍历；返回该子树里找到的模组数（用于判断顶层目录要不要报「缺 manifest」）。</summary>
    private static int Walk(
        string root,
        string dir,
        string rel,
        bool enabled,
        List<ModRecord> mods,
        List<string>? orphans,
        bool isRoot)
    {
        string[] children;
        try
        {
            children = Directory.GetDirectories(dir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }

        Array.Sort(children, StringComparer.OrdinalIgnoreCase);
        var found = 0;
        foreach (var child in children)
        {
            var name = Path.GetFileName(child);
            if (name.StartsWith(".", StringComparison.Ordinal))
            {
                continue;
            }

            if (rel.Length == 0 && string.Equals(name, BackupDirName, StringComparison.OrdinalIgnoreCase))
            {
                // 本工具自己的备份区，不是用户模组，别当成"缺 manifest"报出来
                continue;
            }

            var childRel = rel.Length == 0 ? name : rel + "/" + name;
            if (FindManifest(child) is not null)
            {
                var record = new ModRecord
                {
                    FolderPath = child,
                    FolderName = name,
                    RelPath = childRel,
                    RootDir = root,
                    Enabled = enabled,
                    Name = name,
                };
                LoadManifest(record);
                mods.Add(record);
                found++;
                continue;
            }

            var nested = Walk(root, child, childRel, enabled, mods, null, isRoot: false);
            found += nested;
            if (isRoot && nested == 0)
            {
                // 中间层目录不逐个报；整个顶层目录一个 manifest 都没有时只报这一次
                orphans?.Add(child);
            }
        }

        return found;
    }

    /// <summary>大小写不敏感地找 manifest.json；找不到返回 null。</summary>
    private static string? FindManifest(string modDir)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(modDir))
            {
                if (string.Equals(Path.GetFileName(file), ManifestName, StringComparison.OrdinalIgnoreCase))
                {
                    return file;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return null;
    }

    /// <summary>读取并填充 manifest + .sdmods-meta.json；失败只写 ManifestError，不抛。</summary>
    private static void LoadManifest(ModRecord record)
    {
        // 来源记录独立于 manifest：清单坏了也照样读得到
        ReadSidecar(record);

        var manifestPath = FindManifest(record.FolderPath);
        if (manifestPath is null)
        {
            record.ManifestError = "找不到 manifest.json";
            return;
        }

        try
        {
            var text = ReadAllTextStrict(manifestPath);
            using var document = JsonDocument.Parse(text, ManifestOptions);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new JsonException("manifest.json 顶层不是对象");
            }

            var data = ObjectMap(document.RootElement);

            record.Name = AsText(Get(data, "Name")) is { Length: > 0 } name ? name : record.FolderName;
            record.Author = AsText(Get(data, "Author"));
            record.Version = AsText(Get(data, "Version"));
            record.Description = AsText(Get(data, "Description"));
            record.UniqueId = AsText(Get(data, "UniqueID"));
            record.EntryDll = AsText(Get(data, "EntryDll")) is { Length: > 0 } dll ? dll : null;
            record.MinimumApiVersion = AsText(Get(data, "MinimumApiVersion")) is { Length: > 0 } api ? api : null;
            record.MinimumGameVersion = AsText(Get(data, "MinimumGameVersion")) is { Length: > 0 } game
                ? game
                : null;
            record.ContentPackFor = ReadContentPackFor(Get(data, "ContentPackFor"));
            record.Dependencies = ReadDependencies(Get(data, "Dependencies"));
            record.UpdateKeys = ReadStringList(Get(data, "UpdateKeys") ?? Get(data, "UpdateKey"));
        }
        catch (Exception ex)
        {
            // 单个模组的坏清单不能把整个扫描带崩
            record.ManifestError = string.IsNullOrWhiteSpace(ex.Message) ? "读取失败" : ex.Message;
        }
    }

    private static string? ReadContentPackFor(JsonElement? raw)
    {
        if (raw is null)
        {
            return null;
        }

        if (raw.Value.ValueKind == JsonValueKind.Object)
        {
            var uid = AsText(Get(ObjectMap(raw.Value), "UniqueID"));
            return uid.Length == 0 ? null : uid;
        }

        // 旧清单里偶尔直接写成字符串，顺手兼容
        if (raw.Value.ValueKind == JsonValueKind.String)
        {
            var uid = AsText(raw);
            return uid.Length == 0 ? null : uid;
        }

        return null;
    }

    private static List<ModDependency> ReadDependencies(JsonElement? raw)
    {
        var dependencies = new List<ModDependency>();
        if (raw is null)
        {
            return dependencies;
        }

        if (raw.Value.ValueKind == JsonValueKind.Object)
        {
            // Dependencies 写成单个对象（而不是数组）——不是标准写法，但能认就认
            AddDependency(dependencies, raw.Value);
            return dependencies;
        }

        if (raw.Value.ValueKind != JsonValueKind.Array)
        {
            return dependencies;
        }

        foreach (var item in raw.Value.EnumerateArray())
        {
            AddDependency(dependencies, item);
        }

        return dependencies;
    }

    private static void AddDependency(List<ModDependency> dependencies, JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var data = ObjectMap(item);
        var uid = AsText(Get(data, "UniqueID"));
        if (uid.Length == 0)
        {
            return;
        }

        var minimum = AsText(Get(data, "MinimumVersion"));
        var required = Get(data, "IsRequired") is not { ValueKind: JsonValueKind.False };
        dependencies.Add(new ModDependency
        {
            UniqueId = uid,
            MinimumVersion = minimum.Length == 0 ? null : minimum,
            IsRequired = required,
        });
    }

    private static List<string> ReadStringList(JsonElement? raw)
    {
        var values = new List<string>();
        if (raw is null)
        {
            return values;
        }

        if (raw.Value.ValueKind == JsonValueKind.String)
        {
            var single = AsText(raw);
            if (single.Length > 0)
            {
                values.Add(single);
            }

            return values;
        }

        if (raw.Value.ValueKind != JsonValueKind.Array)
        {
            return values;
        }

        foreach (var item in raw.Value.EnumerateArray())
        {
            var text = AsText(item);
            if (text.Length > 0)
            {
                values.Add(text);
            }
        }

        return values;
    }

    private static string? ReadSmapiVersion(string modsDir, string disabledDir)
    {
        foreach (var root in new[] { modsDir, disabledDir })
        {
            foreach (var folder in SmapiBundledFolders)
            {
                var manifest = Path.Combine(root, folder, ManifestName);
                if (!File.Exists(manifest))
                {
                    continue;
                }

                try
                {
                    var text = ReadAllTextStrict(manifest);
                    using var document = JsonDocument.Parse(text, ManifestOptions);
                    if (document.RootElement.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var version = AsText(Get(ObjectMap(document.RootElement), "Version"));
                    if (version.Length > 0)
                    {
                        return version;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                               or DecoderFallbackException)
                {
                    // 读不到就继续找下一个
                }
            }
        }

        return null;
    }

    /// <summary>读取模组目录下的 .sdmods-meta.json（安装来源）。游戏端对账 SMAPI 记录时复用。</summary>
    public static void LoadSidecar(ModRecord record) => ReadSidecar(record);

    private static void ReadSidecar(ModRecord record)
    {
        var path = Path.Combine(record.FolderPath, SidecarName);
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            // 这个文件是本工具自己写的，读不出来就当没有来源记录（不是错误）
            var text = ReadAllTextStrict(path);
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            var data = ObjectMap(document.RootElement);
            record.PackageKey = AsText(Get(data, "package_key"));
            record.PackageName = AsText(Get(data, "package_name"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                       or DecoderFallbackException)
        {
            // 缺失 / 损坏都不算错，只是没有来源记录
        }
    }

    /// <summary>
    /// 严格按 UTF-8 读文本并去掉 BOM。Python 版用 utf-8-sig，非法字节会直接报错，
    /// 这里用 throwOnInvalidBytes 保持同样的"坏文件 → ManifestError"行为。
    /// </summary>
    private static string ReadAllTextStrict(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)
            .GetString(bytes);
        return text.TrimStart('\uFEFF');
    }

    private static Dictionary<string, JsonElement> ObjectMap(JsonElement element)
    {
        // SMAPI 用 Newtonsoft 读 manifest（字段名大小写不敏感），这里保持一致
        var map = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        if (element.ValueKind != JsonValueKind.Object)
        {
            return map;
        }

        foreach (var property in element.EnumerateObject())
        {
            map.TryAdd(property.Name, property.Value);
        }

        return map;
    }

    private static JsonElement? Get(Dictionary<string, JsonElement> map, string name)
        => map.TryGetValue(name, out var value) ? value : null;

    /// <summary>对应 Python 的 _as_text：字符串 / 数字转文本并 Trim，其余忽略。</summary>
    private static string AsText(JsonElement? element)
    {
        if (element is null)
        {
            return string.Empty;
        }

        return element.Value.ValueKind switch
        {
            JsonValueKind.String => (element.Value.GetString() ?? string.Empty).Trim(),
            JsonValueKind.Number => element.Value.GetRawText().Trim(),
            JsonValueKind.True => "True",
            JsonValueKind.False => "False",
            _ => string.Empty,
        };
    }
}
