using PhotoExplorer.Domain.Entities;
using PhotoExplorer.Domain.Enums;
using PhotoExplorer.Domain;
using PhotoExplorer.Infrastructure;

namespace PhotoExplorer.Application;

/// <summary>作業用フォルダへコピーするファイル（<paramref name="RelativePath"/> は取り込みフォルダ内の置き場所）</summary>
public sealed record WorkingCopyFile(string SourcePath, string RelativePath, long Size);

/// <summary>作業用フォルダにある、過去の取り込み 1 回分のフォルダ</summary>
public sealed record WorkingCopyFolder(string Path, string Name, DateTime CreatedAt, long Bytes);

/// <summary>
/// コピーの計画。<see cref="ExceedsLimit"/> のときは、古いものをすべて消しても上限に収まらない（実行前に確認が必要）。
/// </summary>
public sealed record WorkingCopyPlan(
    string Root,
    long LimitBytes,
    IReadOnlyList<WorkingCopyFile> Files,
    long Bytes,
    IReadOnlyList<WorkingCopyFolder> Existing,
    IReadOnlyList<WorkingCopyFolder> ToEvict)
{
    public bool ExceedsLimit => Bytes > LimitBytes;
    public long EvictBytes => ToEvict.Sum(f => f.Bytes);
    public long ExistingBytes => Existing.Sum(f => f.Bytes);
}

public sealed record WorkingCopyResult(string Folder, int Copied, long Bytes, int Failed, int Evicted, long EvictedBytes, int EvictFailed);

/// <summary>
/// RAW 現像などのために、最新の取り込みを内蔵 SSD などの「作業用フォルダ」にもコピーしておく。
/// 取り込み 1 回ごとにフォルダを作り、合計が上限を超えたら古い取り込みのフォルダから順に削除する。
/// 削除するのは、このアプリが作ったフォルダ（目印のファイルがあるもの）だけ。
/// </summary>
public sealed class WorkingCopyService
{
    /// <summary>このアプリが作ったフォルダの目印（中身は作成日時）</summary>
    public const string MarkerFileName = ".photoexplorer-working-copy";

    public const long GiB = 1L << 30;

    /// <summary>作業用フォルダの場所として使えるか。問題があれば理由を返す</summary>
    public static string? Validate(string root, string outputDirectory)
    {
        if (string.IsNullOrWhiteSpace(root)) return "作業用フォルダを指定してください。";
        string full;
        try { full = PathUtil.NormalizeDirectory(root); }
        catch { return $"作業用フォルダの指定が正しくありません: {root}"; }
        if (Path.GetPathRoot(full) is { } r && PathUtil.PathEquals(full, r))
            return "ドライブの直下ではなく、作業用のフォルダを指定してください。";
        if (!string.IsNullOrWhiteSpace(outputDirectory))
        {
            if (PathUtil.IsSameOrUnder(full, outputDirectory))
                return "作業用フォルダは保存先（ライブラリ）の外に指定してください。";
            if (PathUtil.IsSameOrUnder(outputDirectory, full))
                return "保存先（ライブラリ）を含むフォルダは作業用フォルダにできません。";
        }
        return null;
    }

    /// <summary>取り込みで新しくライブラリにコピーした写真（とサイドカー）を、ライブラリ内と同じ並びで集める</summary>
    public static IReadOnlyList<WorkingCopyFile> FilesFrom(OrganizeResult result, string outputDirectory)
    {
        var list = new List<WorkingCopyFile>();
        var seen = new HashSet<string>(PathUtil.Comparer);
        void Add(string path)
        {
            if (!seen.Add(path)) return;
            var info = new FileInfo(path);
            if (!info.Exists) return;
            var rel = Path.GetRelativePath(outputDirectory, path);
            if (rel.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(rel)) rel = info.Name;
            list.Add(new WorkingCopyFile(path, rel, info.Length));
        }

        foreach (var a in result.Assets)
        {
            if (a.Status != AssetStatus.Processed || string.IsNullOrEmpty(a.OutputPath)) continue;
            Add(a.OutputPath);
            if (a.SidecarPath != null)
                Add(OrganizeUseCase.SidecarDestination(a.SidecarPath, a.SourcePath, a.OutputPath));
        }
        return list;
    }

