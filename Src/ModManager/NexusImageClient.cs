using System.Net.Http;
using System.Text;
using System.Text.Json;
using ModManager.Core;

namespace ModManager;

/// <summary>
/// Nexus Mods 主图查询与下载（GraphQL v2，免 API key）。
/// 方法不抛异常，失败/无图一律返回 null。
/// </summary>
public static class NexusImageClient
{
    private const string GraphQlUrl = "https://api.nexusmods.com/v2/graphql";
    private const int StardewGameId = 1303;
    private const int MaxImageBytes = 10 * 1024 * 1024;
    private const string UserAgent = "ModManager/2.0.0";
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);
    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
        return client;
    }

    /// <summary>等价于 ModLinks.GetNexusId(mod)。</summary>
    public static string? GetNexusId(ModRecord mod) => ModLinks.GetNexusId(mod);

    /// <summary>查主图 URL；超时 5 秒；失败/无图/无 id 返回 null，不抛异常。</summary>
    public static async Task<string?> GetPictureUrlAsync(string nexusModId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(nexusModId))
        {
            return null;
        }

        if (!int.TryParse(nexusModId.Trim(), out var modId) || modId <= 0)
        {
            return null;
        }

        try
        {
            var query = $"query {{ mod(gameId: {StardewGameId}, modId: {modId}) {{ pictureUrl }} }}";
            var body = JsonSerializer.Serialize(new { query });

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            linked.CancelAfter(RequestTimeout);

            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await Http.PostAsync(GraphQlUrl, content, linked.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(linked.Token).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: linked.Token).ConfigureAwait(false);
            var root = document.RootElement;
            if (!TryGetProperty(root, "data", out var data) || data.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (!TryGetProperty(data, "mod", out var mod) || mod.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (!TryGetProperty(mod, "pictureUrl", out var urlElement) || urlElement.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            var url = urlElement.GetString()?.Trim();
            return string.IsNullOrEmpty(url) ? null : url;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>下载图片字节；超时 5 秒；体积上限 10 MB（超出返回 null）；失败返回 null，不抛异常。</summary>
    public static async Task<byte[]?> DownloadImageAsync(string url, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        var trimmed = url.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            return null;
        }

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            return null;
        }

        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            linked.CancelAfter(RequestTimeout);

            using var request = new HttpRequestMessage(HttpMethod.Get, trimmed);
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            if (response.Content.Headers.ContentLength is long length && length > MaxImageBytes)
            {
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(linked.Token).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            while (true)
            {
                var read = await stream.ReadAsync(chunk, 0, chunk.Length, linked.Token).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                if (buffer.Length + read > MaxImageBytes)
                {
                    return null;
                }

                buffer.Write(chunk, 0, read);
            }

            return buffer.Length == 0 ? null : buffer.ToArray();
        }
        catch
        {
            return null;
        }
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
}
