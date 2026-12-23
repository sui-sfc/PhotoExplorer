using PhotoExplorer.Domain.Entities;

namespace PhotoExplorer.Infrastructure;

/// <summary>写真（XMP サイドカー付き・撮影日時ありを優先して残す）の重複検出</summary>
public sealed class DuplicateDetector : DuplicateDetectorBase<ImageAsset>
{
    protected override int MediaPenalty(ImageAsset asset)
    {
        int p = 0;
        if (asset.SidecarPath == null) p += 2; // Lightroom 等の XMP サイドカー付きを優先して残す
        if (!asset.HasExifDate) p += 1;
        return p;
    }
}
