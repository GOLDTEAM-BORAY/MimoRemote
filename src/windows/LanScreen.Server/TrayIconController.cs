using System.Drawing;
using Forms = System.Windows.Forms;

namespace LanScreen.Server;

public sealed class TrayIconController : IDisposable
{
    private readonly Forms.NotifyIcon _notifyIcon;

    public TrayIconController(MainWindow window, MainViewModel viewModel, Func<Task> exitAsync)
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("打开主窗口", null, (_, _) => window.Restore());
        menu.Items.Add("开始投屏", null, async (_, _) => await viewModel.StartAsync());
        menu.Items.Add("停止投屏", null, async (_, _) => await viewModel.StopAsync());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出", null, async (_, _) => await exitAsync());

        _notifyIcon = new Forms.NotifyIcon
        {
            Text = "BorayMstsc",
            Icon = SystemIcons.Application,
            ContextMenuStrip = menu,
            Visible = true,
        };
        _notifyIcon.DoubleClick += (_, _) => window.Restore();
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
    }
}
