using System.Diagnostics;
using ModManager.Core;

namespace ModManager;

/// <summary>模组详情页里的一条外部链接。</summary>
public sealed class ModLink
{
    /// <summary>按钮/文案标签（如 "Nexus" / "GitHub"）。</summary>
    public string Label { get; init; } = string.Empty;

    /// <summary>外部页面地址。</summary>
    public string Url { get; init; } = string.Empty;
}

/// <summary>
/// 从 manifest 的 UpdateKeys 生成可点击的外部链接，并调用系统默认浏览器打开。
/// </summary>
public static class ModLinks
{
    private const string NexusPrefix = "Nexus:";
    private const string NexusBaseUrl = "https://www.nexusmods.com/stardewvalley/mods/";
    private const string GitHubPrefix = "GitHub:";
    private const string GitHubBaseUrl = "https://github.com/";

    /// <summary>
    /// 从 mod.UpdateKeys 生成链接，去重、保持 UpdateKeys 顺序。
    /// "Nexus:1915" → Label="Nexus", Url="https://www.nexusmods.com/stardewvalley/mods/1915"
    /// "GitHub:owner/repo" → Label="GitHub", Url="https://github.com/owner/repo"
    /// 其余键（CurseForge:xxx / ModDrop:xxx 等）忽略，不拼 URL。解析容错：trim，大小写不敏感。
    /// </summary>
    public static IReadOnlyList<ModLink> GetLinks(ModRecord mod)
    {
        var links = new List<ModLink>();
        if (mod?.UpdateKeys is null)
        {
            return links;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in mod.UpdateKeys)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var key = raw.Trim();
            var colon = key.IndexOf(':');
            if (colon <= 0)
            {
                continue;
            }

            var provider = key[..colon].Trim();
            var value = key[(colon + 1)..].Trim();
            if (value.Length == 0)
            {
                continue;
            }

            string label;
            string url;
            if (string.Equals(provider, "Nexus", StringComparison.OrdinalIgnoreCase))
            {
                if (!IsAllDigits(value))
                {
                    continue;
                }

                label = "Nexus";
                url = NexusBaseUrl + value;
            }
            else if (string.Equals(provider, "GitHub", StringComparison.OrdinalIgnoreCase))
            {
                var repo = value.Trim('/');
                if (!IsValidGitHubRepo(repo))
                {
                    continue;
                }

                label = "GitHub";
                url = GitHubBaseUrl + repo;
            }
            else
            {
                // CurseForge / ModDrop 等暂不支持，忽略。
                continue;
            }

            if (!seen.Add(url))
            {
                continue;
            }

            links.Add(new ModLink { Label = label, Url = url });
        }

        return links;
    }

    /// <summary>取 Nexus 模组 id（"Nexus:1915" → "1915"），没有返回 null。</summary>
    public static string? GetNexusId(ModRecord mod)
    {
        if (mod?.UpdateKeys is null)
        {
            return null;
        }

        foreach (var raw in mod.UpdateKeys)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var key = raw.Trim();
            if (!key.StartsWith(NexusPrefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var value = key[NexusPrefix.Length..].Trim();
            if (IsAllDigits(value))
            {
                return value;
            }
        }

        return null;
    }

    /// <summary>用系统默认浏览器打开 URL；成功 true，失败 false（不抛异常）。</summary>
    public static bool OpenUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        var trimmed = url.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        try
        {
            using var process = Process.Start(new ProcessStartInfo(trimmed) { UseShellExecute = true });
            return process is not null;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsAllDigits(string value)
    {
        if (value.Length == 0)
        {
            return false;
        }

        foreach (var ch in value)
        {
            if (ch < '0' || ch > '9')
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsValidGitHubRepo(string repo)
    {
        if (repo.Length == 0)
        {
            return false;
        }

        foreach (var ch in repo)
        {
            if (char.IsWhiteSpace(ch) || ch == '?' || ch == '#')
            {
                return false;
            }
        }

        var parts = repo.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 2;
    }
}
