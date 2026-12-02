using System.Drawing;
using Forms = System.Windows.Forms;

namespace PhotoExplorer.Presentation.Services;

/// <summary>タスクトレイのアイコン（ウィンドウを閉じても常駐してカメラの接続を待つ）</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Forms.ToolStripMenuItem _importItem;
    private Action? _balloonClick;

    public event EventHandler? OpenRequested;
    public event EventHandler? ImportRequested;
    public event EventHandler? ExitRequested;

    public TrayIcon()
    {
        _importItem = new Forms.ToolStripMenuItem("カメラから取り込む") { Visible = false };
        _importItem.Click += (_, _) => ImportRequested?.Invoke(this, EventArgs.Empty);

        var open = new Forms.ToolStripMenuItem("PhotoExplorer を開く") { Font = new Font(Forms.Control.DefaultFont, System.Drawing.FontStyle.Bold) };
        open.Click += (_, _) => OpenRequested?.Invoke(this, EventArgs.Empty);
        var exit = new Forms.ToolStripMenuItem("終了");
        exit.Click += (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty);

        var menu = new Forms.ContextMenuStrip();
        menu.Items.AddRange([open, _importItem, new Forms.ToolStripSeparator(), exit]);

        _icon = new Forms.NotifyIcon
        {
            Icon = LoadIcon(),
            Text = "PhotoExplorer（カメラの接続を待っています）",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => OpenRequested?.Invoke(this, EventArgs.Empty);
        _icon.BalloonTipClicked += (_, _) => (_balloonClick ?? (() => OpenRequested?.Invoke(this, EventArgs.Empty)))();
    }

    /// <summary>「カメラから取り込む」メニューの表示と文言</summary>
    public void SetImportAvailable(string? cameraName)
    {
        _importItem.Visible = cameraName != null;
        if (cameraName != null) _importItem.Text = $"{Truncate(cameraName, 40)} から取り込む";
    }

    /// <summary>通知を出す。クリックされたら <paramref name="onClick"/>（省略時はウィンドウを開く）</summary>
    public void Notify(string title, string message, bool warning = false, Action? onClick = null)
    {
        _balloonClick = onClick;
        _icon.ShowBalloonTip(5000, title, Truncate(message, 250), warning ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);
    }

    private static Icon LoadIcon()
    {
        try
        {
            if (Environment.ProcessPath is { } exe && Icon.ExtractAssociatedIcon(exe) is { } icon) return icon;
        }
        catch { }
        return SystemIcons.Application;
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
