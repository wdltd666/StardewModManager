using System.Text;
using ModManager.Core;

namespace ModManager.Cli;

/// <summary>
/// 终端测试壳。只依赖 ModManager.Core，可以完全脱离游戏验证数据层。
/// 用法：
///   dotnet run --project Tests/ModManager.Cli -- list [--game-dir PATH]
///   dotnet run --project Tests/ModManager.Cli -- check [--game-dir PATH]
///   dotnet run --project Tests/ModManager.Cli -- disable &lt;UniqueID&gt; [--game-dir PATH]
///   dotnet run --project Tests/ModManager.Cli -- enable  &lt;UniqueID&gt; [--game-dir PATH]
/// </summary>
internal static class Program
{
    private const string DefaultGameDir =
        "/Users/mac/Library/Application Support/Steam/steamapps/common/Stardew Valley/Contents/MacOS";

    private const string GameDirEnvVar = "MODMGR_GAME_DIR";

    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        var positional = new List<string>();
        string? gameDir = null;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg is "-h" or "--help")
            {
                PrintUsage();
                return 0;
            }

            if (arg == "--game-dir")
            {
                if (i + 1 >= args.Length)
                {
                    Console.Error.WriteLine("错误: --game-dir 后面缺路径");
                    return 2;
                }

                gameDir = args[++i];
                continue;
            }

            if (arg.StartsWith("--game-dir=", StringComparison.Ordinal))
            {
                gameDir = arg["--game-dir=".Length..];
                continue;
            }

            positional.Add(arg);
        }

        gameDir ??= Environment.GetEnvironmentVariable(GameDirEnvVar);
        if (string.IsNullOrWhiteSpace(gameDir))
        {
            gameDir = DefaultGameDir;
        }

        if (positional.Count == 0)
        {
            PrintUsage();
            return 2;
        }

        if (!Directory.Exists(gameDir))
        {
            Console.Error.WriteLine($"错误: 游戏目录不存在: {gameDir}");
            return 2;
        }

        var command = positional[0].ToLowerInvariant();
        var rest = positional.Skip(1).ToList();

        return command switch
        {
            "list" => RunList(gameDir),
            "check" => RunCheck(gameDir),
            "disable" => RunToggle(gameDir, rest, enable: false),
            "enable" => RunToggle(gameDir, rest, enable: true),
            _ => UnknownCommand(command),
        };
    }

    private static int UnknownCommand(string command)
    {
        Console.Error.WriteLine($"错误: 未知子命令「{command}」");
        PrintUsage();
        return 2;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("用法:");
        Console.WriteLine("  ModManager.Cli list    [--game-dir PATH]");
        Console.WriteLine("  ModManager.Cli check   [--game-dir PATH]");
        Console.WriteLine("  ModManager.Cli disable <UniqueID> [--game-dir PATH]");
        Console.WriteLine("  ModManager.Cli enable  <UniqueID> [--game-dir PATH]");
        Console.WriteLine();
        Console.WriteLine($"--game-dir 缺省值: ${GameDirEnvVar} 环境变量，再缺省为本机游戏目录");
        Console.WriteLine($"  {DefaultGameDir}");
    }

    private static ScanResult Scan(string gameDir)
    {
        var scan = ModScanner.Scan(gameDir);
        DependencyChecker.Check(scan.Mods, scan.SmapiVersion);
        return scan;
    }

    // ------------------------------------------------------------------ list

    private static int RunList(string gameDir)
    {
        var scan = Scan(gameDir);

        if (scan.Mods.Count == 0)
        {
            Console.WriteLine("没有找到任何模组。");
        }
        else
        {
            PrintTable(scan.Mods);
            Console.WriteLine();
        }

        foreach (var orphan in scan.FoldersWithoutManifest)
        {
            var parent = Path.GetDirectoryName(orphan) ?? scan.ModsDir;
            Console.WriteLine($"提示: {Path.GetFileName(parent)}/{Path.GetFileName(orphan)} 没有 manifest.json，已跳过");
        }

        var normal = scan.Mods.Count(m => m.Status == ModStatus.Normal);
        var disabled = scan.Mods.Count(m => m.Status == ModStatus.Disabled);
        var bad = scan.Mods.Count - normal - disabled;
        Console.WriteLine($"共 {scan.Mods.Count} 个模组：{normal} 正常 / {disabled} 已禁用 / {bad} 有问题");
        Console.WriteLine($"SMAPI 版本: {scan.SmapiVersion ?? "unknown"}");
        return 0;
    }

    private static void PrintTable(IReadOnlyList<ModRecord> mods)
    {
        var headers = new[] { "名称", "版本", "类型", "作者", "状态", "UniqueID" };
        var widths = new[] { 40, 10, 8, 16, 9, 44 };

        var header = string.Join("  ", headers.Select((h, i) => Fit(h, widths[i]))).TrimEnd();
        Console.WriteLine(header);
        Console.WriteLine(new string('─', DisplayWidth(header)));

        foreach (var mod in mods)
        {
            var cells = new[]
            {
                mod.Name,
                string.IsNullOrEmpty(mod.Version) ? "-" : mod.Version,
                mod.TypeLabel,
                string.IsNullOrEmpty(mod.Author) ? "-" : mod.Author,
                mod.StatusLabel,
                string.IsNullOrEmpty(mod.UniqueId) ? "-" : mod.UniqueId,
            };
            Console.WriteLine(string.Join("  ", cells.Select((c, i) => Fit(c, widths[i]))).TrimEnd());
        }
    }

    // ----------------------------------------------------------------- check

    private static int RunCheck(string gameDir)
    {
        var scan = Scan(gameDir);

        var issues = new List<(ModRecord Mod, ModProblem Problem)>();
        foreach (var mod in scan.Mods.Where(m => m.Enabled))
        {
            foreach (var problem in mod.Problems)
            {
                issues.Add((mod, problem));
            }
        }

        var orphanIssues = scan.FoldersWithoutManifest
            .Where(path => string.Equals(Path.GetDirectoryName(path), scan.ModsDir, StringComparison.Ordinal))
            .ToList();

        if (issues.Count == 0 && orphanIssues.Count == 0)
        {
            Console.WriteLine("没有发现问题");
            Console.WriteLine($"（已检查 {scan.EnabledCount} 个已启用模组，SMAPI {scan.SmapiVersion ?? "unknown"}）");
            return 0;
        }

        var total = issues.Count + orphanIssues.Count;
        foreach (var group in issues.GroupBy(x => x.Mod))
        {
            var uid = string.IsNullOrEmpty(group.Key.UniqueId) ? string.Empty : $" ({group.Key.UniqueId})";
            Console.WriteLine($"{group.Key.Name}{uid}");
            foreach (var (_, problem) in group)
            {
                Console.WriteLine($"    - {problem.Message}");
            }
        }

        foreach (var orphan in orphanIssues)
        {
            Console.WriteLine(Path.GetFileName(orphan));
            Console.WriteLine("    - 没有 manifest.json，不是有效模组目录");
        }

        Console.WriteLine();
        Console.WriteLine($"{total} 个问题");
        return 1;
    }

    // ---------------------------------------------------------------- toggle

    private static int RunToggle(string gameDir, IReadOnlyList<string> rest, bool enable)
    {
        if (rest.Count != 1)
        {
            Console.Error.WriteLine(enable
                ? "用法: enable <UniqueID> [--game-dir PATH]"
                : "用法: disable <UniqueID> [--game-dir PATH]");
            return 2;
        }

        var keyword = rest[0];
        var scan = Scan(gameDir);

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
            Console.Error.WriteLine($"错误: 找不到匹配「{keyword}」的模组");
            return 1;
        }

        if (matches.Count > 1)
        {
            Console.Error.WriteLine($"错误:「{keyword}」匹配到 {matches.Count} 个模组，请用 UniqueID 指定：");
            foreach (var candidate in matches)
            {
                Console.Error.WriteLine($"  - {candidate.Name}  {candidate.UniqueId}  [{candidate.FolderName}]");
            }

            return 1;
        }

        var result = enable ? ModToggler.Enable(matches[0]) : ModToggler.Disable(matches[0]);
        if (!result.Success)
        {
            Console.Error.WriteLine($"错误: {result.Error}");
            return 1;
        }

        var where = enable ? ModScanner.ModsDirName : ModScanner.DisabledDirName;
        var shownPath = string.IsNullOrEmpty(result.RelPath) ? matches[0].RelPath : result.RelPath;
        Console.WriteLine($"已{(enable ? "启用" : "禁用")} {result.ModName} "
                          + $"({(string.IsNullOrEmpty(result.UniqueId) ? matches[0].FolderName : result.UniqueId)}) "
                          + $"→ {where}/{shownPath}");
        return 0;
    }

    // ------------------------------------------------------- 显示宽度 (CJK)

    private static int DisplayWidth(string text)
    {
        var width = 0;
        foreach (var ch in text)
        {
            width += IsWide(ch) ? 2 : 1;
        }

        return width;
    }

    /// <summary>按显示宽度截断并补齐（对应 Python 版 fit()）。</summary>
    private static string Fit(string? text, int width)
    {
        text ??= string.Empty;
        if (DisplayWidth(text) > width)
        {
            var builder = new StringBuilder();
            var used = 0;
            foreach (var ch in text)
            {
                var w = IsWide(ch) ? 2 : 1;
                if (used + w > width - 1)
                {
                    break;
                }

                builder.Append(ch);
                used += w;
            }

            text = builder.ToString() + "…";
        }

        return text + new string(' ', Math.Max(0, width - DisplayWidth(text)));
    }

    /// <summary>East Asian Width 的近似判断（W/F），覆盖 CJK / 全角 / 韩文 / 常见 emoji。</summary>
    private static bool IsWide(char c) => c switch
    {
        >= '\u1100' and <= '\u115F' => true,
        >= '\u2E80' and <= '\u303E' => true,
        >= '\u3041' and <= '\u33FF' => true,
        >= '\u3400' and <= '\u4DBF' => true,
        >= '\u4E00' and <= '\u9FFF' => true,
        >= '\uA000' and <= '\uA4CF' => true,
        >= '\uAC00' and <= '\uD7A3' => true,
        >= '\uF900' and <= '\uFAFF' => true,
        >= '\uFE30' and <= '\uFE6F' => true,
        >= '\uFF00' and <= '\uFF60' => true,
        >= '\uFFE0' and <= '\uFFE6' => true,
        _ => false,
    };
}
