using System.Drawing;
using Forms = System.Windows.Forms;

namespace LanScreen.Server;

public sealed class TrayIconController : IDisposable
{
    private readonly Forms.ContextMenuStrip _menu;
    private readonly Forms.NotifyIcon _notifyIcon;
    private int _disposed;

    public TrayIconController(MainWindow window, MainViewModel viewModel, Func<Task> exitAsync)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(exitAsync);

        _menu = new Forms.ContextMenuStrip();
        _menu.Items.Add("打开主窗口", null, (_, _) => window.Restore());
        _menu.Items.Add("开始投屏", null, (_, _) => RunObserved(viewModel.StartAsync));
        _menu.Items.Add("停止投屏", null, (_, _) => RunObserved(viewModel.StopAsync));
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add("退出", null, (_, _) => RunObserved(exitAsync));

        _notifyIcon = new Forms.NotifyIcon
        {
            Text = "BorayMstsc",
            Icon = SystemIcons.Application,
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _notifyIcon.DoubleClick += (_, _) => window.Restore();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
    }

    private static async void RunObserved(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception exception)
        {
            DiagnosticLog.Write(exception);
        }
    }
}
