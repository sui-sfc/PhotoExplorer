using PhotoExplorer.Domain.Entities;

namespace PhotoExplorer.Infrastructure;

/// <summary>つながっているカメラ・カードを探す</summary>
public interface ICameraSourceProvider
{
    IReadOnlyList<CameraSource> Discover(CancellationToken cancellationToken = default);
}

/// <summary>PTP / MTP 機器内の 1 ファイル</summary>
/// <param name="DevicePath">機器内のフルパス</param>
/// <param name="RelativePath">DCIM からの相対パス（取り込み時の一時フォルダでの置き場所）</param>
public sealed record PortableMediaFile(string DevicePath, string RelativePath, long Size, DateTime? Modified);

/// <summary>USB 直結（PTP / MTP）のカメラの読み書き。Windows では Windows Portable Devices で実装する</summary>
public interface IPortableCameraAccess : ICameraSourceProvider
{
    /// <summary>DCIM 以下のファイルを列挙する</summary>
    IReadOnlyList<PortableMediaFile> ListFiles(CameraSource source, CancellationToken cancellationToken = default);

    /// <summary>機器内のファイルを PC へコピーする</summary>
    Task DownloadAsync(CameraSource source, PortableMediaFile file, string localPath, CancellationToken cancellationToken = default);

    /// <summary>機器内のファイルを削除する</summary>
    Task DeleteAsync(CameraSource source, PortableMediaFile file, CancellationToken cancellationToken = default);
}

/// <summary>ドライブ情報（テストで差し替えられるようにする）</summary>
public sealed record DriveEntry(string RootPath, string VolumeLabel, DriveType Type, bool IsReady);

/// <summary>
/// SD カードリーダーや USB マスストレージのカメラを探す。
/// リムーバブルドライブのうち、直下に DCIM フォルダがあるものをカメラのカードとみなす。
/// </summary>
public sealed class DriveCameraSourceProvider : ICameraSourceProvider
{
    private readonly Func<IEnumerable<DriveEntry>> _drives;

    public DriveCameraSourceProvider(Func<IEnumerable<DriveEntry>>? drives = null) =>
        _drives = drives ?? SystemDrives;

    public IReadOnlyList<CameraSource> Discover(CancellationToken cancellationToken = default)
    {
        var list = new List<CameraSource>();
        IEnumerable<DriveEntry> drives;
        try { drives = _drives().ToList(); }
        catch { return list; }

        foreach (var d in drives)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (d.Type != DriveType.Removable || !d.IsReady) continue;
            try
            {
                var dcim = FindDcim(d.RootPath);
                if (dcim == null) continue;
                var root = d.RootPath.TrimEnd('\\', '/');
                var name = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "カード" : d.VolumeLabel.Trim();
                list.Add(new CameraSource("drive:" + root.ToUpperInvariant() + "|" + name, name, CameraSourceKind.Drive, dcim));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return list;
    }

    /// <summary>ドライブ直下の DCIM フォルダ（大文字小文字は問わない）</summary>
    internal static string? FindDcim(string root)
    {
        if (!Directory.Exists(root)) return null;
        return Directory.EnumerateDirectories(root)
            .FirstOrDefault(d => string.Equals(Path.GetFileName(d), "DCIM", StringComparison.OrdinalIgnoreCase));
    }

    private static IEnumerable<DriveEntry> SystemDrives() =>
        OperatingSystem.IsMacOS() ? MacVolumes.List() : DotNetDrives();

    private static IEnumerable<DriveEntry> DotNetDrives()
    {
        foreach (var d in DriveInfo.GetDrives())
        {
            bool ready;
            string label = "";
            try
            {
                ready = d.IsReady;
                if (ready) label = d.VolumeLabel;
            }
            catch { ready = false; }
            yield return new DriveEntry(d.RootDirectory.FullName, label, d.DriveType, ready);
        }
    }
}
