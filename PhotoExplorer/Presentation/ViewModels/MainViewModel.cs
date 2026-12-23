using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Data;
using System.Windows.Shell;
using System.Windows.Threading;
using PhotoExplorer.Application;
using PhotoExplorer.Domain;
using PhotoExplorer.Domain.Entities;
using PhotoExplorer.Domain.Enums;
using PhotoExplorer.Domain.Services;
using PhotoExplorer.Domain.ValueObjects;
using PhotoExplorer.Infrastructure;
using PhotoExplorer.Presentation.Services;

namespace PhotoExplorer.Presentation.ViewModels;

public enum LogFilter { All, HideDetails, WarningsAndErrors, ErrorsOnly }

public sealed class MainViewModel : ViewModelBase
{
    private readonly IOrganizeUseCase _useCase;
    private readonly UndoService _undo;
    private readonly StatsHistoryRepository _history;
    private readonly IPathResolver _pathResolver;
    private readonly INormalizer _normalizer;
    private readonly MappingConfigProvider _mappings;
    private readonly UserPreferences _prefs;
    private readonly CameraImportService _cameraImport;
    private readonly CameraImportHistory _cameraHistory;
    private readonly ICameraSourceProvider[] _cameraProviders;

    private readonly ConcurrentQueue<LogEntry> _pendingLog = new();
    private readonly DispatcherTimer _uiTimer;
    private readonly Stopwatch _runClock = new();
    private CancellationTokenSource? _cts;
    private RunPhase _phase;
    private DateTime _phaseStartedAt;
    private int _phaseStartDone;
    private long _phaseProcessedBytes;
    private OrganizeResult? _lastResult;

    public MainViewModel(
        IOrganizeUseCase useCase,
        UndoService undo,
        StatsHistoryRepository history,
        IPathResolver pathResolver,
        INormalizer normalizer,
        MappingConfigProvider mappings,
        LibraryService library,
        CameraImportService cameraImport,
        CameraImportHistory cameraHistory,
        IPortableCameraAccess portableCameras)
    {
        _cameraImport = cameraImport;
        _cameraHistory = cameraHistory;
        _cameraProviders = [new DriveCameraSourceProvider(), portableCameras];
        Library = new LibraryViewModel(library);
        _useCase = useCase;
        _undo = undo;
        _history = history;
        _pathResolver = pathResolver;
        _normalizer = normalizer;
        _mappings = mappings;
        _prefs = UserPreferences.Load();

        LogView = CollectionViewSource.GetDefaultView(LogEntries);
        LogView.Filter = o => o is LogEntry e && LogPasses(e);
        AssetsView = CollectionViewSource.GetDefaultView(Assets);
        AssetsView.Filter = o => o is ImageAssetViewModel a && AssetPasses(a);

        StartCommand           = new AsyncRelayCommand(StartAsync, () => !IsRunning);
        StopCommand            = new RelayCommand(Stop, () => IsRunning && !_stopRequested);
        BrowseInputCommand     = new RelayCommand(() => Browse("整理したい写真のフォルダ", v => InputDirectory = v, InputDirectory), () => !IsRunning);
        BrowseOutputCommand    = new RelayCommand(() => Browse("整理後の保存先フォルダ", v => OutputDirectory = v, OutputDirectory), () => !IsRunning);
        BrowseTrashCommand     = new RelayCommand(() => Browse("重複ファイルの退避先フォルダ", v => TrashDirectory = v, TrashDirectory), () => !IsRunning);
        BrowseExifToolCommand  = new RelayCommand(BrowseExifTool, () => !IsRunning);
        OpenOutputCommand      = new RelayCommand(() => Shell.OpenFolder(OutputDirectory), () => Directory.Exists(OutputDirectory));
        OpenInputCommand       = new RelayCommand(() => Shell.OpenFolder(InputDirectory), () => Directory.Exists(InputDirectory));
        ClearLogCommand        = new RelayCommand(() => LogEntries.Clear(), () => LogEntries.Count > 0 && !IsRunning);
        SaveLogCommand         = new RelayCommand(SaveLog, () => LogEntries.Count > 0);
        ExportCsvCommand       = new RelayCommand(ExportCsv, () => _lastResult?.Assets.Count > 0);
        OpenMappingsCommand    = new RelayCommand(OpenMappings);
        OpenDataFolderCommand  = new RelayCommand(() => Shell.OpenFolder(AppPaths.DataDirectory));
        ClearFilterCommand     = new RelayCommand(() => { FilterStartDate = null; FilterEndDate = null; MinRating = 0; });
        UndoRunCommand         = new AsyncRelayCommand(p => UndoAsync(p as RunHistoryViewModel), p => !IsRunning && p is RunHistoryViewModel { CanUndo: true });
        UndoLastRunCommand     = new AsyncRelayCommand(() => UndoAsync(LastUndoableRun), () => !IsRunning && LastUndoableRun != null);
        ClearHistoryCommand    = new RelayCommand(ClearHistory, () => !IsRunning && Statistics.History.Count > 0);
        ShowInExplorerCommand  = new RelayCommand(p => { if (PathOf(p) is { } path) Shell.ShowInExplorer(path); });
        OpenFileCommand        = new RelayCommand(p => { if (PathOf(p) is { } path) Shell.OpenWithDefaultApp(path); });
        ShowOutputInExplorerCommand = new RelayCommand(p => { if (p is ImageAssetViewModel { OutputPath: { } o }) Shell.ShowInExplorer(o); });
        KeepDuplicateCommand        = new RelayCommand(p => { if (p is DuplicateFileViewModel f) { f.Group.SetKept(f); OnPropertyChanged(nameof(DuplicateSummary)); } }, p => !IsRunning && p is DuplicateFileViewModel { CanSetKept: true });
        RecycleDuplicateCommand     = new RelayCommand(p => RecycleDuplicates(p is DuplicateFileViewModel f ? [f] : []), p => !IsRunning && p is DuplicateFileViewModel { CanRecycle: true });
        RecycleAllDuplicatesCommand = new RelayCommand(() => RecycleDuplicates(DuplicateGroups.SelectMany(g => g.Files).Where(f => f.CanRecycle).ToList()),
                                                       () => !IsRunning && DuplicateGroups.Any(g => g.Files.Any(f => f.CanRecycle)));
        InsertVariableCommand  = new RelayCommand(p => { if (p is TemplateVariable v) FolderTemplate = AppendToken(FolderTemplate, v.Token); });
        CheckExifToolCommand   = new RelayCommand(() => _ = CheckExifToolAsync());
        OpenLicenseCommand     = new RelayCommand(p =>
        {
            var path = Path.Combine(AppContext.BaseDirectory, p as string ?? "LICENSE");
            if (File.Exists(path)) Shell.OpenInNotepad(path);
            else Shell.OpenUrl("https://github.com/sui-sfc/PhotoExplorer/blob/HEAD/" + (p as string ?? "LICENSE"));
        });
        OpenExifToolSiteCommand = new RelayCommand(() => Shell.OpenUrl(ExifToolDownloadUrl));
        OpenResourcesFolderCommand = new RelayCommand(() =>
        {
            try
            {
                Directory.CreateDirectory(ResourcesDirectory);
                Shell.OpenFolder(ResourcesDirectory);
            }
            catch (Exception ex) { Dialogs.Error($"フォルダを開けませんでした:\n{ResourcesDirectory}\n\n{ex.Message}"); }
        });

        ImportFromCameraCommand    = new AsyncRelayCommand(() => PendingCamera is { } c ? ImportFromCameraAsync(c, automatic: false) : Task.CompletedTask,
                                                           () => !IsRunning && PendingCamera != null);
        DismissCameraBannerCommand = new RelayCommand(() => { CameraBannerText = ""; PendingCamera = null; SetPendingWorkingCopy(null); });
        FindCamerasCommand         = new AsyncRelayCommand(() => RefreshCamerasAsync(notify: true, forceAnnounce: true), () => !IsRunning);
        BrowseWorkingCopyCommand   = new RelayCommand(() => Browse("作業用フォルダ（内蔵 SSD など）", v => WorkingCopyDirectory = v, WorkingCopyDirectory), () => !IsRunning);
        OpenWorkingCopyCommand     = new RelayCommand(() => Shell.OpenFolder(WorkingCopyDirectory), () => Directory.Exists(WorkingCopyDirectory));
        CopyPendingWorkingCopyCommand = new AsyncRelayCommand(CopyPendingWorkingCopyAsync, () => !IsRunning && _pendingWorkingCopy != null);

        ToggleThemeCommand = new RelayCommand(() => Theme = AppTheme.IsDark ? ThemeChoice.Light : ThemeChoice.Dark);
        AppTheme.Changed += () =>
        {
            OnPropertyChanged(nameof(ThemeButtonText));
            LogView.Refresh(); // ログの文字色を引き直す
        };

        _uiTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(150) };
        _uiTimer.Tick += (_, _) => { FlushLog(); UpdateClock(); };

