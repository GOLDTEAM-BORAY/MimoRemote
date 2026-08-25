using System.IO;
using System.Net.Http;
using System.Windows;
using LanScreen.Server.Core.Hosting;
using LanScreen.Server.Core.Network;
using LanScreen.Server.Core.Ui;
using LanScreen.Server.Core.Viewer;

namespace LanScreen.Server;

public partial class App : System.Windows.Application
{
    private ScreenCastController? _controller;
    private RemoteViewerController? _remoteViewerController;
    private HttpClient? _remotePairingHttpClient;
    private MainWindow? _mainWindow;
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
        _remotePairingHttpClient = new HttpClient();
        _remoteViewerController = new RemoteViewerController(
            new RemotePairingClient(_remotePairingHttpClient),
            new ScreenWebSocketClient(),
            new FfmpegVideoDecoderFactory(ffmpegPath));
        var remoteViewer = new RemoteViewerViewModel(_remoteViewerController);
        var viewModel = new MainViewModel(_controller, remoteViewer);
        var window = new MainWindow(viewModel, _remoteViewerController);
        _mainWindow = window;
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
            if (_mainWindow is not null)
            {
                await TryCleanupAsync(_mainWindow.PrepareForExitAsync);
            }

            if (_controller is not null)
            {
                await TryCleanupAsync(() => _controller.DisposeAsync().AsTask());
            }

            if (_remoteViewerController is not null)
            {
                await TryCleanupAsync(() => _remoteViewerController.DisposeAsync().AsTask());
            }
        }
        finally
        {
            _remotePairingHttpClient?.Dispose();
            _trayIcon?.Dispose();
            Shutdown();
        }
    }

    private static async Task TryCleanupAsync(Func<Task> cleanup)
    {
        try
        {
            await cleanup();
        }
        catch (Exception exception)
        {
            DiagnosticLog.Write(exception);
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
