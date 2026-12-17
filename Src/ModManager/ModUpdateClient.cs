using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModManager.Core;
using StardewModdingAPI;

namespace ModManager;

/// <summary>单个模组的更新检查状态。</summary>
public enum ModUpdateState
{
    /// <summary>尚未查询。</summary>
    None,

    /// <summary>已是最新版本。</summary>
    Latest,

    /// <summary>有新版本可用。</summary>
    Available,

    /// <summary>没有 UniqueID 或没有可用的 UpdateKeys，无法查询。</summary>
    NoSource,

    /// <summary>查询失败（网络 / HTTP / 响应解析等）。</summary>
    Failed,
}

/// <summary>一次更新检查的结果。</summary>
public sealed class ModUpdateInfo
{
    /// <summary>检查状态。</summary>
    public ModUpdateState State { get; init; } = ModUpdateState.None;

    /// <summary>接口返回的最新版本号（仅 Available / 部分 Latest 时有值）。</summary>
    public string? LatestVersion { get; init; }

    /// <summary>新版本的下载页地址。</summary>
    public string? Url { get; init; }

    /// <summary>失败时的简短中文原因。</summary>
    public string? Error { get; init; }
}

/// <summary>
/// SMAPI 官方更新检查 API 的客户端（<c>POST https://smapi.io/api/v{ApiVersion}/mods</c>，实测不带 v 会 404）。
/// 方法永不抛异常，失败信息放在返回值的 <see cref="ModUpdateInfo.Error"/> 里。
/// </summary>
public static class ModUpdateClient
{
    private const int BatchSize = 100;
    private const string ApiBaseUrl = "https://smapi.io/api/v";
    private const string ApiPathSuffix = "/mods";
    private const string FallbackApiVersion = "4.5.2";
    private const string UserAgent = "ModManager/2.0.0";
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);
    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
        return client;
    }

    /// <summary>
    /// 批量查询更新；永不抛异常。返回字典 key = ModRecord.UniqueId（StringComparer.OrdinalIgnoreCase）。
    /// 无 UpdateKeys 或缺 UniqueId 的模组给 State=NoSource；有结果且 suggestedUpdate.version 高于已装版本且 URL 非空 → Available（LatestVersion=version, Url=url）；无 suggestedUpdate/版本不高于 → Latest。
    /// 请求失败/超时/响应非 2xx/JSON 非法 → 对应模组 State=Failed，Error 里放简短中文原因（如 "网络超时" / "HTTP 403"）。
    /// 分批（每批最多 100 个），单批超时默认 10 秒；网络请求在线程池上执行；cancellationToken 取消时尽快返回（对应模组给 Failed）。
    /// </summary>
    public static Task<Dictionary<string, ModUpdateInfo>> CheckAsync(
        IReadOnlyList<ModRecord> mods,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var items = new List<WorkItem>();
        var result = new Dictionary<string, ModUpdateInfo>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (mods is not null)
        {
            foreach (var mod in mods)
            {
                if (mod is null)
                {
                    continue;
                }

                var id = mod.UniqueId?.Trim() ?? string.Empty;
                if (id.Length == 0)
                {
                    // 缺 UniqueID 无法作为字典 key，直接跳过。
                    continue;
                }

                if (!seen.Add(id))
                {
                    continue;
                }

                var keys = new List<string>();
                if (mod.UpdateKeys is not null)
                {
                    foreach (var raw in mod.UpdateKeys)
                    {
                        if (!string.IsNullOrWhiteSpace(raw))
                        {
                            keys.Add(raw.Trim());
                        }
                    }
                }

                items.Add(new WorkItem { Id = id, Version = mod.Version ?? string.Empty, UpdateKeys = keys });
                result[id] = keys.Count == 0
                    ? new ModUpdateInfo { State = ModUpdateState.NoSource }
                    : new ModUpdateInfo { State = ModUpdateState.None };
            }
        }

        var effectiveTimeout = timeout.GetValueOrDefault(DefaultTimeout);
        if (effectiveTimeout <= TimeSpan.Zero)
        {
            effectiveTimeout = DefaultTimeout;
        }

        return Task.Run(() => RunAsync(items, result, effectiveTimeout, cancellationToken));
    }

    private static async Task<Dictionary<string, ModUpdateInfo>> RunAsync(
        List<WorkItem> items,
        Dictionary<string, ModUpdateInfo> result,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var queryable = new List<WorkItem>();
        foreach (var item in items)
        {
            if (item.UpdateKeys.Count > 0)
            {
                queryable.Add(item);
            }
        }

        for (var start = 0; start < queryable.Count; start += BatchSize)
        {
            var batch = queryable.GetRange(start, Math.Min(BatchSize, queryable.Count - start));
            if (cancellationToken.IsCancellationRequested)
            {
                MarkBatch(batch, result, new BatchOutcome { Error = "已取消" });
                continue;
            }

            BatchOutcome outcome;
            try
            {
                outcome = await QueryBatchAsync(batch, timeout, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception)
            {
                outcome = new BatchOutcome { Error = "请求失败" };
            }

            MarkBatch(batch, result, outcome);
        }

        return result;
    }

    private static void MarkBatch(List<WorkItem> batch, Dictionary<string, ModUpdateInfo> result, BatchOutcome outcome)
    {
        foreach (var item in batch)
        {
            if (outcome.Items is not null)
            {
                if (outcome.Items.TryGetValue(item.Id, out var info))
                {
                    result[item.Id] = info;
                }
                else
                {
                    // 请求成功但响应里没有这一项，视为没有可用更新。
                    result[item.Id] = new ModUpdateInfo { State = ModUpdateState.Latest };
                }
            }
            else
            {
                result[item.Id] = new ModUpdateInfo
                {
                    State = ModUpdateState.Failed,
                    Error = outcome.Error ?? "请求失败",
                };
            }
        }
    }

    private static async Task<BatchOutcome> QueryBatchAsync(
        List<WorkItem> batch,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var apiVersion = GetApiVersion();
        var payload = new RequestPayload
        {
            ApiVersion = apiVersion,
        };
        foreach (var item in batch)
        {
            payload.Mods.Add(new RequestMod
            {
                ID = item.Id,
                UpdateKeys = item.UpdateKeys,
                InstalledVersion = item.Version,
            });
        }

        var json = JsonSerializer.Serialize(payload);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(timeout);

        try
        {
            // 实测路径带 v 前缀：https://smapi.io/api/v4.5.2/mods（不带 v 会 404）。
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{ApiBaseUrl}{apiVersion}{ApiPathSuffix}");
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            request.Content = content;

            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new BatchOutcome { Error = $"HTTP {(int)response.StatusCode}" };
            }

            var body = await response.Content.ReadAsStringAsync(linked.Token).ConfigureAwait(false);
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return new BatchOutcome { Error = "响应格式错误" };
            }

            var parsed = new Dictionary<string, ModUpdateInfo>(StringComparer.OrdinalIgnoreCase);
            var installedVersions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in batch)
            {
                installedVersions[item.Id] = item.Version;
            }

            foreach (var element in document.RootElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var id = GetString(element, "id");
                if (string.IsNullOrWhiteSpace(id))
                {
                    continue;
                }

                id = id!.Trim();
                if (parsed.ContainsKey(id))
                {
                    continue;
                }

                var installed = installedVersions.TryGetValue(id, out var v) ? v : string.Empty;
                parsed[id] = ParseModEntry(element, installed);
            }

            return new BatchOutcome { Items = parsed };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // 本批自己的超时触发的取消。
            return new BatchOutcome { Error = "网络超时" };
        }
        catch (OperationCanceledException)
        {
            return new BatchOutcome { Error = "已取消" };
        }
        catch (HttpRequestException ex)
        {
            var status = ex.StatusCode is not null ? $"HTTP {(int)ex.StatusCode.Value}" : "网络错误";
            return new BatchOutcome { Error = status };
        }
        catch (JsonException)
        {
            return new BatchOutcome { Error = "响应格式错误" };
        }
        catch (Exception)
        {
            return new BatchOutcome { Error = "请求失败" };
        }
    }

    private static ModUpdateInfo ParseModEntry(JsonElement entry, string installedVersion)
    {
        if (TryGetProperty(entry, "errors", out var errors) &&
            errors.ValueKind == JsonValueKind.Array &&
            errors.GetArrayLength() > 0)
        {
            var messages = new List<string>();
            foreach (var error in errors.EnumerateArray())
            {
                var text = error.ValueKind == JsonValueKind.String
                    ? error.GetString()
                    : error.ToString();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    messages.Add(text!.Trim());
                }
            }

            return new ModUpdateInfo
            {
                State = ModUpdateState.Failed,
                Error = messages.Count > 0 ? string.Join("；", messages) : "接口返回错误",
            };
        }

        if (!TryGetProperty(entry, "suggestedUpdate", out var suggested) ||
            suggested.ValueKind != JsonValueKind.Object)
        {
            return new ModUpdateInfo { State = ModUpdateState.Latest };
        }

        var version = GetString(suggested, "version")?.Trim();
        var url = GetString(suggested, "url")?.Trim();
        if (string.IsNullOrEmpty(version))
        {
            return new ModUpdateInfo { State = ModUpdateState.Latest };
        }

        if (CompareVersions(version, installedVersion) <= 0)
        {
            return new ModUpdateInfo { State = ModUpdateState.Latest, LatestVersion = version };
        }

        if (string.IsNullOrEmpty(url))
        {
            // 版本更高但没有可点的地址，不当作可用更新。
            return new ModUpdateInfo { State = ModUpdateState.Latest, LatestVersion = version };
        }

        return new ModUpdateInfo
        {
            State = ModUpdateState.Available,
            LatestVersion = version,
            Url = url,
        };
    }

    private static string GetApiVersion()
    {
        try
        {
            var text = $"{Constants.ApiVersion}";
            if (!string.IsNullOrWhiteSpace(text))
            {
                return text;
            }
        }
        catch
        {
            // SMAPI 常量不可用时回落到实测版本。
        }

        return FallbackApiVersion;
    }

    /// <summary>逐段按整数比较版本号，口径与 Core 的 VersionHelper 一致（非数字段按 0，忽略 -beta 之类后缀）。</summary>
    private static int CompareVersions(string? left, string? right)
    {
        var a = ToVersionTuple(left);
        var b = ToVersionTuple(right);
        var length = Math.Max(a.Count, b.Count);
        for (var i = 0; i < length; i++)
        {
            var x = i < a.Count ? a[i] : 0;
            var y = i < b.Count ? b[i] : 0;
            if (x < y)
            {
                return -1;
            }

            if (x > y)
            {
                return 1;
            }
        }

        return 0;
    }

    private static List<int> ToVersionTuple(string? value)
    {
        var result = new List<int>();
        if (string.IsNullOrWhiteSpace(value))
        {
            result.Add(0);
            return result;
        }

        foreach (var part in value.Split(new[] { '.', '-', '+' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var index = 0;
            while (index < part.Length && char.IsDigit(part[index]))
            {
                index++;
            }

            if (index == 0)
            {
                result.Add(0);
                continue;
            }

            result.Add(int.TryParse(part.AsSpan(0, index), out var number) ? number : int.MaxValue);
        }

        if (result.Count == 0)
        {
            result.Add(0);
        }

        return result;
    }

    private static string? GetString(JsonElement element, string name)
    {
        return TryGetProperty(element, name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    private sealed class WorkItem
    {
        public string Id { get; init; } = string.Empty;

        public string Version { get; init; } = string.Empty;

        public List<string> UpdateKeys { get; init; } = new();
    }

    private sealed class BatchOutcome
    {
        public Dictionary<string, ModUpdateInfo>? Items { get; init; }

        public string? Error { get; init; }
    }

    private sealed class RequestPayload
    {
        [JsonPropertyName("Mods")]
        public List<RequestMod> Mods { get; } = new();

        [JsonPropertyName("ApiVersion")]
        public string ApiVersion { get; init; } = FallbackApiVersion;
    }

    private sealed class RequestMod
    {
        [JsonPropertyName("ID")]
        public string ID { get; init; } = string.Empty;

        [JsonPropertyName("UpdateKeys")]
        public List<string> UpdateKeys { get; init; } = new();

        [JsonPropertyName("InstalledVersion")]
        public string InstalledVersion { get; init; } = string.Empty;
    }
}
