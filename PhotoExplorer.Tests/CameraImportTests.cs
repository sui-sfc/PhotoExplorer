using PhotoExplorer.Application;
using PhotoExplorer.Domain.Entities;
using PhotoExplorer.Domain.Enums;
using PhotoExplorer.Infrastructure;

namespace PhotoExplorer.Tests;

public partial class CameraImportTests
{
    private sealed class Harness : IDisposable
    {
        public TempDir Dir { get; } = new();
        public SqliteAssetRepository Repo { get; }
        public StatsHistoryRepository History { get; }
        public OperationJournal Journal { get; }
        public CameraImportHistory ImportHistory { get; }
        public UndoService Undo { get; }
        public OrganizeUseCase UseCase { get; }
        public FakePortableCamera Portable { get; }
        public CameraImportService Service { get; }

        public Harness()
        {
            Repo = new SqliteAssetRepository(Dir["db/assets.db"]);
            History = new StatsHistoryRepository(Dir["db/history.db"]);
            Journal = new OperationJournal(Dir["db/history.db"]);
            ImportHistory = new CameraImportHistory(Dir["db/history.db"]);
            var normalizer = new Normalizer();
            UseCase = new OrganizeUseCase(
                new FileScanner(), new ExifToolMetadataExtractor(), normalizer, new PathResolver(normalizer),
                new DuplicateDetector(), new FileOperator(), Repo, Journal, History);
            Undo = new UndoService(Journal, History);
            Portable = new FakePortableCamera(Dir["camera"]);
            Service = new CameraImportService(UseCase, Journal, ImportHistory, Portable, Dir["staging"]);
        }

        public AppSettings BaseSettings() => new()
        {
            InputDirectory = Dir["somewhere-else"],
            OutputDirectory = Dir["library"],
            TrashDirectory = Dir["trash"],
            FolderTemplate = "{yyyy}/{mm}",
            Mode = OperationMode.Move,          // いつもの設定が MOVE でも、取り込みは COPY になること
            CleanEmptySourceFolders = true,
            MaxDegreeOfParallelism = 2,
            ExifToolPath = "exiftool",
        };

        public CameraSource CardSource() => new("drive:E:|EOS_DIGITAL", "EOS_DIGITAL", CameraSourceKind.Drive, Dir["card/DCIM"]);

        public void Dispose()
        {
            Repo.Dispose();
            History.Dispose();
            Journal.Dispose();
            ImportHistory.Dispose();
            Dir.Dispose();
        }
    }

    /// <summary>フォルダを PTP / MTP 機器に見立てたテスト用の実装</summary>
    private sealed class FakePortableCamera(string root) : IPortableCameraAccess
    {
        public int Downloads { get; private set; }
        public CameraSource Source { get; } = new("wpd:canon-r5", "Canon EOS R5", CameraSourceKind.PortableDevice, @"\SD\DCIM");

