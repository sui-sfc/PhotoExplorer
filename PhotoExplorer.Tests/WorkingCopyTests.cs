using PhotoExplorer.Application;

namespace PhotoExplorer.Tests;

/// <summary>作業用フォルダ（最新の取り込みを内蔵 SSD などに置いておく）のテスト</summary>
public partial class CameraImportTests
{
    private static string OldImport(TempDir t, string name, DateTime created, int bytes)
    {
        var dir = t[$"work/{name}"];
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, WorkingCopyService.MarkerFileName), created.ToString("O"));
        File.WriteAllBytes(Path.Combine(dir, "IMG.CR3"), new byte[bytes]);
        return dir;
    }

    private static long MarkerSize(TempDir t, string name) => new FileInfo(Path.Combine(t[$"work/{name}"], WorkingCopyService.MarkerFileName)).Length;

    [Fact]
    public void WorkingCopy_Plan_EvictsOldestUntilWithinLimit()
    {
        using var t = new TempDir();
        OldImport(t, "b", new DateTime(2024, 5, 2), 300);
        OldImport(t, "a", new DateTime(2024, 5, 1), 300);
        OldImport(t, "c", new DateTime(2024, 5, 3), 300);
        Directory.CreateDirectory(t["work/mine"]);                 // 自分で置いたフォルダ（目印なし）は数えず、消さない
        File.WriteAllBytes(t["work/mine/edit.tif"], new byte[5000]);
        long overhead = MarkerSize(t, "a") + MarkerSize(t, "b") + MarkerSize(t, "c");

        var files = new[] { new WorkingCopyFile("x", "2024/05/IMG_0001.CR3", 400) };
        var plan = WorkingCopyService.Plan(t["work"], 1000 + overhead, files);

        Assert.False(plan.ExceedsLimit);
        Assert.Equal(3, plan.Existing.Count);
        Assert.Equal(["a"], plan.ToEvict.Select(f => f.Name));   // 古いものから、収まるまで
        Assert.Equal(400, plan.Bytes);
    }

    [Fact]
    public void WorkingCopy_Plan_SingleImportOverLimit_NeedsConfirmationAndEvictsAll()
    {
        using var t = new TempDir();
        OldImport(t, "a", new DateTime(2024, 5, 1), 100);
        OldImport(t, "b", new DateTime(2024, 5, 2), 100);

        var plan = WorkingCopyService.Plan(t["work"], 1000, [new WorkingCopyFile("x", "big.CR3", 1500)]);

        Assert.True(plan.ExceedsLimit);
        Assert.Equal(["a", "b"], plan.ToEvict.Select(f => f.Name));
    }

    [Fact]
    public async Task WorkingCopy_CopiesNewImportsAndRemovesOldOnes()
    {
        using var h = new Harness();
        Jpeg(h.Dir["card/DCIM/100CANON/IMG_0001.JPG"], 1);
        Jpeg(h.Dir["card/DCIM/100CANON/IMG_0002.JPG"], 2);
        File.WriteAllText(h.Dir["card/DCIM/100CANON/IMG_0002.xmp"], "<x:xmpmeta/>");
        Jpeg(h.Dir["library/2024/05/IMG_0003.JPG"], 3); // 前から library にあるだけのもの（今回の取り込みではない）
        Jpeg(h.Dir["card/DCIM/100CANON/IMG_0003.JPG"], 3);

        var r = await h.Service.ImportAsync(h.CardSource(), h.BaseSettings(), deleteFromCard: false);
        var files = WorkingCopyService.FilesFrom(r.Organize!, h.Dir["library"]);

        // 今回新しく入ったものだけ（スキップしたものは入れない）。サイドカーも一緒
        Assert.Equal(
            new[] { "IMG_0001.JPG", "IMG_0002.JPG", "IMG_0002.xmp" },
            files.Select(f => Path.GetFileName(f.RelativePath)).OrderBy(n => n, StringComparer.Ordinal));
        Assert.All(files, f => Assert.StartsWith(Path.Combine("2024", "05"), f.RelativePath));

        var old = OldImport(h.Dir, "2024-01-01_000000_old", new DateTime(2024, 1, 1), 10_000_000);
        var plan = WorkingCopyService.Plan(h.Dir["work"], 5_000_000, files);
        Assert.False(plan.ExceedsLimit);
        Assert.Single(plan.ToEvict);

        var result = await WorkingCopyService.ApplyAsync(plan, "2024-05-03_120000_EOS:DIGITAL");

        Assert.Equal(3, result.Copied);
        Assert.Equal(1, result.Evicted);
        Assert.False(Directory.Exists(old));
        Assert.Equal("2024-05-03_120000_EOS_DIGITAL", Path.GetFileName(result.Folder));
        Assert.True(File.Exists(Path.Combine(result.Folder, "2024", "05", "IMG_0001.JPG")));
        Assert.True(File.Exists(Path.Combine(result.Folder, "2024", "05", "IMG_0002.xmp")));
        Assert.True(File.Exists(Path.Combine(result.Folder, WorkingCopyService.MarkerFileName)));
        Assert.True(File.Exists(h.Dir["library/2024/05/IMG_0001.JPG"]));  // ライブラリはそのまま

        // 次の取り込みからは今回のフォルダが「古い取り込み」として数えられる
        var listed = Assert.Single(WorkingCopyService.List(h.Dir["work"]));
        Assert.Equal(result.Folder, listed.Path);
    }

    [Fact]
    public void WorkingCopy_Validate_RejectsLibraryAndDriveRoot()
    {
        using var t = new TempDir();
        Assert.NotNull(WorkingCopyService.Validate("", t["library"]));
        Assert.NotNull(WorkingCopyService.Validate(t["library/work"], t["library"]));
        Assert.NotNull(WorkingCopyService.Validate(t.Path, t["library"]));
        Assert.NotNull(WorkingCopyService.Validate(Path.GetPathRoot(t.Path)!, t["library"]));
        Assert.Null(WorkingCopyService.Validate(t["work"], t["library"]));
    }
}
