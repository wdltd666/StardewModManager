using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ModManager.Core;
using StardewValley;

namespace ModManager;

/// <summary>
/// 选中模组的 Nexus 主图：会话内按 Nexus ID 缓存下载结果（失败也缓存，避免每次重绘重复请求），
/// 下载在后台跑，字节只在绘制帧的主线程上变成 Texture2D。
/// 同时最多保留一张纹理；切换选中或关闭菜单都会 dispose。
/// </summary>
internal sealed class ModScreenshotCache : IDisposable
{
    // 两步下载（取图地址 + 下图片）本身各有 5 秒超时；这里再多等一会儿，防止任务卡死一直转圈
    private const long GiveUpAfterMs = 12000;

    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _cts = new();
    private string? _currentId;
    private Texture2D? _currentTexture;
    private bool _disposed;

    private sealed class Entry
    {
        public long StartedAt;
        public Task<string?>? UrlTask;
        public Task<byte[]?>? BytesTask;
        public byte[]? Bytes;
        public bool Failed;
    }

    /// <summary>每帧在主线程调一次：把后台下载完的结果收进缓存（不创建纹理）。</summary>
    public void Update()
    {
        if (_disposed)
        {
            return;
        }

        foreach (var entry in _entries.Values)
        {
            if (entry.Failed)
            {
                continue;
            }

            if (Environment.TickCount64 - entry.StartedAt > GiveUpAfterMs)
            {
                entry.Failed = true;
                entry.Bytes = null;
                continue;
            }

            if (entry.UrlTask is null || !entry.UrlTask.IsCompleted)
            {
                continue;
            }

            if (entry.UrlTask.Status != TaskStatus.RanToCompletion || string.IsNullOrWhiteSpace(entry.UrlTask.Result))
            {
                entry.Failed = true;
                continue;
            }

            if (entry.BytesTask is null)
            {
                var url = entry.UrlTask.Result!;
                var token = _cts.Token;
                entry.BytesTask = Safe(() => NexusImageClient.DownloadImageAsync(url, token));
                continue;
            }

            if (!entry.BytesTask.IsCompleted)
            {
                continue;
            }

            if (entry.BytesTask.Status != TaskStatus.RanToCompletion || entry.BytesTask.Result is not { Length: > 0 })
            {
                entry.Failed = true;
                entry.Bytes = null;
                continue;
            }

            entry.Bytes = entry.BytesTask.Result;
        }
    }

    /// <summary>给当前选中的模组取（必要时在主线程创建）纹理；拿不到返回 null。</summary>
    public Texture2D? TextureFor(ModRecord? mod)
    {
        if (_disposed)
        {
            return null;
        }

        var id = NexusIdOf(mod);
        if (id is null)
        {
            ReleaseTexture();
            _currentId = null;
            return null;
        }

        Start(id);

        if (!string.Equals(_currentId, id, StringComparison.OrdinalIgnoreCase))
        {
            // 切换选中：只留一张纹理，旧的立刻释放
            ReleaseTexture();
            _currentId = id;
        }

        if (_currentTexture is null && _entries.TryGetValue(id, out var entry) && entry.Bytes is { Length: > 0 })
        {
            try
            {
                _currentTexture = DecodeTexture(Game1.graphics.GraphicsDevice, entry.Bytes);
                if (_currentTexture is null)
                {
                    // 格式认不出来（比如 Windows 上的 WebP）：按失败缓存，别每一帧都重试解码
                    entry.Failed = true;
                    entry.Bytes = null;
                }
            }
            catch (Exception)
            {
                entry.Failed = true;
                entry.Bytes = null;
                _currentTexture = null;
            }
        }

        return _currentTexture;
    }

    /// <summary>把下载到的图片字节变成纹理：普通 PNG/JPEG 走游戏自带解码，WebP 走系统 ImageIO（macOS）。</summary>
    private static Texture2D? DecodeTexture(GraphicsDevice device, byte[] bytes)
    {
        if (ModImageDecoder.IsWebP(bytes))
        {
            var rgba = ModImageDecoder.DecodeToRgba(bytes, out var width, out var height);
            if (rgba is null || width <= 0 || height <= 0 || rgba.Length < width * height * 4)
            {
                return null;
            }

            var colors = new Color[width * height];
            for (var i = 0; i < colors.Length; i++)
            {
                var p = i * 4;
                colors[i] = new Color(rgba[p], rgba[p + 1], rgba[p + 2], rgba[p + 3]);
            }

            var texture = new Texture2D(device, width, height);
            texture.SetData(colors);
            return texture;
        }

        using var stream = new MemoryStream(bytes);
        return Texture2D.FromStream(device, stream);
    }

    /// <summary>这张图是否还在下载中（界面显示「正在加载截图…」）。</summary>
    public bool IsLoading(ModRecord? mod)
    {
        if (_disposed)
        {
            return false;
        }

        var id = NexusIdOf(mod);
        if (id is null)
        {
            return false;
        }

        Start(id);
        return _entries.TryGetValue(id, out var entry) && !entry.Failed && entry.Bytes is null;
    }

    private static string? NexusIdOf(ModRecord? mod)
    {
        if (mod is null)
        {
            return null;
        }

        try
        {
            var id = NexusImageClient.GetNexusId(mod);
            return string.IsNullOrWhiteSpace(id) ? null : id;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void Start(string id)
    {
        if (_entries.ContainsKey(id))
        {
            return;
        }

        var token = _cts.Token;
        var entry = new Entry { StartedAt = Environment.TickCount64 };
        _entries[id] = entry;
        entry.UrlTask = Safe(() => NexusImageClient.GetPictureUrlAsync(id, token));
    }

    private static Task<T?> Safe<T>(Func<Task<T?>> factory)
    {
        try
        {
            return factory();
        }
        catch (Exception)
        {
            return Task.FromResult<T?>(default);
        }
    }

    private void ReleaseTexture()
    {
        if (_currentTexture is null)
        {
            return;
        }

        try
        {
            _currentTexture.Dispose();
        }
        catch (Exception)
        {
            // 纹理已失效之类的情况不用管，菜单马上关闭了
        }

        _currentTexture = null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ReleaseTexture();
        _currentId = null;

        try
        {
            _cts.Cancel();
        }
        catch (Exception)
        {
            // 忽略
        }

        _cts.Dispose();
        _entries.Clear();
    }
}
