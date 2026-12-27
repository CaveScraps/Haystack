using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Haystack.Core.IO;
using Haystack.Core.Models;

namespace Haystack.App.Services;

/// <summary>
/// Provides fast embedded RAW preview thumbnails, an LRU cache of decoded RAW bitmaps for loupe viewing,
/// and a small LRU cache of decoded luminance buffers so dragging the AF target or adjusting Halo re-scores instantaneously.
/// </summary>
public sealed class PreviewService : IDisposable
{
    private readonly ConcurrentDictionary<string, Bitmap?> _thumbnails = new(StringComparer.OrdinalIgnoreCase);

    private readonly object _loupeLock = new();
    private readonly Dictionary<string, LinkedListNode<(string Key, Bitmap Bitmap)>> _loupeCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<(string Key, Bitmap Bitmap)> _loupeOrder = new();
    private const int MaxLoupeEntries = 16;

    private readonly object _decodedLock = new();
    private readonly Dictionary<string, LinkedListNode<(string Key, DecodedImage Image)>> _decodedCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<(string Key, DecodedImage Image)> _decodedOrder = new();
    private const int MaxDecodedEntries = 6;

    private readonly RawImageLoader _rawLoader = new();

    public Bitmap? GetOrLoadThumbnail(string rawPath, int decodeWidth = 220)
    {
        if (_thumbnails.TryGetValue(rawPath, out var cached))
        {
            return cached;
        }

        var loaded = LoadEmbeddedBitmap(rawPath, decodeWidth);
        _thumbnails[rawPath] = loaded;
        return loaded;
    }

    public DecodedImage? GetOrLoadDecodedImage(PhotoAsset asset, DecodeMode mode, bool includeRgb = false)
    {
        string key = $"dec:{mode}:{asset.RawPath}";
        var cached = TryGetDecoded(key);
        if (cached is not null && (!includeRgb || cached.Rgb8 is not null))
        {
            return cached;
        }

        try
        {
            var decoded = _rawLoader.Load(asset, new DecodeOptions
            {
                Mode = mode,
                IncludeRgbBuffer = includeRgb
            });
            PutDecoded(key, decoded);
            return decoded;
        }
        catch
        {
            return null;
        }
    }

    public Bitmap? GetOrLoadDecodedRaw(PhotoAsset asset, DecodeMode mode)
    {
        string key = $"raw:{mode}:{asset.RawPath}";
        var cached = TryGetLoupe(key);
        if (cached is not null)
        {
            return cached;
        }

        var decoded = GetOrLoadDecodedImage(asset, mode, includeRgb: true);
        if (decoded?.Rgb8 is null)
        {
            return null;
        }

        var bmp = CreateBitmapFromRgb8(decoded.Width, decoded.Height, decoded.Rgb8);
        PutLoupe(key, bmp);
        return bmp;
    }

    public void Clear()
    {
        foreach (var (_, bmp) in _thumbnails)
        {
            bmp?.Dispose();
        }
        _thumbnails.Clear();

        lock (_loupeLock)
        {
            foreach (var item in _loupeOrder)
            {
                item.Bitmap.Dispose();
            }
            _loupeOrder.Clear();
            _loupeCache.Clear();
        }

        lock (_decodedLock)
        {
            _decodedOrder.Clear();
            _decodedCache.Clear();
        }
    }

    private DecodedImage? TryGetDecoded(string key)
    {
        lock (_decodedLock)
        {
            if (_decodedCache.TryGetValue(key, out var node))
            {
                _decodedOrder.Remove(node);
                _decodedOrder.AddFirst(node);
                return node.Value.Image;
            }
            return null;
        }
    }

    private void PutDecoded(string key, DecodedImage image)
    {
        lock (_decodedLock)
        {
            if (_decodedCache.TryGetValue(key, out var existing))
            {
                _decodedOrder.Remove(existing);
                _decodedCache.Remove(key);
            }

            var node = _decodedOrder.AddFirst((key, image));
            _decodedCache[key] = node;

            while (_decodedOrder.Count > MaxDecodedEntries)
            {
                var last = _decodedOrder.Last!;
                _decodedOrder.RemoveLast();
                _decodedCache.Remove(last.Value.Key);
            }
        }
    }

    private Bitmap? TryGetLoupe(string key)
    {
        lock (_loupeLock)
        {
            if (_loupeCache.TryGetValue(key, out var node))
            {
                _loupeOrder.Remove(node);
                _loupeOrder.AddFirst(node);
                return node.Value.Bitmap;
            }
            return null;
        }
    }

    private void PutLoupe(string key, Bitmap bmp)
    {
        lock (_loupeLock)
        {
            if (_loupeCache.TryGetValue(key, out var existing))
            {
                _loupeOrder.Remove(existing);
                existing.Value.Bitmap.Dispose();
                _loupeCache.Remove(key);
            }

            var node = _loupeOrder.AddFirst((key, bmp));
            _loupeCache[key] = node;

            while (_loupeOrder.Count > MaxLoupeEntries)
            {
                var last = _loupeOrder.Last!;
                _loupeOrder.RemoveLast();
                _loupeCache.Remove(last.Value.Key);
                last.Value.Bitmap.Dispose();
            }
        }
    }

    private static Bitmap? LoadEmbeddedBitmap(string rawPath, int decodeWidth)
    {
        var preview = RawPreviewExtractor.TryExtractPreview(rawPath);
        if (preview is null)
        {
            return null;
        }

        if (preview.IsJpeg)
        {
            using var ms = new MemoryStream(preview.Bytes, writable: false);
            return decodeWidth > 0
                ? Bitmap.DecodeToWidth(ms, decodeWidth)
                : new Bitmap(ms);
        }

        if (preview.Channels >= 3 && preview.Bits == 8)
        {
            return CreateBitmapFromRgb8(preview.Width, preview.Height, preview.Bytes);
        }

        return null;
    }

    private static WriteableBitmap CreateBitmapFromRgb8(int width, int height, byte[] rgb8)
    {
        var wb = new WriteableBitmap(
            new PixelSize(width, height),
            new Vector(96, 96),
            PixelFormat.Rgba8888,
            AlphaFormat.Opaque);

        using var fb = wb.Lock();
        int rowBytes = width * 4;
        var rowBuf = new byte[rowBytes];

        for (int y = 0; y < height; y++)
        {
            int srcRow = y * width * 3;
            for (int x = 0; x < width; x++)
            {
                int s = srcRow + (x * 3);
                int d = x * 4;
                rowBuf[d] = rgb8[s];
                rowBuf[d + 1] = rgb8[s + 1];
                rowBuf[d + 2] = rgb8[s + 2];
                rowBuf[d + 3] = 255;
            }
            Marshal.Copy(rowBuf, 0, fb.Address + (y * fb.RowBytes), rowBytes);
        }

        return wb;
    }

    public void Dispose() => Clear();
}
