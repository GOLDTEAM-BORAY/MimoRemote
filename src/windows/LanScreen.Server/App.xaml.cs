using System.IO;
using System.Windows;
using LanScreen.Server.Core.Hosting;
using LanScreen.Server.Core.Network;
using LanScreen.Server.Core.Ui;

namespace LanScreen.Server;

public partial class App : System.Windows.Application
{
    private ScreenCastController? _controller;
    private TrayIconController? _trayIcon;
    private bool _isExiting;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, args) =>
        {
            DiagnosticLog.Write(args.Exception);
            System.Windows.MessageBox.Show(
                $"程序发生错误：{args.Exception.Message}",
                "BorayMstsc",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            args.Handled = true;
        };

        var ffmpegPath = ResolveFfmpegPath();
        var hostFactory = new ScreenCastHostFactory(ffmpegPath, TimeProvider.System);
        _controller = new ScreenCastController(new LanAddressProvider(), hostFactory, PairCodeGenerator.Create());
        var viewModel = new MainViewModel(_controller);
        var window = new MainWindow(viewModel);
        MainWindow = window;
        _trayIcon = new TrayIconController(window, viewModel, ExitAsync);
        window.Show();
    }

    public async Task ExitAsync()
    {
        if (_isExiting)
        {
            return;
        }

        _isExiting = true;
        try
        {
            if (_controller is not null)
            {
                await _controller.DisposeAsync();
            }
        }
        catch (Exception exception)
        {
            DiagnosticLog.Write(exception);
        }
        finally
        {
            _trayIcon?.Dispose();
            Shutdown();
        }
    }

    private static string ResolveFfmpegPath()
    {
        var packagedPath = Path.Combine(AppContext.BaseDirectory, "ffmpeg", "ffmpeg.exe");
        if (File.Exists(packagedPath))
        {
            return packagedPath;
        }

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "LanScreen.sln")))
            {
                return Path.Combine(directory.FullName, ".tools", "ffmpeg", "ffmpeg.exe");
            }

            directory = directory.Parent;
        }

        return packagedPath;
    }
}