        Statistics.LoadHistory(_history);
        UpdateTemplatePreview();
        _ = CheckExifToolAsync();
        RefreshWorkingCopyUsage();
    }

    // ===================== 設定 =====================

    public string InputDirectory
    {
        get => _prefs.InputDirectory;
        set { if (_prefs.InputDirectory != value) { _prefs.InputDirectory = value.Trim(); Saved(); } }
    }

    public string OutputDirectory
    {
        get => _prefs.OutputDirectory;
        set { if (_prefs.OutputDirectory != value) { _prefs.OutputDirectory = value.Trim(); Saved(); UpdateTemplatePreview(); } }
    }

    public string TrashDirectory
    {
        get => _prefs.TrashDirectory;
        set { if (_prefs.TrashDirectory != value) { _prefs.TrashDirectory = value.Trim(); Saved(); } }
    }

    public string FolderTemplate
    {
        get => _prefs.FolderTemplate;
        set { if (_prefs.FolderTemplate != value) { _prefs.FolderTemplate = value; Saved(); UpdateTemplatePreview(); } }
    }

    public string FileNameTemplate
    {
        get => _prefs.FileNameTemplate;
        set { if (_prefs.FileNameTemplate != value) { _prefs.FileNameTemplate = value; Saved(); UpdateTemplatePreview(); } }
    }

    public OperationMode OperationMode
    {
        get => _prefs.Mode;
        set { if (_prefs.Mode != value) { _prefs.Mode = value; Saved(); OnPropertyChanged(nameof(StartButtonText)); } }
    }

    public IReadOnlyList<OperationMode> OperationModes { get; } = Enum.GetValues<OperationMode>();

    public int MaxParallelism
    {
        get => _prefs.MaxParallelism;
        set { var v = Math.Clamp(value, 1, 16); if (_prefs.MaxParallelism != v) { _prefs.MaxParallelism = v; Saved(); } }
    }

    public DateTime? FilterStartDate
    {
        get => _prefs.FilterStartDate;
        set { if (_prefs.FilterStartDate != value) { _prefs.FilterStartDate = value; Saved(); OnPropertyChanged(nameof(HasDateFilter)); } }
    }

    public DateTime? FilterEndDate
    {
        get => _prefs.FilterEndDate;
        set { if (_prefs.FilterEndDate != value) { _prefs.FilterEndDate = value; Saved(); OnPropertyChanged(nameof(HasDateFilter)); } }
    }

    public bool HasDateFilter => FilterStartDate.HasValue || FilterEndDate.HasValue || MinRating > 0;

    public IReadOnlyList<KeyValuePair<int, string>> MinRatingOptions { get; } =
    [
        new(0, "★ 指定なし"),
        new(1, "★1 以上"),
        new(2, "★2 以上"),
        new(3, "★3 以上"),
        new(4, "★4 以上"),
        new(5, "★5 のみ"),
    ];

    public int MinRating
    {
        get => _prefs.MinRating;
        set { var v = Math.Clamp(value, 0, 5); if (_prefs.MinRating != v) { _prefs.MinRating = v; Saved(); OnPropertyChanged(nameof(HasDateFilter)); } }
    }

    public string ExifToolPath
    {
        get => _prefs.ExifToolPath;
        set { if (_prefs.ExifToolPath != value) { _prefs.ExifToolPath = value.Trim(); Saved(); _ = CheckExifToolAsync(); } }
    }

    public bool IncludeVideos           { get => _prefs.IncludeVideos;           set { if (_prefs.IncludeVideos != value)           { _prefs.IncludeVideos = value;           Saved(); } } }
    public bool IncludeSidecars         { get => _prefs.IncludeSidecars;         set { if (_prefs.IncludeSidecars != value)         { _prefs.IncludeSidecars = value;         Saved(); } } }
    public bool VerifyCopies            { get => _prefs.VerifyCopies;            set { if (_prefs.VerifyCopies != value)            { _prefs.VerifyCopies = value;            Saved(); } } }
    public bool DetectDuplicates        { get => _prefs.DetectDuplicates;        set { if (_prefs.DetectDuplicates != value)        { _prefs.DetectDuplicates = value;        Saved(); } } }
    public bool UseMetadataCache        { get => _prefs.UseMetadataCache;        set { if (_prefs.UseMetadataCache != value)        { _prefs.UseMetadataCache = value;        Saved(); } } }
    public bool CleanEmptySourceFolders { get => _prefs.CleanEmptySourceFolders; set { if (_prefs.CleanEmptySourceFolders != value) { _prefs.CleanEmptySourceFolders = value; Saved(); } } }

    // ---- 外観と確認ダイアログ ----

    public IReadOnlyList<KeyValuePair<ThemeChoice, string>> ThemeOptions => AppTheme.Options;
    public ThemeChoice Theme
    {
        get => _prefs.Theme;
        set { if (_prefs.Theme != value) { _prefs.Theme = value; Saved(); AppTheme.Set(value); } }
    }
    public string ThemeButtonText => AppTheme.IsDark ? "ライト表示" : "ダーク表示";
    public RelayCommand ToggleThemeCommand { get; }

    public bool ConfirmBeforeCopy { get => _prefs.ConfirmBeforeCopy; set { if (_prefs.ConfirmBeforeCopy != value) { _prefs.ConfirmBeforeCopy = value; Saved(); } } }
    public bool ConfirmBeforeDestructiveOperation { get => _prefs.ConfirmBeforeDestructiveOperation; set { if (_prefs.ConfirmBeforeDestructiveOperation != value) { _prefs.ConfirmBeforeDestructiveOperation = value; Saved(); } } }
    public bool ConfirmOnExitWhileRunning { get => _prefs.ConfirmOnExitWhileRunning; set { if (_prefs.ConfirmOnExitWhileRunning != value) { _prefs.ConfirmOnExitWhileRunning = value; Saved(); } } }

    // ---- カメラからの取り込み ----

    /// <summary>カメラ（SD カード・USB 接続）がつながったら知らせる</summary>
    public bool CameraDetectEnabled
    {
        get => _prefs.CameraDetectEnabled;
        set { if (_prefs.CameraDetectEnabled != value) { _prefs.CameraDetectEnabled = value; Saved(); if (!value) { CameraBannerText = ""; PendingCamera = null; } } }
    }
    /// <summary>確認せずに自動で取り込む</summary>
    public bool CameraAutoImport { get => _prefs.CameraAutoImport; set { if (_prefs.CameraAutoImport != value) { _prefs.CameraAutoImport = value; Saved(); } } }

    /// <summary>取り込んだ写真を検証（SHA-256）してからカードから削除する</summary>
    public bool CameraDeleteAfterImport
    {
        get => _prefs.CameraDeleteAfterImport;
        set
        {
            if (_prefs.CameraDeleteAfterImport == value) return;
            if (value && !Dialogs.Confirm(
                    "取り込んだ写真を、保存先のファイルと SHA-256 で照合できたものだけカメラのカードから削除します。\n" +
                    "照合できなかった写真・対象外のファイル（動画など）はカードに残します。\n\n" +
                    "カードから削除した写真は「元に戻す」をしてもカードには戻りません（取り込んだ写真は残ります）。\n\n有効にしますか？",
                    "カードから削除", warning: true))
            {
                OnPropertyChanged();
                return;
            }
            _prefs.CameraDeleteAfterImport = value;
            Saved();
        }
    }

    // ---- 作業用フォルダ（最新の取り込みを RAW 現像用に内蔵 SSD などへ） ----

    /// <summary>カメラから取り込んだ写真を作業用フォルダにもコピーする</summary>
    public bool WorkingCopyEnabled
    {
        get => _prefs.WorkingCopyEnabled;
        set { if (_prefs.WorkingCopyEnabled != value) { _prefs.WorkingCopyEnabled = value; Saved(); RefreshWorkingCopyUsage(); } }
    }
    public string WorkingCopyDirectory
    {
        get => _prefs.WorkingCopyDirectory;
        set { var v = value.Trim(); if (_prefs.WorkingCopyDirectory != v) { _prefs.WorkingCopyDirectory = v; Saved(); RefreshWorkingCopyUsage(); } }
    }
    /// <summary>作業用フォルダの上限（GB）。超えたら古い取り込みから順に削除する</summary>
    public double WorkingCopyLimitGB
    {
        get => _prefs.WorkingCopyLimitGB;
        set
        {
            var v = double.IsFinite(value) ? Math.Clamp(Math.Round(value, 1), 1, 100_000) : 100;
            if (_prefs.WorkingCopyLimitGB != v) { _prefs.WorkingCopyLimitGB = v; Saved(); RefreshWorkingCopyUsage(); }
        }
    }
    private long WorkingCopyLimitBytes => (long)(WorkingCopyLimitGB * WorkingCopyService.GiB);

    private string _workingCopyUsageText = "";
    /// <summary>作業用フォルダの使用量（例: 使用中 42.0 GB / 上限 100.0 GB（取り込み 3 回分））</summary>
    public string WorkingCopyUsageText { get => _workingCopyUsageText; private set => SetField(ref _workingCopyUsageText, value); }

    private int _usageVersion;
    private void RefreshWorkingCopyUsage()
    {
        var root = WorkingCopyDirectory;
        var limit = WorkingCopyLimitBytes;
        var version = ++_usageVersion;
        if (!WorkingCopyEnabled || string.IsNullOrWhiteSpace(root)) { WorkingCopyUsageText = ""; return; }
        if (WorkingCopyService.Validate(root, OutputDirectory) is { } error) { WorkingCopyUsageText = error; return; }
        _ = Task.Run(() => WorkingCopyService.List(root)).ContinueWith(t =>
        {
            if (version != _usageVersion) return;
            WorkingCopyUsageText = t.IsCompletedSuccessfully
                ? $"使用中 {WorkingCopyService.FormatSize(t.Result.Sum(f => f.Bytes))} / 上限 {WorkingCopyService.FormatSize(limit)}（取り込み {t.Result.Count:N0} 回分）"
                : "";
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>ウィンドウを閉じてもタスクトレイに常駐してカメラの接続を待つ</summary>
    public bool MinimizeToTray { get => _prefs.MinimizeToTray; set { if (_prefs.MinimizeToTray != value) { _prefs.MinimizeToTray = value; Saved(); } } }

    /// <summary>Windows のサインイン時にタスクトレイで起動する</summary>
    public bool StartWithWindows
    {
        get => StartupRegistration.IsEnabled;
        set
        {
            try { StartupRegistration.Set(value); }
            catch (Exception ex) { Dialogs.Error($"スタートアップの設定を変更できませんでした:\n{ex.Message}"); }
            OnPropertyChanged();
        }
    }
    public bool AllowInPlaceMove        { get => _prefs.AllowInPlaceMove;        set { if (_prefs.AllowInPlaceMove != value)        { _prefs.AllowInPlaceMove = value;        Saved(); } } }
    public bool FastDirectMove          { get => _prefs.FastDirectMove;          set { if (_prefs.FastDirectMove != value)          { _prefs.FastDirectMove = value;          Saved(); } } }
    public bool VerboseLog              { get => _prefs.VerboseLog;              set { if (_prefs.VerboseLog != value)              { _prefs.VerboseLog = value;              Saved(); } } }

    public bool UseNoDateFolder
    {
        get => _prefs.UseNoDateFolder;
        set { if (_prefs.UseNoDateFolder != value) { _prefs.UseNoDateFolder = value; Saved(); UpdateTemplatePreview(); } }
    }

    public string NoDateFolderName
    {
        get => _prefs.NoDateFolderName;
        set { if (_prefs.NoDateFolderName != value) { _prefs.NoDateFolderName = value; Saved(); UpdateTemplatePreview(); } }
    }

    public IReadOnlyList<string> FolderPresets => TemplateVariables.FolderPresets;
    public IReadOnlyList<string> FileNamePresets => TemplateVariables.FileNamePresets;
    public IReadOnlyList<TemplateVariable> Variables => TemplateVariables.All;
    public string MappingsFilePath => MappingConfig.DefaultPath;
    public string DataDirectory => AppPaths.DataDirectory;
    public string AppVersion => BuildVersionText(typeof(MainViewModel).Assembly);

    /// <summary>
    /// 「v2.3.0 (abc1234)」のように、ビルド元のコミットも表示する（同じ版番号のビルドを見分けられるように）。
    /// コミットは SDK がビルド時に InformationalVersion へ「+コミット」として埋め込む。
    /// </summary>
    public static string BuildVersionText(System.Reflection.Assembly assembly)
    {
        var version = assembly.GetName().Version?.ToString(3) ?? "1.0.0";
        var info = System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(assembly)?.InformationalVersion;
        var plus = info?.IndexOf('+') ?? -1;
        if (info == null || plus < 0 || plus + 1 >= info.Length) return $"v{version}";
        var commit = info[(plus + 1)..];
        return $"v{version} ({(commit.Length > 7 ? commit[..7] : commit)})";
    }

    /// <summary>ウィンドウ位置などの保存用</summary>
    public UserPreferences Preferences => _prefs;

    private void Saved([System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        OnPropertyChanged(name);
        _prefs.Save();
    }

    public void SavePreferences() => _prefs.Save();

    // ===================== テンプレートのプレビュー =====================

    private string _templatePreview = "";
    private string _templateProblem = "";

    public string TemplatePreview { get => _templatePreview; private set => SetField(ref _templatePreview, value); }
    public string TemplateProblem { get => _templateProblem; private set => SetField(ref _templateProblem, value); }

    private static readonly ImageAsset PreviewAsset = new()
    {
        SourcePath = Path.Combine("C:", "DCIM", "IMG_0001.CR3"),
        FileSize = 25_000_000,
        Exif = new ExifData
        {
            DateTimeOriginal = new DateTime(2024, 7, 15, 9, 5, 42),
            Make = "Canon", Model = "Canon EOS R5", LensModel = "RF24-105mm F4 L IS USM",
            FocalLength = "50", Aperture = "4", ShutterSpeed = "0.004", ISO = "400",
            ImageWidth = 8192, ImageHeight = 5464,
            GeolocationCity = "Shibuya", GeolocationRegion = "Tokyo", GeolocationCountry = "Japan",
            GeolocationCountryCode = "JP", Rating = 4,
        },
    };

    private void UpdateTemplatePreview()
    {
        var unknown = _pathResolver.FindUnknownVariables(FolderTemplate ?? "")
            .Concat(_pathResolver.FindUnknownVariables(FileNameTemplate ?? "")).Distinct().ToList();
        TemplateProblem = unknown.Count > 0
            ? $"使えない変数があります: {string.Join(" ", unknown)}（「ヘルプ」タブに一覧があります）"
            : string.IsNullOrWhiteSpace(FolderTemplate) ? "フォルダ構成を入力してください" : "";

        try
        {
            PreviewAsset.NormalizedCamera = _normalizer.NormalizeCamera(PreviewAsset.Exif!.CameraName, PreviewAsset.Exif.CameraNameFull);
            PreviewAsset.NormalizedLens = _normalizer.NormalizeLens(PreviewAsset.Exif.LensModel);
            const string root = "■";
            var path = _pathResolver.Resolve(PreviewAsset, new PathOptions(root, FolderTemplate ?? "", FileNameTemplate ?? ""));
            var relative = path.StartsWith(root) ? path[(root.Length + 1)..] : path;
            var output = string.IsNullOrWhiteSpace(OutputDirectory) ? "<出力フォルダ>" : OutputDirectory.TrimEnd('\\', '/');
            TemplatePreview = $"例: {output}{Path.DirectorySeparatorChar}{relative}"
                + (UseNoDateFolder && !string.IsNullOrWhiteSpace(NoDateFolderName)
                    ? $"     （撮影日のないファイル → {NoDateFolderName}{Path.DirectorySeparatorChar}）" : "");
        }
        catch (Exception ex)
        {
            TemplatePreview = $"プレビューを作成できません: {ex.Message}";
        }
    }

    private static string AppendToken(string template, string token)
    {
        if (string.IsNullOrEmpty(template)) return token;
        return template.EndsWith('/') || template.EndsWith('\\') ? template + token : template + "/" + token;
    }

    // ===================== exiftool の状態 =====================

    private string _exifToolStatus = "exiftool を確認しています...";
    private bool _isExifToolOk;

    private bool _exifToolChecked;

    public string ExifToolStatus { get => _exifToolStatus; private set => SetField(ref _exifToolStatus, value); }
    public bool IsExifToolOk
    {
        get => _isExifToolOk;
        private set { if (SetField(ref _isExifToolOk, value)) OnPropertyChanged(nameof(ShowExifToolWarning)); }
    }

    /// <summary>確認が終わって exiftool が見つからなかったときだけ警告を出す</summary>
    public bool ShowExifToolWarning => _exifToolChecked && !_isExifToolOk;

    public const string ExifToolDownloadUrl = "https://exiftool.org/";
    public string ResourcesDirectory => Path.Combine(AppContext.BaseDirectory, "Resources");

    private async Task CheckExifToolAsync()
    {
        var path = ExifToolLocator.Resolve(ExifToolPath);
        ExifToolStatus = "exiftool を確認しています...";
        var version = await Task.Run(() => new ExifToolMetadataExtractor(path).GetVersion());
        IsExifToolOk = version != null;
        _exifToolChecked = true;
        OnPropertyChanged(nameof(ShowExifToolWarning));
        ExifToolStatus = version != null
            ? $"exiftool {version} を使用（{path}）"
            : $"exiftool が見つかりません（{path}）。exiftool.org から Windows 版を入手し、Resources フォルダに入れてください。";
    }

    // ===================== 実行状態 =====================

    private bool _isRunning;
    private bool _stopRequested;
    private int _progressTotal;
    private int _progressValue;
    private bool _isIndeterminate;
    private string _progressMessage = "準備ができたら「実行」を押してください。まずは DRY_RUN で結果を確認するのがおすすめです。";
    private string _currentFile = "";
    private string _elapsedText = "";
    private string _etaText = "";
    private string _throughputText = "";
    private string _statusMessage = "";

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (!SetField(ref _isRunning, value)) return;
            OnPropertiesChanged(nameof(IsIdle), nameof(TaskbarState));
        }
    }

    public bool IsIdle => !_isRunning;
    public string StartButtonText => OperationMode switch
    {
        OperationMode.Copy => "コピーを実行",
        OperationMode.Move => "移動を実行",
        _ => "DRY_RUN を実行",
    };

    public int ProgressTotal { get => _progressTotal; private set => SetField(ref _progressTotal, value); }
    public int ProgressValue { get => _progressValue; private set => SetField(ref _progressValue, value); }
    public bool IsIndeterminate
    {
        get => _isIndeterminate;
        private set { if (SetField(ref _isIndeterminate, value)) OnPropertyChanged(nameof(TaskbarState)); }
    }
    public double ProgressFraction => ProgressTotal > 0 ? Math.Clamp((double)ProgressValue / ProgressTotal, 0, 1) : 0;
    public string ProgressPercentText => IsRunning && !IsIndeterminate && ProgressTotal > 0 ? $"{ProgressFraction * 100:F0}%" : "";
    public TaskbarItemProgressState TaskbarState =>
        !IsRunning ? TaskbarItemProgressState.None
        : IsIndeterminate ? TaskbarItemProgressState.Indeterminate
        : TaskbarItemProgressState.Normal;

    public string ProgressMessage { get => _progressMessage; private set => SetField(ref _progressMessage, value); }
    public string CurrentFile     { get => _currentFile;     private set => SetField(ref _currentFile, value); }
    public string ElapsedText     { get => _elapsedText;     private set => SetField(ref _elapsedText, value); }
    public string EtaText         { get => _etaText;         private set => SetField(ref _etaText, value); }
    public string ThroughputText  { get => _throughputText;  private set => SetField(ref _throughputText, value); }
    public string StatusMessage   { get => _statusMessage;   private set => SetField(ref _statusMessage, value); }

    // ===================== 集計 =====================

    private int _sumScanned, _sumProcessed, _sumSkipped, _sumDuplicates, _sumFiltered, _sumErrors;
    private string _lastRunText = "まだ実行していません";

    public int SummaryScanned    { get => _sumScanned;    private set => SetField(ref _sumScanned, value); }
    public int SummaryProcessed  { get => _sumProcessed;  private set => SetField(ref _sumProcessed, value); }
    public int SummarySkipped    { get => _sumSkipped;    private set => SetField(ref _sumSkipped, value); }
    public int SummaryDuplicates { get => _sumDuplicates; private set => SetField(ref _sumDuplicates, value); }
    public int SummaryFiltered   { get => _sumFiltered;   private set => SetField(ref _sumFiltered, value); }
    public int SummaryErrors     { get => _sumErrors;     private set => SetField(ref _sumErrors, value); }
    public string LastRunText    { get => _lastRunText;   private set => SetField(ref _lastRunText, value); }
    public string ProcessedLabel => _lastResult?.Mode == OperationMode.DryRun ? "整理予定" : "処理済み";

    // ===================== コレクション =====================

    public RangeObservableCollection<LogEntry> LogEntries { get; } = new();
    public ICollectionView LogView { get; }
    public RangeObservableCollection<ImageAssetViewModel> Assets { get; } = new();
    public ICollectionView AssetsView { get; }
    public RangeObservableCollection<DuplicateGroupViewModel> DuplicateGroups { get; } = new();
    public StatisticsViewModel Statistics { get; } = new();
    public LibraryViewModel Library { get; }

    /// <summary>ログが追加されたとき（自動スクロール用）</summary>
    public event EventHandler? LogAppended;

    private LogFilter _logFilter = LogFilter.All;
    private string _logSearch = "";
    private bool _autoScroll = true;

    public IReadOnlyList<KeyValuePair<LogFilter, string>> LogFilters { get; } =
    [
        new(LogFilter.All, "すべて"),
        new(LogFilter.HideDetails, "詳細を隠す"),
        new(LogFilter.WarningsAndErrors, "注意とエラー"),
        new(LogFilter.ErrorsOnly, "エラーのみ"),
    ];

    public LogFilter LogFilterLevel
    {
        get => _logFilter;
        set { if (SetField(ref _logFilter, value)) LogView.Refresh(); }
    }

    public string LogSearch
    {
        get => _logSearch;
        set { if (SetField(ref _logSearch, value)) LogView.Refresh(); }
    }

    public bool AutoScroll { get => _autoScroll; set => SetField(ref _autoScroll, value); }

    private bool LogPasses(LogEntry e)
    {
        bool levelOk = _logFilter switch
        {
            LogFilter.HideDetails       => e.Level != LogLevel.Debug,
            LogFilter.WarningsAndErrors => e.Level >= LogLevel.Warning,
            LogFilter.ErrorsOnly        => e.Level == LogLevel.Error,
            _ => true,
        };
        return levelOk && (string.IsNullOrWhiteSpace(_logSearch) || e.Message.Contains(_logSearch, StringComparison.OrdinalIgnoreCase));
    }

    private StatusFilterOption _assetFilter = StatusFilterOption.All[0];
    private string _assetSearch = "";

    public IReadOnlyList<StatusFilterOption> AssetFilters => StatusFilterOption.All;

    public StatusFilterOption AssetFilter
    {
        get => _assetFilter;
        set { if (SetField(ref _assetFilter, value ?? StatusFilterOption.All[0])) RefreshAssets(); }
    }

    public string AssetSearch
    {
        get => _assetSearch;
        set { if (SetField(ref _assetSearch, value)) RefreshAssets(); }
    }

    public string AssetCountText => Assets.Count == 0
        ? "実行するとファイルごとの結果がここに表示されます"
        : $"{AssetsView.Cast<object>().Count():N0} / {Assets.Count:N0} 件を表示";

    private bool AssetPasses(ImageAssetViewModel a) =>
        _assetFilter.Predicate(a.Status) && (string.IsNullOrWhiteSpace(_assetSearch) || a.Matches(_assetSearch));

    private void RefreshAssets()
    {
        AssetsView.Refresh();
        OnPropertyChanged(nameof(AssetCountText));
    }

    public string DuplicateSummary
    {
        get
        {
            if (DuplicateGroups.Count == 0) return "";
            var extra = DuplicateGroups.Sum(g => g.Files.Count(f => !f.IsKept));
            var bytes = DuplicateGroups.Sum(g => g.WastedBytes);
            return $"{DuplicateGroups.Count:N0} グループ / 余分なファイル {extra:N0} 件（{FileSizeConverter.Format(bytes)} 削減できます）";
        }
    }

    private RunHistoryViewModel? LastUndoableRun => Statistics.History.FirstOrDefault(h => h.CanUndo);

    // ===================== コマンド =====================

    public AsyncRelayCommand StartCommand { get; }
    public RelayCommand StopCommand { get; }
    public RelayCommand BrowseInputCommand { get; }
    public RelayCommand BrowseOutputCommand { get; }
    public RelayCommand BrowseTrashCommand { get; }
    public RelayCommand BrowseExifToolCommand { get; }
    public RelayCommand OpenOutputCommand { get; }
    public RelayCommand OpenInputCommand { get; }
    public RelayCommand ClearLogCommand { get; }
    public RelayCommand SaveLogCommand { get; }
    public RelayCommand ExportCsvCommand { get; }
    public RelayCommand OpenMappingsCommand { get; }
    public RelayCommand OpenDataFolderCommand { get; }
    public RelayCommand ClearFilterCommand { get; }
    public AsyncRelayCommand UndoRunCommand { get; }
    public AsyncRelayCommand UndoLastRunCommand { get; }
    public RelayCommand ClearHistoryCommand { get; }
    public RelayCommand ShowInExplorerCommand { get; }
    public RelayCommand OpenFileCommand { get; }
    public RelayCommand ShowOutputInExplorerCommand { get; }
    public RelayCommand KeepDuplicateCommand { get; }
    public RelayCommand RecycleDuplicateCommand { get; }
    public RelayCommand RecycleAllDuplicatesCommand { get; }
    public RelayCommand InsertVariableCommand { get; }
    public RelayCommand CheckExifToolCommand { get; }
    public RelayCommand OpenLicenseCommand { get; }
    public RelayCommand OpenExifToolSiteCommand { get; }
    public RelayCommand OpenResourcesFolderCommand { get; }
    public AsyncRelayCommand ImportFromCameraCommand { get; }
    public RelayCommand DismissCameraBannerCommand { get; }
    public AsyncRelayCommand FindCamerasCommand { get; }
    public RelayCommand BrowseWorkingCopyCommand { get; }
    public RelayCommand OpenWorkingCopyCommand { get; }
    public AsyncRelayCommand CopyPendingWorkingCopyCommand { get; }

    // ===================== 実行 =====================

    private AppSettings BuildSettings() => new()
    {
        InputDirectory          = InputDirectory,
        OutputDirectory         = OutputDirectory,
        TrashDirectory          = TrashDirectory,
        FolderTemplate          = FolderTemplate,
        FileNameTemplate        = FileNameTemplate,
        Mode                    = OperationMode,
        MaxDegreeOfParallelism  = MaxParallelism,
        ExifToolPath            = ExifToolPath,
        FilterStartDate         = FilterStartDate,
        FilterEndDate           = FilterEndDate,
        MinRating               = MinRating,
        IncludeVideos           = IncludeVideos,
        IncludeSidecars         = IncludeSidecars,
        VerifyCopies            = VerifyCopies,
        DetectDuplicates        = DetectDuplicates,
        UseMetadataCache        = UseMetadataCache,
        CleanEmptySourceFolders = CleanEmptySourceFolders,
        AllowInPlaceMove        = AllowInPlaceMove,
        FastDirectMove          = FastDirectMove,
        NoDateFolderName        = UseNoDateFolder ? NoDateFolderName : "",
        VerboseLog              = VerboseLog,
    };

    private async Task StartAsync()
    {
        var settings = BuildSettings();
        var validation = SettingsValidator.Validate(settings, _pathResolver);
        if (!validation.IsValid)
        {
            Dialogs.Error("設定を確認してください:\n\n・" + string.Join("\n・", validation.Errors), "実行できません");
            return;
        }

        if (!IsExifToolOk)
        {
            await CheckExifToolAsync();
            if (!IsExifToolOk && !Dialogs.Confirm(
                    "exiftool が見つかりません。\n" +
                    "JPEG や標準 RAW は内蔵の高速リーダーで撮影日・カメラ名を読み取れますが、\n" +
                    "HEIC・CR3・動画の読み取りや GPS からの都市名変換（{city} 等）には exiftool が必要です。\n\n" +
                    $"exiftool は {ExifToolDownloadUrl} から Windows 版を入手し、次のフォルダに入れると使えます:\n{ResourcesDirectory}\n\n" +
                    "このまま続けますか？",
                    "exiftool が見つかりません", warning: true))
                return;
        }

        // 設定に注意点があるときと高速直接移動（検証を省く）のときは、設定に関係なく確認する
        bool confirm = settings.Mode switch
        {
            OperationMode.DryRun => false,
            OperationMode.Move   => ConfirmBeforeDestructiveOperation || settings.FastDirectMove || validation.Warnings.Count > 0,
            _                    => ConfirmBeforeCopy || validation.Warnings.Count > 0,
        };
        if (confirm)
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine(settings.Mode == OperationMode.Move
                ? "MOVE（移動）を実行します。入力フォルダの写真は出力フォルダへ移動し、元の場所からはなくなります。"
                : "COPY（コピー）を実行します。元の写真はそのまま残ります。");
            if (settings.Mode == OperationMode.Move && settings.FastDirectMove)
                sb.AppendLine("※「高速直接移動（検証・ディスク同期省略・自己責任）」が有効です。");
            sb.AppendLine();
            sb.AppendLine($"入力: {settings.InputDirectory}");
            sb.AppendLine($"出力: {settings.OutputDirectory}");
            sb.AppendLine($"フォルダ構成: {settings.FolderTemplate}");
            if (settings.DetectDuplicates)
                sb.AppendLine(string.IsNullOrWhiteSpace(settings.TrashDirectory)
                    ? "重複: 元の場所に残します"
                    : $"重複: {settings.TrashDirectory} へ退避します");
            foreach (var w in validation.Warnings) sb.AppendLine($"※ {w}");
            sb.AppendLine();
            sb.AppendLine("実行後でも「元に戻す」で取り消せます。続けますか？");
            if (!Dialogs.Confirm(sb.ToString(), $"{OrganizeUseCase.ModeLabel(settings.Mode)}の確認", warning: settings.Mode == OperationMode.Move))
                return;
        }

        await RunCoreAsync((progress, log, ct) => _useCase.ExecuteAsync(settings, progress, log, ct)!, validation.Warnings, showErrorDialog: true);
    }

    /// <summary>直近の実行で起きた予期しないエラー（自動取り込みの通知用）</summary>
    private string? LastError { get; set; }

    /// <summary>実行の共通部分（画面の初期化・進捗・ログ・結果の表示）。通常の実行とカメラからの取り込みで使う</summary>
    private async Task<OrganizeResult?> RunCoreAsync(
        Func<IProgress<OrganizeProgress>, IProgress<LogEntry>, CancellationToken, Task<OrganizeResult?>> run,
        IEnumerable<string> warnings, bool showErrorDialog)
    {
        LastError = null;
        LogEntries.Clear();
        Assets.Clear();
        DuplicateGroups.Clear();
        _lastResult = null;
        RefreshAssets();
        OnPropertyChanged(nameof(DuplicateSummary));
        foreach (var w in warnings) LogEntries.Add(LogEntry.Warn(w));

        _cts = new CancellationTokenSource();
        _stopRequested = false;
        IsRunning = true;
        IsIndeterminate = true;
        ProgressValue = 0;
        ProgressTotal = 0;
        CurrentFile = "";
        StatusMessage = "";
        EtaText = "";
        ThroughputText = "";
        _phaseProcessedBytes = 0;
        _runClock.Restart();
        _phase = RunPhase.Preparing;
        _phaseStartedAt = DateTime.Now;
        _uiTimer.Start();
        OnPropertiesChanged(nameof(ProgressFraction), nameof(ProgressPercentText));

        var progress = new Progress<OrganizeProgress>(OnProgress);
        // ログは 1 件ずつ UI スレッドへ送ると重いので、キューに溜めてタイマーでまとめて表示する
        var logSink = new DirectLogSink(_pendingLog);

        try
        {
            var result = await run(progress, logSink, _cts.Token);
            if (result != null) ShowResult(result);
            return result;
        }
        catch (Exception ex)
        {
            FlushLog();
            LogEntries.Add(LogEntry.Error($"予期しないエラー: {ex.Message}"));
            ProgressMessage = "エラーで停止しました";
            if (showErrorDialog) Dialogs.Error($"処理中にエラーが発生しました:\n{ex.Message}");
            LastError = ex.Message;
            return null;
        }
        finally
        {
            _uiTimer.Stop();
            FlushLog();
            _runClock.Stop();
            IsRunning = false;
            IsIndeterminate = false;
            EtaText = "";
            ThroughputText = "";
            _cts.Dispose();
            _cts = null;
            OnPropertiesChanged(nameof(ProgressFraction), nameof(ProgressPercentText));
            try { Statistics.LoadHistory(_history); } catch { }
            _ = Library.ReloadIfLoadedAsync();
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        }
    }

    // ===================== カメラからの取り込み =====================

    private readonly HashSet<string> _knownCameras = new(StringComparer.OrdinalIgnoreCase);
    private int _cameraScanning;
    private string _cameraBannerText = "";
    private CameraSource? _pendingCamera;

    /// <summary>新しいカメラを見つけたとき（タスクトレイの通知用）</summary>
    public event EventHandler<CameraSource>? CameraDetected;
    /// <summary>カメラからの取り込みが終わったとき（タスクトレイの通知用）</summary>
    public event EventHandler<CameraImportResult>? CameraImportFinished;
    /// <summary>自動取り込みができなかったとき（タスクトレイの通知用）</summary>
    public event EventHandler<string>? CameraImportFailed;

    public string CameraBannerText
    {
        get => _cameraBannerText;
        private set { if (SetField(ref _cameraBannerText, value)) OnPropertyChanged(nameof(IsCameraBannerVisible)); }
    }
    public bool IsCameraBannerVisible => _cameraBannerText.Length > 0;

    /// <summary>バナーの「取り込む」で取り込むカメラ</summary>
    public CameraSource? PendingCamera
    {
        get => _pendingCamera;
        private set
        {
            if (!SetField(ref _pendingCamera, value)) return;
            OnPropertyChanged(nameof(HasPendingCamera));
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        }
    }
    public bool HasPendingCamera => _pendingCamera != null;

    /// <summary>
    /// つながっているカメラを調べ直す（機器の接続・取り外しのたびに呼ばれる）。
    /// 新しく見つけたら知らせ、自動取り込みが有効なら取り込む。
    /// </summary>
    public async Task RefreshCamerasAsync(bool notify, bool forceAnnounce = false)
    {
        if (!CameraDetectEnabled && !forceAnnounce) return;
        if (Interlocked.Exchange(ref _cameraScanning, 1) == 1) return;
        try
        {
            var found = await Task.Run(() =>
            {
                var list = new List<CameraSource>();
                foreach (var provider in _cameraProviders)
                {
                    try { list.AddRange(provider.Discover()); } catch { /* 片方が失敗しても続ける */ }
                }
                return list;
            });

            var ids = found.Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var added = found.Where(c => !_knownCameras.Contains(c.Id)).ToList();
            _knownCameras.Clear();
            _knownCameras.UnionWith(ids);

            // 取り外されたら知らせを消す
            if (PendingCamera != null && !ids.Contains(PendingCamera.Id))
            {
                PendingCamera = null;
                if (!IsRunning) CameraBannerText = "";
            }

            var announce = forceAnnounce ? found : added;
            if (announce.Count == 0)
            {
                if (forceAnnounce) { PendingCamera = null; CameraBannerText = "カメラは見つかりませんでした（DCIM フォルダのある SD カード・USB 接続のカメラを探します）"; }
                return;
            }

            var camera = announce[0];
            PendingCamera = camera;
            CameraBannerText = announce.Count == 1
                ? $"カメラを検出しました: {camera.DisplayName}"
                : $"カメラを検出しました: {camera.DisplayName} ほか {announce.Count - 1} 台";
            if (notify) CameraDetected?.Invoke(this, camera);

            if (CameraAutoImport && !forceAnnounce && !IsRunning)
                await ImportFromCameraAsync(camera, automatic: true);
        }
        finally { Interlocked.Exchange(ref _cameraScanning, 0); }
    }

    /// <summary>カメラの写真を、いまの設定（保存先・フォルダ構成・重複検出など）で COPY して取り込む</summary>
    public async Task ImportFromCameraAsync(CameraSource camera, bool automatic)
    {
        if (IsRunning) return;

        // USB 直結は一時フォルダに落としてから整理するので、検証には存在するフォルダを渡す
        var input = camera.Kind == CameraSourceKind.Drive ? camera.MediaRoot : AppPaths.DataDirectory;
        var deleteFromCard = CameraDeleteAfterImport;
        var baseSettings = BuildSettings();
        var settings = CameraImportService.BuildImportSettings(baseSettings, input, deleteFromCard);
        var validation = SettingsValidator.Validate(settings, _pathResolver);
        if (!validation.IsValid)
        {
            var message = "カメラから取り込めません。設定を確認してください:\n\n・" + string.Join("\n・", validation.Errors);
            CameraBannerText = "カメラから取り込めません。保存先などの設定を確認してください";
            if (automatic) CameraImportFailed?.Invoke(this, message);
            else Dialogs.Error(message, "取り込めません");
            return;
        }

        CameraBannerText = $"取り込んでいます: {camera.DisplayName}";
        CameraImportResult? import = null;
        WorkingCopyResult? workingCopy = null;
        await RunCoreAsync(async (progress, log, ct) =>
        {
            import = await _cameraImport.ImportAsync(camera, baseSettings, deleteFromCard, progress, log, ct);
            if (import.Organize is { Cancelled: false } organized && WorkingCopyEnabled)
                workingCopy = await CopyToWorkingFolderAsync(organized, baseSettings.OutputDirectory, camera, automatic, progress, log, ct);
            return import.Organize;
        }, validation.Warnings, showErrorDialog: !automatic);

        if (import != null)
        {
            if (import.Organize == null) ProgressMessage = import.Summary;
            CameraBannerText = import.Summary + (workingCopy is { Copied: > 0 } w ? $" / 作業用フォルダにコピー {w.Copied:N0} ファイル" : "")
                + (_pendingWorkingCopy != null ? " / 作業用フォルダの上限を超えるためコピーを保留しました" : "");
            PendingCamera = null;
            CameraImportFinished?.Invoke(this, import);
        }
        else
        {
            CameraBannerText = $"取り込みに失敗しました: {camera.DisplayName}";
            if (automatic) CameraImportFailed?.Invoke(this, LastError ?? "取り込みに失敗しました。");
        }
    }

    // ===================== 作業用フォルダ =====================

    private (WorkingCopyPlan Plan, string Name)? _pendingWorkingCopy;

    /// <summary>上限を超えるため確認待ちの作業用コピーがある</summary>
    public bool HasPendingWorkingCopy => _pendingWorkingCopy != null;

    /// <summary>作業用コピーが上限を超えるため確認が必要になったとき（タスクトレイの通知用）</summary>
    public event EventHandler<string>? WorkingCopyNeedsConfirmation;

    private void SetPendingWorkingCopy((WorkingCopyPlan Plan, string Name)? pending)
    {
        _pendingWorkingCopy = pending;
        OnPropertyChanged(nameof(HasPendingWorkingCopy));
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>取り込みで新しく入った写真を作業用フォルダにもコピーする（失敗しても取り込み自体は成功のまま）</summary>
    private async Task<WorkingCopyResult?> CopyToWorkingFolderAsync(
        OrganizeResult organized, string outputDirectory, CameraSource camera, bool automatic,
        IProgress<OrganizeProgress> progress, IProgress<LogEntry> log, CancellationToken ct)
    {
        var root = WorkingCopyDirectory;
        if (WorkingCopyService.Validate(root, outputDirectory) is { } error)
        {
            log.Report(LogEntry.Warn($"作業用フォルダにはコピーしませんでした: {error}"));
            return null;
        }
        try
        {
            var limit = WorkingCopyLimitBytes;
            var plan = await Task.Run(() => WorkingCopyService.Plan(root, limit, WorkingCopyService.FilesFrom(organized, outputDirectory)), ct);
            if (plan.Files.Count == 0) return null;
            var name = $"{DateTime.Now:yyyy-MM-dd_HHmmss}_{camera.Name}";

            if (plan.ExceedsLimit)
            {
                if (automatic)
                {
                    // 自動取り込みでは勝手に全部消さず、確認を待つ
                    SetPendingWorkingCopy((plan, name));
                    var message = $"今回の取り込み（{WorkingCopyService.FormatSize(plan.Bytes)}）が作業用フォルダの上限（{WorkingCopyService.FormatSize(plan.LimitBytes)}）を超えるため、作業用フォルダへのコピーを保留しました。";
                    log.Report(LogEntry.Warn(message + "画面上部の「作業用フォルダにコピー」から実行できます。"));
                    WorkingCopyNeedsConfirmation?.Invoke(this, message);
                    return null;
                }
                if (!ConfirmOversizedWorkingCopy(plan))
                {
                    log.Report(LogEntry.Info("作業用フォルダにはコピーしませんでした（上限を超えるため）。"));
                    return null;
                }
            }
            return await WorkingCopyService.ApplyAsync(plan, name, progress, log, ct);
        }
        catch (OperationCanceledException)
        {
            log.Report(LogEntry.Warn("作業用フォルダへのコピーを中断しました。"));
            return null;
        }
        catch (Exception ex)
        {
            log.Report(LogEntry.Warn($"作業用フォルダにコピーできませんでした: {ex.Message}"));
            return null;
        }
        finally { RefreshWorkingCopyUsage(); }
    }

    private static bool ConfirmOversizedWorkingCopy(WorkingCopyPlan plan) => Dialogs.Confirm(
        $"今回の取り込み（{WorkingCopyService.FormatSize(plan.Bytes)}、{plan.Files.Count:N0} ファイル）は、" +
        $"作業用フォルダの上限（{WorkingCopyService.FormatSize(plan.LimitBytes)}）を超えています。\n\n" +
        (plan.ToEvict.Count > 0
            ? $"作業用フォルダにある古い取り込み {plan.ToEvict.Count:N0} 回分（{WorkingCopyService.FormatSize(plan.EvictBytes)}）をすべて削除してからコピーします。\n"
            : "") +
        "ライブラリへの取り込みは済んでいます（この確認は作業用フォルダへのコピーだけです）。\n\n上限を超えてコピーしますか？",
        "作業用フォルダの上限を超えます", warning: true);

    /// <summary>自動取り込みで保留した作業用コピーを、確認してから実行する</summary>
    private async Task CopyPendingWorkingCopyAsync()
    {
        if (_pendingWorkingCopy is not { } pending || IsRunning) return;
        var files = pending.Plan.Files.Where(f => File.Exists(f.SourcePath)).ToList();
        var plan = await Task.Run(() => WorkingCopyService.Plan(pending.Plan.Root, WorkingCopyLimitBytes, files));
        if (plan.Files.Count == 0)
        {
            SetPendingWorkingCopy(null);
            CameraBannerText = "作業用フォルダにコピーする写真が見つかりませんでした";
            return;
        }
        if (plan.ExceedsLimit && !ConfirmOversizedWorkingCopy(plan)) return;
        SetPendingWorkingCopy(null);

        _cts = new CancellationTokenSource();
        _stopRequested = false;
        IsRunning = true;
        IsIndeterminate = false;
        ProgressValue = 0;
        ProgressTotal = Math.Max(plan.Files.Count, 1);
        _phaseProcessedBytes = 0;
        _runClock.Restart();
        _phase = RunPhase.Transferring;
        _phaseStartedAt = DateTime.Now;
        _phaseStartDone = 0;
        _uiTimer.Start();
        try
        {
            var r = await WorkingCopyService.ApplyAsync(plan, pending.Name, new Progress<OrganizeProgress>(OnProgress), new DirectLogSink(_pendingLog), _cts.Token);
            ProgressMessage = $"作業用フォルダにコピーしました: {r.Copied:N0} ファイル（{WorkingCopyService.FormatSize(r.Bytes)}）";
            CameraBannerText = ProgressMessage;
        }
        catch (OperationCanceledException)
        {
            ProgressMessage = "作業用フォルダへのコピーを中断しました";
        }
        catch (Exception ex)
        {
            ProgressMessage = "作業用フォルダにコピーできませんでした";
            _pendingLog.Enqueue(LogEntry.Error($"作業用フォルダにコピーできませんでした: {ex.Message}"));
            Dialogs.Error($"作業用フォルダにコピーできませんでした:\n{ex.Message}");
        }
        finally
        {
            _uiTimer.Stop();
            FlushLog();
            _runClock.Stop();
            IsRunning = false;
            EtaText = "";
            ThroughputText = "";
            _cts.Dispose();
            _cts = null;
            OnPropertiesChanged(nameof(ProgressFraction), nameof(ProgressPercentText));
            RefreshWorkingCopyUsage();
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        }
    }

    private sealed class DirectLogSink(ConcurrentQueue<LogEntry> queue) : IProgress<LogEntry>
    {
        public void Report(LogEntry value) => queue.Enqueue(value);
    }

    private void OnProgress(OrganizeProgress p)
    {
        if (p.Phase != _phase)
        {
            _phase = p.Phase;
            _phaseStartedAt = DateTime.Now;
            _phaseStartDone = p.Done;
            _phaseProcessedBytes = p.ProcessedBytes;
        }
        else if (p.ProcessedBytes > _phaseProcessedBytes)
        {
            _phaseProcessedBytes = p.ProcessedBytes;
        }
        IsIndeterminate = p.Total == 0;
        ProgressTotal = Math.Max(p.Total, 1);
        ProgressValue = Math.Min(p.Done, ProgressTotal);
        ProgressMessage = p.Message;
        CurrentFile = p.CurrentFile;
        OnPropertiesChanged(nameof(ProgressFraction), nameof(ProgressPercentText));
    }

    private void UpdateClock()
    {
        if (!IsRunning) return;
        ElapsedText = $"経過 {OrganizeUseCase.FormatElapsed(_runClock.Elapsed)}";

        var doneInPhase = ProgressValue - _phaseStartDone;
        var spent = DateTime.Now - _phaseStartedAt;
        if (!IsIndeterminate && doneInPhase > 0 && spent.TotalSeconds > 1.0)
        {
            if (_phase == RunPhase.Transferring && _phaseProcessedBytes > 0)
            {
                double mbPerSec = _phaseProcessedBytes / (1024.0 * 1024.0) / spent.TotalSeconds;
                ThroughputText = mbPerSec >= 1 ? $"{mbPerSec:F1} MB/s" : $"{mbPerSec * 1024:F0} KB/s";
            }
            else
            {
                double filesPerSec = doneInPhase / spent.TotalSeconds;
                ThroughputText = filesPerSec >= 10 ? $"{filesPerSec:N0} 枚/秒" : $"{filesPerSec:F1} 枚/秒";
            }

            if (spent.TotalSeconds > 2 && ProgressValue < ProgressTotal)
            {
                var remaining = TimeSpan.FromSeconds(spent.TotalSeconds / doneInPhase * (ProgressTotal - ProgressValue));
                EtaText = $"この工程の残り 約{OrganizeUseCase.FormatElapsed(remaining)}";
            }
            else EtaText = "";
        }
        else
        {
            EtaText = "";
            ThroughputText = "";
        }
    }

    private void FlushLog()
    {
        if (_pendingLog.IsEmpty) return;
        var batch = new List<LogEntry>();
        while (batch.Count < 5000 && _pendingLog.TryDequeue(out var e))
            batch.Add(e);
        if (batch.Count > 0)
        {
            LogEntries.AddRange(batch);
            LogAppended?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ShowResult(OrganizeResult r)
    {
        _lastResult = r;
        SummaryScanned    = r.TotalScanned;
        SummaryProcessed  = r.TotalProcessed;
        SummarySkipped    = r.TotalSkipped;
        SummaryDuplicates = r.TotalDuplicates;
        SummaryFiltered   = r.TotalFiltered;
        SummaryErrors     = r.TotalErrors;
        OnPropertyChanged(nameof(ProcessedLabel));
        LastRunText = $"{DateTime.Now:HH:mm} の {OrganizeUseCase.ModeLabel(r.Mode)}{(r.Cancelled ? "（中断）" : "")} ・ {OrganizeUseCase.FormatElapsed(r.Elapsed)}";

        Assets.ReplaceAll(r.Assets.Select(a => new ImageAssetViewModel(a)));
        RefreshAssets();

        DuplicateGroups.ReplaceAll(r.DuplicateGroups.Select(g => new DuplicateGroupViewModel(g.GroupId, g.Files)));
        OnPropertyChanged(nameof(DuplicateSummary));

        Statistics.Update(r.Statistics);

        ProgressTotal = 1;
        ProgressValue = r.Cancelled ? 0 : 1;
        ProgressMessage = r.Log.LastOrDefault()?.Message ?? "完了しました";
        CurrentFile = "";
        StatusMessage = r.TotalErrors > 0 ? $"エラーが {r.TotalErrors:N0} 件あります。ログの「エラーのみ」で確認できます。" : "";
    }

    private void Stop()
    {
        _stopRequested = true;
        _cts?.Cancel();
        ProgressMessage = "中断しています（処理中のファイルが終わるまでお待ちください）...";
    }

    // ===================== 元に戻す =====================

    private async Task UndoAsync(RunHistoryViewModel? run)
    {
        if (run?.Record.RunId is not { } runId) return;
        if (!Dialogs.Confirm(
                $"{run.RunAt} に行った {run.Mode}（{run.Record.OperationCount:N0} 件の操作）を取り消します。\n\n" +
                "・コピーしたファイルは出力先から削除します（コピー後に変更されたものは残します）\n" +
                "・移動・退避したファイルは元の場所に戻します\n" +
                "・カメラのカードから削除した写真は、取り込んだものを残します\n\n続けますか？", "元に戻す", warning: true))
            return;

        IsRunning = true;
        IsIndeterminate = true;
        ProgressMessage = "取り消しています...";
        try
        {
            var result = await _undo.UndoAsync(runId, run.Record.OutputDirectory);
            try { _cameraHistory.ForgetRun(runId); } catch { } // カメラから取り込んだものは、次につないだときにもう一度取り込めるようにする
            LogEntries.Clear();
            foreach (var e in result.Log) LogEntries.Add(e);
            LogAppended?.Invoke(this, EventArgs.Empty);
            ProgressMessage = $"取り消し完了: 復元 {result.Restored:N0} 件 / スキップ {result.Skipped:N0} 件 / 失敗 {result.Failed:N0} 件";
            if (result.Failed > 0 || result.Skipped > 0)
                Dialogs.Info(ProgressMessage + "\n\n詳しくは「整理・取り込み」の「実行ログ」を確認してください。", "元に戻す");
        }
        finally
        {
            IsRunning = false;
            IsIndeterminate = false;
            Statistics.LoadHistory(_history);
            _ = Library.ReloadIfLoadedAsync();
        }
    }

    private void ClearHistory()
    {
        if (!Dialogs.Confirm("実行履歴と統計をすべて削除します。\n削除すると、過去の実行を「元に戻す」ことはできなくなります。\n\n続けますか？",
                "履歴の削除", warning: true))
            return;
        _history.ClearHistory();
        Statistics.LoadHistory(_history);
    }

    // ===================== 重複ファイル =====================

    private void RecycleDuplicates(IReadOnlyList<DuplicateFileViewModel> files)
    {
        if (files.Count == 0) return;
        var bytes = files.Sum(f => f.Asset.FileSize);
        var message = files.Count == 1
            ? $"このファイルを Windows のごみ箱へ送ります。\n\n{files[0].CurrentPath}\n\n（同じ内容のファイルは残ります）"
            : $"重複している {files.Count:N0} 件（{FileSizeConverter.Format(bytes)}）を Windows のごみ箱へ送ります。\n各グループで「残す」のファイルはそのまま残ります。\n\n続けますか？";
        if (ConfirmBeforeDestructiveOperation && !Dialogs.Confirm(message, "ごみ箱へ送る")) return;

        int ok = 0;
        var failed = new List<string>();
        foreach (var f in files)
        {
            try
            {
                Shell.SendToRecycleBin(f.CurrentPath);
                f.IsRemoved = true;
                ok++;
            }
            catch (Exception ex) { failed.Add($"{f.CurrentPath}: {ex.Message}"); }
        }
        StatusMessage = $"{ok:N0} 件をごみ箱へ送りました" + (failed.Count > 0 ? $"（{failed.Count} 件は失敗）" : "");
        if (failed.Count > 0) Dialogs.Error("ごみ箱へ送れなかったファイル:\n\n" + string.Join("\n", failed.Take(10)));
    }

    // ===================== その他 =====================

    private static void Browse(string title, Action<string> set, string current)
    {
        var picked = Dialogs.PickFolder(title, current);
        if (picked != null) set(picked);
    }

    private void BrowseExifTool()
    {
        var picked = Dialogs.PickFile("exiftool の実行ファイルを選択", "exiftool|exiftool*.exe|すべてのファイル|*.*", ExifToolPath);
        if (picked != null) ExifToolPath = picked;
    }

    private void SaveLog()
    {
        var path = Dialogs.SaveFile("ログを保存", "テキストファイル (*.txt)|*.txt", $"PhotoExplorer_log_{DateTime.Now:yyyyMMdd_HHmmss}.txt");
        if (path == null) return;
        try
        {
            File.WriteAllLines(path, LogEntries.Select(e => e.ToString()), new System.Text.UTF8Encoding(true));
            StatusMessage = $"ログを保存しました: {path}";
        }
        catch (Exception ex) { Dialogs.Error($"保存できませんでした:\n{ex.Message}"); }
    }

    private void ExportCsv()
    {
        if (_lastResult == null) return;
        var path = Dialogs.SaveFile("結果を CSV で保存", "CSV ファイル (*.csv)|*.csv", $"PhotoExplorer_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
        if (path == null) return;
        try
        {
            var visible = AssetsView.Cast<ImageAssetViewModel>().Select(a => a.Asset).ToList();
            CsvExporter.Write(path, visible, a => ImageAssetViewModel.StatusText(a.Status));
            StatusMessage = $"{visible.Count:N0} 件を CSV に保存しました: {path}";
        }
        catch (Exception ex) { Dialogs.Error($"保存できませんでした:\n{ex.Message}"); }
    }

    private void OpenMappings()
    {
        _ = _mappings.Current; // ファイルがなければ作成済み
        try
        {
            Shell.OpenInNotepad(MappingConfig.DefaultPath);
            StatusMessage = "名前の置き換え設定をメモ帳で開きました。保存すると次の実行から反映されます。";
        }
        catch (Exception ex) { Dialogs.Error($"メモ帳を開けませんでした:\n{ex.Message}\n\n{MappingConfig.DefaultPath}"); }
    }

    private static string? PathOf(object? p) => p switch
    {
        string s => s,
        ImageAssetViewModel a => File.Exists(a.SourcePath) ? a.SourcePath : a.OutputPath ?? a.SourcePath,
        DuplicateFileViewModel d => d.CurrentPath,
        _ => null,
    };

    /// <summary>ドラッグ＆ドロップされたフォルダを設定する</summary>
    public void SetDroppedFolder(string target, string path)
    {
        if (IsRunning) return;
        var dir = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(dir)) return;
        switch (target)
        {
            case "Input":  InputDirectory = dir; break;
            case "Output": OutputDirectory = dir; break;
            case "Trash":  TrashDirectory = dir; break;
            case "WorkingCopy": WorkingCopyDirectory = dir; break;
        }
    }
}