    /// <summary>このアプリが作った取り込みフォルダの一覧（古い順）</summary>
    public static IReadOnlyList<WorkingCopyFolder> List(string root)
    {
        var list = new List<WorkingCopyFolder>();
        if (!Directory.Exists(root)) return list;
        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            var marker = Path.Combine(dir, MarkerFileName);
            if (!File.Exists(marker)) continue; // 自分で置いたフォルダには触らない
            DateTime created;
            try
            {
                created = DateTime.TryParse(File.ReadAllText(marker).Trim(), null, System.Globalization.DateTimeStyles.RoundtripKind, out var t)
                    ? t : Directory.GetCreationTime(dir);
            }
            catch { created = Directory.GetCreationTime(dir); }
            long bytes = 0;
            try
            {
                foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories)) bytes += f.Length;
            }
            catch { }
            list.Add(new WorkingCopyFolder(dir, Path.GetFileName(dir), created, bytes));
        }
        return list.OrderBy(f => f.CreatedAt).ThenBy(f => f.Name, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// 今回の分を入れて上限に収まるよう、古い取り込みから消すものを決める。
    /// 今回の分だけで上限を超えるときは、古いものをすべて消す計画にして <see cref="WorkingCopyPlan.ExceedsLimit"/> を立てる。
    /// </summary>
    public static WorkingCopyPlan Plan(string root, long limitBytes, IReadOnlyList<WorkingCopyFile> files)
    {
        var existing = List(root);
        long bytes = files.Sum(f => f.Size);
        long total = existing.Sum(f => f.Bytes) + bytes;
        var evict = new List<WorkingCopyFolder>();
        foreach (var folder in existing)
        {
            if (total <= limitBytes) break;
            evict.Add(folder);
            total -= folder.Bytes;
        }
        return new WorkingCopyPlan(root, limitBytes, files, bytes, existing, evict);
    }

    /// <summary>古い取り込みを消してから、今回の分を新しいフォルダにコピーする</summary>
    public static async Task<WorkingCopyResult> ApplyAsync(
        WorkingCopyPlan plan, string folderName,
        IProgress<OrganizeProgress>? progress = null, IProgress<LogEntry>? log = null,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(plan.Root);

        // 空き容量が足りないなら、何も消さずにやめる
        try
        {
            var free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(plan.Root))!).AvailableFreeSpace;
            if (plan.Bytes > free + plan.EvictBytes)
                throw new IOException($"作業用フォルダのドライブの空き容量が足りません（必要 {FormatSize(plan.Bytes)} / 空き {FormatSize(free + plan.EvictBytes)}）");
        }
        catch (IOException) { throw; }
        catch { /* 空き容量を調べられない環境ではそのまま進める */ }

        // 1. 古い取り込みから削除
        int evicted = 0, evictFailed = 0;
        long evictedBytes = 0;
        foreach (var old in plan.ToEvict)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(Path.Combine(old.Path, MarkerFileName))) continue;
            try
            {
                Directory.Delete(old.Path, recursive: true);
                evicted++;
                evictedBytes += old.Bytes;
                log?.Report(LogEntry.Info($"作業用フォルダの古い取り込みを削除しました: {old.Name}（{FormatSize(old.Bytes)}）"));
            }
            catch (Exception ex)
            {
                evictFailed++;
                log?.Report(LogEntry.Warn($"作業用フォルダの古い取り込みを削除できませんでした（使用中の可能性があります）: {old.Name} - {ex.Message}"));
            }
        }

        // 2. 今回の分をコピー
        var folder = UniqueFolder(plan.Root, SafeFolderName(folderName));
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, MarkerFileName), DateTime.Now.ToString("O"), cancellationToken).ConfigureAwait(false);
        try { File.SetAttributes(Path.Combine(folder, MarkerFileName), FileAttributes.Hidden); } catch { }

        int copied = 0, failed = 0;
        long bytes = 0;
        for (int i = 0; i < plan.Files.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var f = plan.Files[i];
            progress?.Report(new OrganizeProgress(RunPhase.Transferring, plan.Files.Count, i, f.RelativePath,
                $"作業用フォルダにコピーしています... {i + 1:N0}/{plan.Files.Count:N0}", bytes));
            var dest = Path.Combine(folder, CameraImportService.SafeRelative(f.RelativePath));
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                await CopyFileAsync(f.SourcePath, dest, cancellationToken).ConfigureAwait(false);
                try { File.SetLastWriteTimeUtc(dest, File.GetLastWriteTimeUtc(f.SourcePath)); } catch { }
                copied++;
                bytes += f.Size;
            }
            catch (OperationCanceledException)
            {
                try { File.Delete(dest); } catch { }
                throw;
            }
            catch (Exception ex)
            {
                failed++;
                try { File.Delete(dest); } catch { }
                log?.Report(LogEntry.Warn($"作業用フォルダにコピーできませんでした: {f.RelativePath} - {ex.Message}"));
            }
        }
        log?.Report(LogEntry.Info($"作業用フォルダにコピーしました: {copied:N0} ファイル（{FormatSize(bytes)}） → {folder}"));
        return new WorkingCopyResult(folder, copied, bytes, failed, evicted, evictedBytes, evictFailed);
    }

    private static async Task CopyFileAsync(string source, string dest, CancellationToken ct)
    {
        const int buffer = 1 << 20;
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, buffer, useAsync: true);
        await using var output = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None, buffer, useAsync: true);
        await input.CopyToAsync(output, buffer, ct).ConfigureAwait(false);
    }

    private static string UniqueFolder(string root, string name)
    {
        var path = Path.Combine(root, name);
        for (int n = 2; Directory.Exists(path); n++) path = Path.Combine(root, $"{name}_{n}");
        return path;
    }

    private static string SafeFolderName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var s = new string(name.Select(c => invalid.Contains(c) || c is '\\' or '/' or ':' ? '_' : c).ToArray()).Trim(' ', '.');
        return s.Length == 0 ? "import" : s.Length > 80 ? s[..80] : s;
    }

    public static string FormatSize(long bytes) => bytes >= GiB
        ? $"{bytes / (double)GiB:0.0} GB"
        : $"{bytes / (double)(1 << 20):0} MB";
}
