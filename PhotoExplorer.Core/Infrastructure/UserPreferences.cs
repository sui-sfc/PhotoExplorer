using PhotoExplorer.Domain.Enums;

namespace PhotoExplorer.Infrastructure;

/// <summary>再起動をまたいで保持する設定（preferences.json）</summary>
public sealed class UserPreferences
{
    public static string DefaultPath => Path.Combine(AppPaths.DataDirectory, "preferences.json");

    public string InputDirectory   { get; set; } = string.Empty;
    public string OutputDirectory  { get; set; } = string.Empty;
    public string TrashDirectory   { get; set; } = string.Empty;
    public string FolderTemplate   { get; set; } = "{yyyy}/{mm}/{dd}/{camera}";
    public string FileNameTemplate { get; set; } = string.Empty;
    public OperationMode Mode      { get; set; } = OperationMode.DryRun;
    public int MaxParallelism      { get; set; } = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);
    public DateTime? FilterStartDate { get; set; }
    public DateTime? FilterEndDate   { get; set; }
    public int MinRating             { get; set; }

    public string ExifToolPath       { get; set; } = string.Empty;
    public bool IncludeVideos        { get; set; }
    public bool IncludeSidecars      { get; set; } = true;
    public bool VerifyCopies         { get; set; } = true;
    public bool DetectDuplicates     { get; set; } = true;
    public bool UseMetadataCache     { get; set; } = true;
    public bool CleanEmptySourceFolders { get; set; }
    public bool AllowInPlaceMove     { get; set; }
    public bool FastDirectMove       { get; set; }
    public bool UseNoDateFolder      { get; set; }
    public string NoDateFolderName   { get; set; } = "_NoDate";
    public bool VerboseLog           { get; set; }

    // カメラ・カードの取り込み
    /// <summary>カメラや SD カードをつないだら知らせる</summary>
    public bool CameraDetectEnabled  { get; set; } = true;
    /// <summary>知らせずにすぐ取り込む</summary>
    public bool CameraAutoImport     { get; set; }
    /// <summary>取り込み後、検証できた写真をカードから削除する</summary>
    public bool CameraDeleteAfterImport { get; set; }
    /// <summary>ウィンドウを閉じてもタスクトレイに常駐する</summary>
    public bool MinimizeToTray       { get; set; } = true;
    /// <summary>取り込んだ写真を作業用フォルダ（内蔵 SSD など）にもコピーする</summary>
    public bool WorkingCopyEnabled   { get; set; }
    public string WorkingCopyDirectory { get; set; } = "";
    /// <summary>作業用フォルダの上限（GB）。超えたら古い取り込みから削除する</summary>
    public double WorkingCopyLimitGB { get; set; } = 100;

    public double WindowLeft   { get; set; } = double.NaN;
    public double WindowTop    { get; set; } = double.NaN;
    public double WindowWidth  { get; set; } = 1180;
    public double WindowHeight { get; set; } = 900;
    public bool WindowMaximized { get; set; }
    /// <summary>最後に開いていたタブ（ライブラリ / 整理・取り込み / 統計 / 設定 / ヘルプ）。並びが違う v2.5 以前の SelectedTab とは別の名前にする</summary>
    public int MainTab         { get; set; } = 1;
    public ThemeChoice Theme   { get; set; }

    // 確認ダイアログ
    public bool ConfirmBeforeCopy { get; set; } = true;
    /// <summary>MOVE・重複のごみ箱送りの前に確認する</summary>
    public bool ConfirmBeforeDestructiveOperation { get; set; } = true;
    public bool ConfirmOnExitWhileRunning { get; set; } = true;
    /// <summary>ライブラリ右側（プレビュー）の幅</summary>
    public double LibraryPreviewWidth { get; set; } = 340;

    public static UserPreferences Load(string? path = null) => JsonSettingsFile.Load<UserPreferences>(path ?? DefaultPath);

    public bool Save(string? path = null) => JsonSettingsFile.Save(path ?? DefaultPath, this);
}
