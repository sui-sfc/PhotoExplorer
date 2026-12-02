using PhotoExplorer.Domain;
using PhotoExplorer.Domain.Entities;
using PhotoExplorer.Domain.Enums;
using PhotoExplorer.Infrastructure;

namespace PhotoExplorer.Application;

/// <summary>カメラ・カードからの取り込み結果</summary>
/// <param name="Organize">整理（COPY）の結果。新しい写真がなく実行しなかったときは null</param>
/// <param name="NewFiles">取り込み対象になった新しいファイルの数（USB 直結のみ。ドライブは整理結果を参照）</param>
/// <param name="RemovedFromCard">検証できてカードから削除したファイルの数</param>
/// <param name="KeptOnCard">削除を指定したが、検証できずカードに残したファイルの数</param>
public sealed record CameraImportResult(
    CameraSource Source,
    OrganizeResult? Organize,
    int NewFiles,
    int RemovedFromCard,
    int KeptOnCard,
    IReadOnlyList<LogEntry> Log)
{
    public int Imported => Organize == null ? 0 : Organize.TotalProcessed;

    /// <summary>通知やログに出す 1 行の要約</summary>
    public string Summary
    {
        get
        {
            if (Organize == null) return $"{Source.DisplayName}: 新しい写真はありません";
            if (Organize.Cancelled) return $"{Source.DisplayName}: 取り込みを中断しました（{Organize.TotalProcessed:N0} 枚コピー済み）";
            var parts = new List<string> { $"{Organize.TotalProcessed:N0} 枚を取り込みました" };
            if (Organize.TotalSkipped > 0) parts.Add($"取り込み済み {Organize.TotalSkipped:N0} 枚");
            if (RemovedFromCard > 0) parts.Add($"カードから削除 {RemovedFromCard:N0} 枚");
            if (KeptOnCard > 0) parts.Add($"カードに残した {KeptOnCard:N0} 枚");
            if (Organize.TotalErrors > 0) parts.Add($"エラー {Organize.TotalErrors:N0} 件");
            return $"{Source.DisplayName}: " + string.Join(" / ", parts);
        }
    }
}

/// <summary>
/// カメラ・カードから写真を取り込む。
/// ・ドライブ（SD カード等）は DCIM フォルダを入力にして、いつもの整理処理を COPY で実行する
/// ・USB 直結（PTP / MTP）はまだ取り込んでいないファイルだけを一時フォルダへ読み込んでから COPY する
/// ・「カードから削除」を指定したときは、出力先のファイルと中身が一致すると確認できたものだけを削除する
/// </summary>
public sealed class CameraImportService
{
    private readonly IOrganizeUseCase _useCase;
    private readonly OperationJournal _journal;
    private readonly CameraImportHistory _history;
    private readonly IPortableCameraAccess? _portable;
    private readonly string _stagingRoot;

    public CameraImportService(IOrganizeUseCase useCase, OperationJournal journal, CameraImportHistory history,
        IPortableCameraAccess? portable, string stagingRoot)
    {
        _useCase = useCase;
        _journal = journal;
        _history = history;
        _portable = portable;
        _stagingRoot = stagingRoot;
    }

    /// <summary>
    /// 取り込み用の設定。いつもの設定（出力先・フォルダ構成・フィルタなど）をもとに、
    /// カードを傷めないよう COPY 固定・重複の退避なし・空フォルダ削除なしにする。
    /// </summary>
    public static AppSettings BuildImportSettings(AppSettings baseSettings, string inputDirectory, bool deleteFromCard)
    {
        var s = baseSettings.Clone();
        s.InputDirectory = inputDirectory;
        s.Mode = OperationMode.Copy;
        s.TrashDirectory = string.Empty;          // 重複をカードから退避フォルダへ移動しない
        s.CleanEmptySourceFolders = false;
        s.AllowInPlaceMove = false;
        s.FastDirectMove = false;
        if (deleteFromCard) s.VerifyCopies = true; // 消す前提なら必ず検証する
        return s;
    }

    public async Task<CameraImportResult> ImportAsync(
        CameraSource source,
        AppSettings baseSettings,
        bool deleteFromCard,
        IProgress<OrganizeProgress>? progress = null,
        IProgress<LogEntry>? log = null,
        CancellationToken cancellationToken = default)
    {
        var entries = new List<LogEntry>();
        void Log(LogEntry e) { entries.Add(e); log?.Report(e); }

        Log(LogEntry.Info($"カメラから取り込みます: {source.DisplayName}"));
        return source.Kind == CameraSourceKind.Drive
            ? await ImportFromDriveAsync(source, baseSettings, deleteFromCard, progress, log, Log, entries, cancellationToken).ConfigureAwait(false)
            : await ImportFromPortableAsync(source, baseSettings, deleteFromCard, progress, log, Log, entries, cancellationToken).ConfigureAwait(false);
    }

    // ---------------- ドライブ（SD カード・USB マスストレージ） ----------------

