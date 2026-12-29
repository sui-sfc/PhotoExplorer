namespace PhotoExplorer.Domain.Entities;

/// <summary>カメラ・カードのつなぎ方</summary>
public enum CameraSourceKind
{
    /// <summary>SD カードリーダーや USB マスストレージのカメラ（ドライブ文字が付く）</summary>
    Drive,

    /// <summary>USB ケーブルで直接つないだカメラ・スマートフォン（PTP / MTP）</summary>
    PortableDevice,
}

/// <summary>
/// 写真を取り込めるカメラ・カード。
/// <see cref="MediaRoot"/> はドライブなら "E:\DCIM"、PTP / MTP なら機器内のパス（例: "\SD\DCIM"）。
/// </summary>
public sealed record CameraSource(string Id, string Name, CameraSourceKind Kind, string MediaRoot)
{
    /// <summary>画面に出す名前（例: "EOS_DIGITAL（E:）"、"Canon EOS R5（USB 接続）"）</summary>
    public string DisplayName => Kind == CameraSourceKind.Drive
        ? $"{Name}（{PathUtil.VolumeRoot(MediaRoot).TrimEnd('\\', '/')}）"
        : $"{Name}（USB 接続）";
}
