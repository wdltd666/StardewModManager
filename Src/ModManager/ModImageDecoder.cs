using System;
using SkiaSharp;

namespace ModManager;

/// <summary>
/// 把 Nexus 主图字节解码成 RGBA 像素。
/// Nexus 的图片 CDN 现在统一返回 WebP（就算 URL 结尾是 .png），而游戏的
/// Texture2D.FromStream 只认 PNG/JPEG。游戏本体自带 SkiaSharp（Windows、
/// macOS、Linux 版都随游戏分发），直接用它解码，跨平台不需要分支，
/// 也不引入任何额外依赖（SkiaSharp.dll 只在编译期引用，不进发布物）。
/// </summary>
internal static class ModImageDecoder
{
    /// <summary>RIFF....WEBP 头。</summary>
    public static bool IsWebP(byte[] bytes)
        => bytes.Length >= 12
           && bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'F'
           && bytes[8] == (byte)'W' && bytes[9] == (byte)'E' && bytes[10] == (byte)'B' && bytes[11] == (byte)'P';

    /// <summary>解码成 从上到下、每像素 4 字节 RGBA 的数组；格式不认识或损坏时返回 null。</summary>
    public static byte[]? DecodeToRgba(byte[] bytes, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (bytes.Length == 0)
        {
            return null;
        }

        try
        {
            using var bitmap = SKBitmap.Decode(bytes);
            if (bitmap is null)
            {
                return null;
            }

            var w = bitmap.Width;
            var h = bitmap.Height;
            if (w <= 0 || h <= 0 || w > 8192 || h > 8192)
            {
                return null;
            }

            // Pixels 是 un-premultiplied 的 SKColor，取一次整块数组，比逐像素 GetPixel 快
            var pixels = bitmap.Pixels;
            if (pixels is null || pixels.Length < w * h)
            {
                return null;
            }

            var result = new byte[w * h * 4];
            for (var i = 0; i < pixels.Length; i++)
            {
                var pixel = pixels[i];
                var offset = i * 4;
                result[offset] = pixel.Red;
                result[offset + 1] = pixel.Green;
                result[offset + 2] = pixel.Blue;
                result[offset + 3] = pixel.Alpha;
            }

            width = w;
            height = h;
            return result;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