    private async Task<CameraImportResult> ImportFromDriveAsync(
        CameraSource source, AppSettings baseSettings, bool deleteFromCard,
        IProgress<OrganizeProgress>? progress, IProgress<LogEntry>? log, Action<LogEntry> Log, List<LogEntry> entries,
        CancellationToken ct)
    {
        if (!Directory.Exists(source.MediaRoot))
            throw new IOException($"カードが見つかりません（取り出された可能性があります）: {source.MediaRoot}");

        var settings = BuildImportSettings(baseSettings, source.MediaRoot, deleteFromCard);
        var result = await _useCase.ExecuteAsync(settings, progress, log, ct).ConfigureAwait(false);

        int removed = 0, kept = 0;
        if (deleteFromCard && !result.Cancelled)
        {
            (removed, kept) = await RemoveVerifiedAsync(result, Log,
                (a, _) => { File.Delete(a.SourcePath); return Task.CompletedTask; },
                sidecar => { File.Delete(sidecar); return Task.CompletedTask; },
                ct).ConfigureAwait(false);
        }
        return new CameraImportResult(source, result, result.TotalScanned, removed, kept, entries);
    }

    // ---------------- USB 直結（PTP / MTP） ----------------

    private async Task<CameraImportResult> ImportFromPortableAsync(
        CameraSource source, AppSettings baseSettings, bool deleteFromCard,
        IProgress<OrganizeProgress>? progress, IProgress<LogEntry>? log, Action<LogEntry> Log, List<LogEntry> entries,
        CancellationToken ct)
    {
        if (_portable == null) throw new InvalidOperationException("USB 接続のカメラには対応していません。");

        progress?.Report(new OrganizeProgress(RunPhase.Preparing, 0, 0, "", "カメラの写真を確認しています..."));
        var all = await Task.Run(() => _portable.ListFiles(source, ct), ct).ConfigureAwait(false);
        var imported = _history.LoadImported(source.Id);
        var targets = all
            .Where(f => IsTarget(f.RelativePath, baseSettings))
            .Where(f => !imported.Contains((f.DevicePath, f.Size)))
            .ToList();

        if (targets.Count == 0)
        {
            Log(LogEntry.Info($"新しい写真はありません（カメラ内 {all.Count:N0} ファイル、取り込み済み {imported.Count:N0} ファイル）"));
            progress?.Report(new OrganizeProgress(RunPhase.Completed, 1, 1, "", "新しい写真はありません"));
            return new CameraImportResult(source, null, 0, 0, 0, entries);
        }

        var staging = Path.Combine(_stagingRoot, SafeName(source.Id), DateTime.Now.ToString("yyyyMMdd_HHmmss_fff"));
        Directory.CreateDirectory(staging);
        try
        {
            // 1. まだ取り込んでいないファイルを一時フォルダへ読み込む
            Log(LogEntry.Info($"新しいファイル {targets.Count:N0} 件をカメラから読み込みます"));
            var byLocal = new Dictionary<string, PortableMediaFile>(PathUtil.Comparer);
            long bytes = 0;
            for (int i = 0; i < targets.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var f = targets[i];
                var local = Path.Combine(staging, SafeRelative(f.RelativePath));
                progress?.Report(new OrganizeProgress(RunPhase.Preparing, targets.Count, i, f.RelativePath,
                    $"カメラから読み込んでいます... {i + 1:N0}/{targets.Count:N0}", bytes));
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(local)!);
                    await _portable.DownloadAsync(source, f, local, ct).ConfigureAwait(false);
                    var len = new FileInfo(local).Length;
                    if (f.Size > 0 && len != f.Size)
                        throw new IOException($"読み込んだサイズが一致しません（カメラ {f.Size:N0} / PC {len:N0} バイト）");
                    if (f.Modified is { } m)
                        try { File.SetLastWriteTime(local, m); } catch { }
                    byLocal[local] = f;
                    bytes += len;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    try { File.Delete(local); } catch { }
                    Log(LogEntry.Warn($"カメラから読み込めませんでした: {f.RelativePath} - {ex.Message}"));
                }
            }

            // 2. 一時フォルダからいつもの整理処理で COPY する
            var settings = BuildImportSettings(baseSettings, staging, deleteFromCard);
            var result = await _useCase.ExecuteAsync(settings, progress, log, ct).ConfigureAwait(false);

            // 3. 取り込めたファイルを覚える（次回はカメラから読み込まない）
            var done = new List<PortableMediaFile>();
            foreach (var a in result.Assets.Where(IsSafelyInLibrary))
            {
                if (byLocal.TryGetValue(a.SourcePath, out var f)) done.Add(f);
                if (a.SidecarPath != null && byLocal.TryGetValue(a.SidecarPath, out var sc)) done.Add(sc);
            }
            if (done.Count > 0) _history.Record(source.Id, result.RunId, done);

