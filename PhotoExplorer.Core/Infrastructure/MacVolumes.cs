using System.Diagnostics;
using System.Xml;
using System.Xml.Linq;

namespace PhotoExplorer.Infrastructure;

/// <summary>
/// macOS のボリューム一覧。.NET の DriveInfo では、カードかどうか（取り外せるメディアか）とボリューム名が分からないため、
/// /Volumes を見て、DCIM フォルダのあるものだけ diskutil で確かめる。
/// </summary>
public static class MacVolumes
{
    private const string MountRoot = "/Volumes";

    public static IEnumerable<DriveEntry> List()
    {
        foreach (var volume in new DirectoryInfo(MountRoot).EnumerateDirectories())
        {
            if (volume.LinkTarget != null) continue; // 起動ディスクは「/」へのリンク
            bool removable;
            try { removable = DriveCameraSourceProvider.FindDcim(volume.FullName) != null && IsRemovable(volume.FullName); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            yield return new DriveEntry(volume.FullName, volume.Name, removable ? DriveType.Removable : DriveType.Fixed, IsReady: true);
        }
    }

    private static bool IsRemovable(string mountPoint)
    {
        try
        {
            var psi = new ProcessStartInfo("/usr/sbin/diskutil") { RedirectStandardOutput = true, UseShellExecute = false };
            foreach (var a in new[] { "info", "-plist", mountPoint }) psi.ArgumentList.Add(a);
            using var process = Process.Start(psi)!;
            var output = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(5000))
            {
                process.Kill();
                return false;
            }
            return IsRemovableMedia(output.Result);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }

    /// <summary>diskutil info -plist の結果で、取り外せるメディア（SD カードなど）か。外付けの SSD / HDD と、開いたディスクイメージ（.dmg）は含まない</summary>
    public static bool IsRemovableMedia(string plist)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(plist), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });
            var keys = XDocument.Load(reader).Descendants("key").ToList();
            XElement? ValueOf(string key) => keys.FirstOrDefault(k => k.Value == key)?.ElementsAfterSelf().FirstOrDefault();
            // macOS はディスクイメージも「取り外せるメディア」と答える
            return ValueOf("RemovableMedia")?.Name.LocalName == "true" && ValueOf("BusProtocol")?.Value != "Disk Image";
        }
        catch (XmlException) { return false; }
    }
}
