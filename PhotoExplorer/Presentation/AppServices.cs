using Microsoft.Extensions.DependencyInjection;
using PhotoExplorer.Application;
using PhotoExplorer.Domain.Entities;
using PhotoExplorer.Domain.Services;
using PhotoExplorer.Infrastructure;
using PhotoExplorer.Presentation.Services;
using PhotoExplorer.Presentation.ViewModels;
using PhotoExplorer.Presentation.Views;

namespace PhotoExplorer.Presentation;

/// <summary>アプリで使うサービスの組み立て。Windows 版と macOS 版（PhotoExplorer.Mac）で同じファイルを使う</summary>
public static class AppServices
{
    public static ServiceProvider Build()
    {
        var services = new ServiceCollection();
        services.AddSingleton(_ => new MappingConfigProvider(MappingConfig.DefaultPath));
        services.AddSingleton<INormalizer>(sp => new Normalizer(sp.GetRequiredService<MappingConfigProvider>()));
        services.AddSingleton<IPathResolver, PathResolver>();
        services.AddSingleton<IDuplicateDetector<ImageAsset>, DuplicateDetector>();
        services.AddSingleton<IFileScanner, FileScanner>();
        services.AddSingleton<IMetadataExtractor>(_ => new ExifToolMetadataExtractor());
        services.AddSingleton<IFileOperator, FileOperator>();
        services.AddSingleton<IAssetRepository>(_ => new SqliteAssetRepository(AppPaths.AssetDatabase));
        services.AddSingleton(_ => new StatsHistoryRepository(AppPaths.HistoryDatabase));
        services.AddSingleton<IRunHistory>(sp => sp.GetRequiredService<StatsHistoryRepository>());
        services.AddSingleton(_ => new OperationJournal(AppPaths.HistoryDatabase));
        services.AddSingleton<UndoService>();
        services.AddSingleton<LibraryService>();
        services.AddSingleton<IOrganizeUseCase, OrganizeUseCase>();
        services.AddSingleton(_ => new CameraImportHistory(AppPaths.HistoryDatabase));
        services.AddSingleton<IPortableCameraAccess, PortableCameraProvider>();
        services.AddSingleton(sp => new CameraImportService(
            sp.GetRequiredService<IOrganizeUseCase>(),
            sp.GetRequiredService<OperationJournal>(),
            sp.GetRequiredService<CameraImportHistory>(),
            sp.GetRequiredService<IPortableCameraAccess>(),
            Path.Combine(AppPaths.DataDirectory, "import")));

        services.AddSingleton<MainViewModel>();
        services.AddSingleton<MainWindow>();
        return services.BuildServiceProvider();
    }
}