            // 4. 検証できたものだけカメラから削除する
            int removed = 0, kept = 0;
            if (deleteFromCard && !result.Cancelled)
            {
                (removed, kept) = await RemoveVerifiedAsync(result, Log,
                    (a, token) => byLocal.TryGetValue(a.SourcePath, out var f) ? _portable.DeleteAsync(source, f, token) : throw new IOException("カメラ内のファイルが見つかりません"),
                    sidecar => byLocal.TryGetValue(sidecar, out var f) ? _portable.DeleteAsync(source, f, ct) : Task.CompletedTask,
                    ct).ConfigureAwait(false);
            }
            return new CameraImportResult(source, result, targets.Count, removed, kept, entries);
        }
        finally
        {
            try { Directory.Delete(staging, recursive: true); } catch { }
        }
    }

    // ---------------- カードからの削除 ----------------

    /// <summary>出力先に同じ内容のファイルがある（今回コピーした、または前から同じものがあった）</summary>
    private static bool IsSafelyInLibrary(ImageAsset a) =>
        a.Status is AssetStatus.Processed or AssetStatus.Skipped && !string.IsNullOrEmpty(a.OutputPath);

    /// <summary>
    /// 出力先のファイルと中身（SHA-256）が一致すると確認できたものだけを取り込み元から削除する。
    /// 削除したコピー操作は「元に戻す」で消さないようジャーナルに印を付ける。
    /// </summary>
    private async Task<(int Removed, int Kept)> RemoveVerifiedAsync(
        OrganizeResult result, Action<LogEntry> Log,
        Func<ImageAsset, CancellationToken, Task> deleteMain, Func<string, Task> deleteSidecar,
        CancellationToken ct)
    {
        int removed = 0, kept = 0;
        foreach (var a in result.Assets)
        {
            ct.ThrowIfCancellationRequested();
            if (a.Status is AssetStatus.Filtered) continue; // 絞り込みで対象外にしたものは触らない
            if (!IsSafelyInLibrary(a))
            {
                kept++;
                continue;
            }
            try
            {
                if (!await SameContentAsync(a.SourcePath, a.OutputPath!, ct).ConfigureAwait(false))
                {
                    kept++;
                    Log(LogEntry.Warn($"出力先と中身が一致しないためカードに残しました: {a.FileName}"));
                    continue;
                }
                await deleteMain(a, ct).ConfigureAwait(false);
                removed++;
                if (a.Status == AssetStatus.Processed) _journal.MarkSourceRemoved(result.RunId, a.SourcePath);

                if (a.SidecarPath != null && File.Exists(a.SidecarPath))
                {
                    var dest = OrganizeUseCase.SidecarDestination(a.SidecarPath, a.SourcePath, a.OutputPath!);
                    if (File.Exists(dest) && await SameContentAsync(a.SidecarPath, dest, ct).ConfigureAwait(false))
                    {
                        await deleteSidecar(a.SidecarPath).ConfigureAwait(false);
                        _journal.MarkSourceRemoved(result.RunId, a.SidecarPath);
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                kept++;
                Log(LogEntry.Warn($"カードから削除できませんでした: {a.FileName} - {ex.Message}"));
            }
        }
        if (removed > 0 || kept > 0)
            Log(LogEntry.Info($"カードから削除: {removed:N0} 枚（検証済み） / カードに残した: {kept:N0} 枚"));
        return (removed, kept);
    }

    private static async Task<bool> SameContentAsync(string a, string b, CancellationToken ct)
    {
        if (!File.Exists(a) || !File.Exists(b)) return false;
        if (new FileInfo(a).Length != new FileInfo(b).Length) return false;
        var ha = await FileHasher.ComputeFullAsync(a, ct).ConfigureAwait(false);
        var hb = await FileHasher.ComputeFullAsync(b, ct).ConfigureAwait(false);
        return string.Equals(ha, hb, StringComparison.OrdinalIgnoreCase);
    }

    // ---------------- 補助 ----------------

    private static bool IsTarget(string relativePath, AppSettings s)
    {
        var ext = Path.GetExtension(relativePath);
        if (s.IncludeSidecars && ext.Equals(".xmp", StringComparison.OrdinalIgnoreCase)) return true;
        return MediaFormats.IsSupportedExtension(ext, s.IncludeVideos);
    }

    private static string SafeName(string s)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = s.Select(c => invalid.Contains(c) || c is ':' or '\\' or '/' ? '_' : c).ToArray();
        var name = new string(chars).Trim('_', ' ', '.');
        return name.Length > 60 ? name[..60] : name.Length == 0 ? "camera" : name;
    }

    /// <summary>機器内の相対パスを一時フォルダ内の安全な相対パスにする（".." などで外へ出ないように）</summary>
    internal static string SafeRelative(string relativePath)
    {
        var parts = relativePath.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(p => p != "." && p != "..")
            .Select(p => string.Concat(p.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)))
            .Where(p => p.Length > 0)
            .ToArray();
        return parts.Length == 0 ? "file" : Path.Combine(parts);
    }
}
