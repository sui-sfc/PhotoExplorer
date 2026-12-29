using PhotoExplorer.Domain.Entities;
using PhotoExplorer.Infrastructure;

namespace PhotoExplorer.Presentation.Services;

/// <summary>
/// USB で直接つないだカメラ・スマートフォン（PTP / MTP）。macOS 版はまだ対応していないので、何も見つからないことにする。
/// SD カードなどディスクとして見えるものは <see cref="DriveCameraSourceProvider"/> が扱う
/// </summary>
public sealed class PortableCameraProvider : IPortableCameraAccess
{
    public IReadOnlyList<CameraSource> Discover(CancellationToken cancellationToken = default) => [];

    public IReadOnlyList<PortableMediaFile> ListFiles(CameraSource source, CancellationToken cancellationToken = default) => throw NotSupported();

    public Task DownloadAsync(CameraSource source, PortableMediaFile file, string localPath, CancellationToken cancellationToken = default) => throw NotSupported();

    public Task DeleteAsync(CameraSource source, PortableMediaFile file, CancellationToken cancellationToken = default) => throw NotSupported();

    private static NotSupportedException NotSupported() => new("macOS 版は USB で直接つないだカメラに対応していません。SD カードをお使いください。");
}
