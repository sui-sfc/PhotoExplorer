namespace PhotoExplorer.Presentation.Services;

/// <summary>ログイン時にメニューバーで起動する設定</summary>
public static class StartupRegistration
{
    public const string TrayArgument = "--tray";

    private static readonly LoginItem Item = new("com.github.sui-sfc.PhotoExplorer", TrayArgument);

    public static bool IsEnabled => Item.IsEnabled;

    /// <summary>有効・無効を切り替える。失敗したら例外</summary>
    public static void Set(bool enabled) => Item.Set(enabled);
}
