using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Media.Imaging;
using PhotoExplorer.Domain;
using PhotoExplorer.Domain.Enums;
using PhotoExplorer.Infrastructure;

namespace PhotoExplorer.Presentation.Services;

/// <summary>
/// サムネイルをバックグラウンドで読み込む。
/// ・縮小は macOS の ImageIO に任せる（JPEG・HEIC・RAW に対応し、写真の向きも直る）
/// ・一度作ったサムネイルはデータフォルダの thumbs に保存し、次回から再利用する
/// ・メモリ上には最近使ったものだけを置く（数万枚でもメモリを食いつぶさない）
/// </summary>
public static class ThumbnailLoader
{
    private const int MemoryCacheLimit = 400;

    private static readonly ConcurrentDictionary<string, Bitmap?> Memory = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentQueue<string> MemoryOrder = new();
    private static readonly SemaphoreSlim Gate = new(Math.Clamp(Environment.ProcessorCount / 2, 2, 6));

    public static string CacheDirectory => Path.Combine(AppPaths.DataDirectory, "thumbs");

    /// <summary>表示サイズに近い決まった幅に丸める（キャッシュが効くように）。Retina で粗くならないよう表示の約 2 倍にする</summary>
    public static int BucketWidth(double displayWidth) => displayWidth switch
    {
        <= 170 => 360,
        <= 260 => 520,
        _ => 720,
    };

    /// <param name="maxPixel">長い方の辺のピクセル数</param>
    public static async Task<Bitmap?> LoadAsync(string path, int maxPixel = 520)
    {
        var key = $"{maxPixel}|{path}";
        if (Memory.TryGetValue(key, out var cached)) return cached;
        if (MediaFormats.GetKind(path) == MediaKind.Video) return null;

        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Memory.TryGetValue(key, out cached)) return cached;
            var image = await Task.Run(() => LoadOrCreate(path, maxPixel)).ConfigureAwait(false);
            // 追い出した画像は、まだ画面に出ているかもしれないので Dispose せず GC に任せる
            if (Memory.TryAdd(key, image)) MemoryOrder.Enqueue(key);
            while (Memory.Count > MemoryCacheLimit && MemoryOrder.TryDequeue(out var old)) Memory.TryRemove(old, out _);
            return image;
        }
        finally { Gate.Release(); }
    }

    public static void ClearDiskCache()
    {
        Memory.Clear();
        MemoryOrder.Clear();
        if (Directory.Exists(CacheDirectory)) Directory.Delete(CacheDirectory, recursive: true);
    }

    public static long DiskCacheBytes()
    {
        try
        {
            return Directory.Exists(CacheDirectory)
                ? new DirectoryInfo(CacheDirectory).EnumerateFiles().Sum(f => f.Length)
                : 0;
        }
        catch { return 0; }
    }

    private static Bitmap? LoadOrCreate(string path, int maxPixel)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return null;

            // ファイルが変わったら別のキャッシュになるよう、パス・更新日時・サイズ・幅から名前を作る
            var id = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes($"{info.FullName}|{info.LastWriteTimeUtc.Ticks}|{info.Length}|{maxPixel}")));
            var cacheFile = Path.Combine(CacheDirectory, id + ".jpg");
            if (File.Exists(cacheFile)) return new Bitmap(cacheFile);

            Directory.CreateDirectory(CacheDirectory);
            var tmp = $"{cacheFile}.{Guid.NewGuid():N}.tmp";
            if (Create(path, tmp, maxPixel))
            {
                File.Move(tmp, cacheFile, overwrite: true);
                return new Bitmap(cacheFile);
            }
            File.Delete(tmp);

            // ImageIO のない環境（開発用の Linux）では、JPEG だけをそのまま読む
            using var stream = File.OpenRead(path);
            return Bitmap.DecodeToWidth(stream, maxPixel);
        }
        catch
        {
            return null;
        }
    }

    private static bool Create(string path, string output, int maxPixel)
    {
        // RAW は埋め込みのプレビューを使うと、現像するより桁違いに速い
        if (MediaFormats.GetKind(path) == MediaKind.Raw && EmbeddedPreviewExtractor.TryExtract(path) is { } preview)
        {
            // CR3 などは内蔵リーダーで向きを読めないので、元のファイルを macOS に読ませて確認する
            int orientation = preview.Orientation != 1 ? preview.Orientation : MacNative.ReadOrientation(path);
            if (MacNative.CreateThumbnail(preview.JpegBytes, output, maxPixel, orientation)) return true;
        }
        return MacNative.CreateThumbnail(path, output, maxPixel);
    }
}
