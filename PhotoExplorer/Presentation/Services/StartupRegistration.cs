using Microsoft.Win32;

namespace PhotoExplorer.Presentation.Services;

/// <summary>Windows のサインイン時にタスクトレイで起動する設定（HKCU\...\Run）</summary>
public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "PhotoExplorer";
    public const string TrayArgument = "--tray";

    public static bool IsEnabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                return key?.GetValue(ValueName) is string v && v.Contains(TrayArgument, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }
    }

    /// <summary>有効・無効を切り替える。失敗したら例外</summary>
    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
        if (enabled)
        {
            var exe = Environment.ProcessPath ?? throw new InvalidOperationException("実行ファイルの場所がわかりません。");
            key.SetValue(ValueName, $"\"{exe}\" {TrayArgument}");
        }
        else if (key.GetValue(ValueName) != null)
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }
}
