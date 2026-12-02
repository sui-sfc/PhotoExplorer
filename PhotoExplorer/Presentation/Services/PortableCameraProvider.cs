using System.Collections.Concurrent;
using MediaDevices;
using PhotoExplorer.Domain.Entities;
using PhotoExplorer.Infrastructure;

namespace PhotoExplorer.Presentation.Services;

/// <summary>
/// USB ケーブルで直接つないだカメラ・スマートフォン（PTP / MTP）を
/// Windows Portable Devices 経由で探し、DCIM の写真を読み書きする。
/// USB マスストレージ（ドライブ文字が付くもの）は <see cref="DriveCameraSourceProvider"/> が扱うので除外する。
/// </summary>
public sealed class PortableCameraProvider : IPortableCameraAccess
{
    // 同じ機器への同時アクセスを避ける
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> DeviceLocks = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<CameraSource> Discover(CancellationToken cancellationToken = default)
    {
        var list = new List<CameraSource>();
        IEnumerable<MediaDevice> devices;
        try { devices = MediaDeviceManager.Instance.GetDevices() ?? []; }
        catch { return list; }

        foreach (var device in devices)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (device.DeviceType is DeviceType.MediaPlayer or DeviceType.AudioRecorder) continue;
                var gate = Lock(device.DeviceId);
                gate.Wait(cancellationToken);
                try
                {
                    device.Connect();
                    try
                    {
                        // マスストレージはドライブとして扱う
                        if (device.Protocol?.StartsWith("MSC", StringComparison.OrdinalIgnoreCase) == true) continue;

                        var name = Clean(device.FriendlyName) ?? Clean(device.Model) ?? Clean(device.Description) ?? "カメラ";
                        foreach (var dcim in FindDcimFolders(device))
                        {
                            var storage = dcim.TrimEnd('\\');
                            list.Add(new CameraSource($"wpd:{device.DeviceId}|{storage}", name, CameraSourceKind.PortableDevice, storage));
                        }
                    }
                    finally { try { device.Disconnect(); } catch { } }
                }
                finally { gate.Release(); }
            }
            catch (OperationCanceledException) { throw; }
            catch { /* 応答しない機器は飛ばす */ }
        }
        return list;
    }

    public IReadOnlyList<PortableMediaFile> ListFiles(CameraSource source, CancellationToken cancellationToken = default) =>
        WithDevice(source, cancellationToken, device =>
        {
            var root = source.MediaRoot.TrimEnd('\\');
            var files = new List<PortableMediaFile>();
            var dir = device.GetDirectoryInfo(root);
            foreach (var f in dir.EnumerateFiles("*", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var full = f.FullName;
                var rel = full.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase) ? full[(root.Length + 1)..] : f.Name;
                DateTime? modified = f.LastWriteTime ?? f.DateAuthored ?? f.CreationTime;
                files.Add(new PortableMediaFile(full, rel, (long)f.Length, modified));
            }
            return files;
        });

    public Task DownloadAsync(CameraSource source, PortableMediaFile file, string localPath, CancellationToken cancellationToken = default) =>
        Task.Run(() => WithDevice(source, cancellationToken, device =>
        {
            using (var output = new FileStream(localPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20))
                device.DownloadFile(file.DevicePath, output);
            return 0;
        }), cancellationToken);

    public Task DeleteAsync(CameraSource source, PortableMediaFile file, CancellationToken cancellationToken = default) =>
        Task.Run(() => WithDevice(source, cancellationToken, device =>
        {
            if (device.FileExists(file.DevicePath)) device.DeleteFile(file.DevicePath);
            return 0;
        }), cancellationToken);

    // ---------------- 補助 ----------------

    private static SemaphoreSlim Lock(string deviceId) => DeviceLocks.GetOrAdd(deviceId, _ => new SemaphoreSlim(1, 1));

    private static string DeviceIdOf(CameraSource source)
    {
        var id = source.Id.StartsWith("wpd:", StringComparison.Ordinal) ? source.Id[4..] : source.Id;
        var bar = id.LastIndexOf('|');
        return bar >= 0 ? id[..bar] : id;
    }

    private static T WithDevice<T>(CameraSource source, CancellationToken ct, Func<MediaDevice, T> action)
    {
        var deviceId = DeviceIdOf(source);
        var device = MediaDeviceManager.Instance.GetDevices()?
            .FirstOrDefault(d => string.Equals(d.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
            ?? throw new IOException($"カメラが見つかりません（取り外された可能性があります）: {source.DisplayName}");
        var gate = Lock(deviceId);
        gate.Wait(ct);
        try
        {
            device.Connect();
            try { return action(device); }
            finally { try { device.Disconnect(); } catch { } }
        }
        finally { gate.Release(); }
    }

    /// <summary>各ストレージ直下（とその 1 段下）の DCIM フォルダ</summary>
    private static IEnumerable<string> FindDcimFolders(MediaDevice device)
    {
        var roots = new List<string>();
        try
        {
            foreach (var drive in device.GetDrives() ?? [])
                if (drive?.RootDirectory?.FullName is { } r) roots.Add(r);
        }
        catch { }
        if (roots.Count == 0)
        {
            // ストレージ情報を返さない機器はルート直下を見る
            try { roots.AddRange(device.EnumerateDirectories(@"\")); } catch { }
        }

        var found = new List<string>();
        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var dcim = device.EnumerateDirectories(root)
                    .FirstOrDefault(d => string.Equals(LastSegment(d), "DCIM", StringComparison.OrdinalIgnoreCase));
                if (dcim != null) found.Add(dcim);
            }
            catch { }
        }
        return found;
    }

    private static string LastSegment(string path) => path.TrimEnd('\\').Split('\\').LastOrDefault() ?? path;

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