        private string Local(string devicePath) => Path.Combine(root, devicePath.Replace(@"\SD\DCIM\", "").Replace('\\', Path.DirectorySeparatorChar));

        public string Add(string relative, Action<string> create)
        {
            var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            create(path);
            return path;
        }

        public IReadOnlyList<CameraSource> Discover(CancellationToken cancellationToken = default) => [Source];

        public IReadOnlyList<PortableMediaFile> ListFiles(CameraSource source, CancellationToken cancellationToken = default) =>
            Directory.Exists(root)
                ? Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Select(p =>
                {
                    var rel = Path.GetRelativePath(root, p).Replace(Path.DirectorySeparatorChar, '\\');
                    var fi = new FileInfo(p);
                    return new PortableMediaFile(@"\SD\DCIM\" + rel, rel, fi.Length, fi.LastWriteTime);
                }).ToList()
                : [];

        public Task DownloadAsync(CameraSource source, PortableMediaFile file, string localPath, CancellationToken cancellationToken = default)
        {
            Downloads++;
            File.Copy(Local(file.DevicePath), localPath);
            return Task.CompletedTask;
        }

        public Task DeleteAsync(CameraSource source, PortableMediaFile file, CancellationToken cancellationToken = default)
        {
            File.Delete(Local(file.DevicePath));
            return Task.CompletedTask;
        }
    }

    private static string Jpeg(string path, int day, string extra = "")
    {
        TestImages.CreateJpeg(path, "Canon", "Canon EOS R5", new DateTime(2024, 5, day, 10, 0, 0));
        if (extra.Length > 0) File.AppendAllText(path, extra);
        return path;
    }

    [Fact]
    public void DriveProvider_FindsOnlyRemovableDrivesWithDcim()
    {
        using var t = new TempDir();
        Directory.CreateDirectory(t["card/DCIM/100CANON"]);
        Directory.CreateDirectory(t["usb/Documents"]);
        Directory.CreateDirectory(t["fixed/DCIM"]);
        Directory.CreateDirectory(t["lower/dcim"]);
        var provider = new DriveCameraSourceProvider(() =>
        [
            new DriveEntry(t["card"], "EOS_DIGITAL", DriveType.Removable, true),
            new DriveEntry(t["usb"], "USB", DriveType.Removable, true),
            new DriveEntry(t["fixed"], "Data", DriveType.Fixed, true),
            new DriveEntry(t["lower"], "", DriveType.Removable, true),
            new DriveEntry(t["notready"], "", DriveType.Removable, false),
        ]);

        var found = provider.Discover();

        Assert.Equal(2, found.Count);
        Assert.Equal("EOS_DIGITAL", found[0].Name);
        Assert.Equal(t["card/DCIM"], found[0].MediaRoot);
        Assert.Equal(CameraSourceKind.Drive, found[0].Kind);
        Assert.Equal("カード", found[1].Name); // ラベルなし
        Assert.Equal(t["lower/dcim"], found[1].MediaRoot);
    }

    [Fact]
    public void BuildImportSettings_ForcesSafeCopy()
    {
        var s = CameraImportService.BuildImportSettings(new AppSettings
        {
            Mode = OperationMode.Move, TrashDirectory = "/trash", CleanEmptySourceFolders = true,
            AllowInPlaceMove = true, FastDirectMove = true, VerifyCopies = false, OutputDirectory = "/lib",
        }, "/card/DCIM", deleteFromCard: true);

        Assert.Equal(OperationMode.Copy, s.Mode);
        Assert.Equal("/card/DCIM", s.InputDirectory);
        Assert.Equal("/lib", s.OutputDirectory);
        Assert.Equal("", s.TrashDirectory);
        Assert.False(s.CleanEmptySourceFolders);
        Assert.False(s.AllowInPlaceMove);
        Assert.False(s.FastDirectMove);
        Assert.True(s.VerifyCopies);
    }

    [ExifToolFact]
    public async Task Drive_CopiesWithoutTouchingCard_AndSecondImportSkipsEverything()
    {
        using var h = new Harness();
        var a = Jpeg(h.Dir["card/DCIM/100CANON/IMG_0001.JPG"], 1);
        var b = Jpeg(h.Dir["card/DCIM/100CANON/IMG_0002.JPG"], 2);
        File.Copy(a, h.Dir["card/DCIM/100CANON/IMG_0001_copy.JPG"]); // カード内の重複

        var r = await h.Service.ImportAsync(h.CardSource(), h.BaseSettings(), deleteFromCard: false);

        Assert.NotNull(r.Organize);
        Assert.Equal(OperationMode.Copy, r.Organize!.Mode);
        Assert.Equal(2, r.Organize.TotalProcessed);
        Assert.Equal(0, r.Organize.TotalErrors);
        Assert.True(File.Exists(h.Dir["library/2024/05/IMG_0001.JPG"]));
        Assert.True(File.Exists(h.Dir["library/2024/05/IMG_0002.JPG"]));
        // カードは何も変わらない（重複も退避しない）
        Assert.Equal(3, Directory.GetFiles(h.Dir["card/DCIM"], "*", SearchOption.AllDirectories).Length);
        Assert.False(Directory.Exists(h.Dir["trash"]));
        Assert.Equal(0, r.RemovedFromCard);

        var again = await h.Service.ImportAsync(h.CardSource(), h.BaseSettings(), deleteFromCard: false);
        Assert.Equal(0, again.Organize!.TotalProcessed);
        Assert.Equal(2, again.Organize.TotalSkipped);
        Assert.True(File.Exists(b));
    }

    [ExifToolFact]
    public async Task Drive_DeleteAfterVerify_RemovesOnlyPhotosSafelyInLibrary_AndUndoKeepsThem()
    {
        using var h = new Harness();
        var a = Jpeg(h.Dir["card/DCIM/100CANON/IMG_0001.JPG"], 1);
        var b = Jpeg(h.Dir["card/DCIM/100CANON/IMG_0002.JPG"], 2);
        var dup = h.Dir["card/DCIM/101CANON/IMG_0001.JPG"];
        Directory.CreateDirectory(Path.GetDirectoryName(dup)!);
        File.Copy(a, dup);                                  // 重複（取り込まれないのでカードに残る）
        var old = Jpeg(h.Dir["card/DCIM/100CANON/IMG_0003.JPG"], 3);
        var settings = h.BaseSettings();
        settings.FilterStartDate = new DateTime(2024, 5, 2); // 1 日の写真は絞り込みで対象外 → カードに残る

        // 2 日の写真は前回取り込み済み（出力先に同じ内容がある）→ 取り込み済みとして削除してよい
        Directory.CreateDirectory(h.Dir["library/2024/05"]);
        File.Copy(b, h.Dir["library/2024/05/IMG_0002.JPG"]);

        var r = await h.Service.ImportAsync(h.CardSource(), settings, deleteFromCard: true);

        Assert.Equal(1, r.Organize!.TotalProcessed);  // IMG_0003
        Assert.Equal(1, r.Organize.TotalSkipped);     // IMG_0002
        Assert.Equal(2, r.RemovedFromCard);
        Assert.False(File.Exists(b));
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(a));                   // 絞り込みで対象外
        Assert.True(File.Exists(dup));                 // 重複
        Assert.True(File.Exists(h.Dir["library/2024/05/IMG_0003.JPG"]));

        // カードから消したものは「元に戻す」でもライブラリから消さない
        var undo = await h.Undo.UndoAsync(r.Organize.RunId, h.Dir["library"]);
        Assert.Equal(0, undo.Restored);
        Assert.Equal(0, undo.Failed);
        Assert.True(File.Exists(h.Dir["library/2024/05/IMG_0003.JPG"]));
        Assert.Contains(undo.Log, l => l.Message.Contains("削除済みのため"));
    }

    [ExifToolFact]
    public async Task Drive_DoesNotDeleteWhenLibraryCopyDiffers()
    {
        using var h = new Harness();
        var a = Jpeg(h.Dir["card/DCIM/100CANON/IMG_0001.JPG"], 1);
        var r = await h.Service.ImportAsync(h.CardSource(), h.BaseSettings(), deleteFromCard: false);
        Assert.Equal(1, r.Organize!.TotalProcessed);

        // 取り込み後にライブラリ側が書き換えられた（同じ名前だが中身が違う）→ 次の取り込みは連番で新しくコピーする
        File.AppendAllText(h.Dir["library/2024/05/IMG_0001.JPG"], "edited");
        var r2 = await h.Service.ImportAsync(h.CardSource(), h.BaseSettings(), deleteFromCard: true);
        Assert.Equal(1, r2.Organize!.TotalProcessed);
        Assert.Equal(1, r2.RemovedFromCard);          // 連番でコピーした方と一致するので削除できる
        Assert.False(File.Exists(a));
        Assert.True(File.Exists(h.Dir["library/2024/05/IMG_0001_001.JPG"]));
    }

    [ExifToolFact]
    public async Task Portable_ImportsOnlyNewFiles_RemembersThem_AndForgetsOnUndo()
    {
        using var h = new Harness();
        h.Portable.Add("100CANON/IMG_0001.JPG", p => Jpeg(p, 1));
        h.Portable.Add("100CANON/IMG_0002.JPG", p => Jpeg(p, 2));
        h.Portable.Add("100CANON/IMG_0002.xmp", p => File.WriteAllText(p, "<x:xmpmeta/>"));
        h.Portable.Add("MISC/readme.txt", p => File.WriteAllText(p, "not a photo"));
        var src = h.Portable.Source;

        var r = await h.Service.ImportAsync(src, h.BaseSettings(), deleteFromCard: false);

        Assert.Equal(3, r.NewFiles);                   // JPEG 2 + XMP 1（txt は対象外）
        Assert.Equal(3, h.Portable.Downloads);
        Assert.Equal(2, r.Organize!.TotalProcessed);
        Assert.True(File.Exists(h.Dir["library/2024/05/IMG_0001.JPG"]));
        Assert.True(File.Exists(h.Dir["library/2024/05/IMG_0002.xmp"]));
        Assert.Empty(Directory.GetFiles(h.Dir["staging"], "*", SearchOption.AllDirectories)); // 一時フォルダは片付く
        Assert.Equal(4, h.Portable.ListFiles(src).Count); // カメラ側はそのまま

        // 2 回目: 新しいファイルだけ読み込む
        h.Portable.Add("100CANON/IMG_0003.JPG", p => Jpeg(p, 3));
        var r2 = await h.Service.ImportAsync(src, h.BaseSettings(), deleteFromCard: false);
        Assert.Equal(1, r2.NewFiles);
        Assert.Equal(4, h.Portable.Downloads);
        Assert.Equal(1, r2.Organize!.TotalProcessed);

        // 3 回目: 新しいものがなければ何もしない
        var r3 = await h.Service.ImportAsync(src, h.BaseSettings(), deleteFromCard: false);
        Assert.Null(r3.Organize);
        Assert.Contains("新しい写真はありません", r3.Summary);

        // 2 回目の取り込みを元に戻したら、次はもう一度取り込める
        await h.Undo.UndoAsync(r2.Organize.RunId, h.Dir["library"]);
        h.ImportHistory.ForgetRun(r2.Organize.RunId);
        var r4 = await h.Service.ImportAsync(src, h.BaseSettings(), deleteFromCard: false);
        Assert.Equal(1, r4.NewFiles);
        Assert.Equal(1, r4.Organize!.TotalProcessed);
    }

    [ExifToolFact]
    public async Task Portable_DeleteAfterVerify_RemovesFromDevice()
    {
        using var h = new Harness();
        h.Portable.Add("100CANON/IMG_0001.JPG", p => Jpeg(p, 1));
        h.Portable.Add("100CANON/IMG_0001.xmp", p => File.WriteAllText(p, "<x:xmpmeta/>"));
        h.Portable.Add("100CANON/MVI_0002.MP4", p => File.WriteAllText(p, "video")); // 動画は対象外（設定でオフ）

        var r = await h.Service.ImportAsync(h.Portable.Source, h.BaseSettings(), deleteFromCard: true);

        Assert.Equal(1, r.Organize!.TotalProcessed);
        Assert.Equal(1, r.RemovedFromCard);
        var left = h.Portable.ListFiles(h.Portable.Source).Select(f => f.RelativePath).ToList();
        Assert.Equal([@"100CANON\MVI_0002.MP4"], left);  // 写真と XMP は消え、対象外の動画は残る
        Assert.True(File.Exists(h.Dir["library/2024/05/IMG_0001.JPG"]));
        Assert.True(File.Exists(h.Dir["library/2024/05/IMG_0001.xmp"]));
    }

    [Fact]
    public void SafeRelative_StaysInsideStagingFolder()
    {
        Assert.Equal(Path.Combine("100CANON", "IMG_0001.JPG"), CameraImportService.SafeRelative(@"100CANON\IMG_0001.JPG"));
        Assert.Equal(Path.Combine("x", "evil.jpg"), CameraImportService.SafeRelative(@"..\..\x\evil.jpg"));
        Assert.Equal("file", CameraImportService.SafeRelative(@"..\.."));
    }
}
