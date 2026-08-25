using System.IO;
using System.Net.Http;
using System.Windows;
using LanScreen.Server.Core.Hosting;
using LanScreen.Server.Core.Network;
using LanScreen.Server.Core.Startup;
using LanScreen.Server.Core.Ui;
using LanScreen.Server.Core.Viewer;

namespace LanScreen.Server;

public partial class App : System.Windows.Application
{
    private const string InstanceMutexName = @"Local\BorayMstsc";

    private ApplicationResourceLifetime? _resourceLifetime;
    private HttpClient? _remotePairingHttpClient;
    private SingleInstanceLease? _singleInstanceLease;
    private MainWindow? _mainWindow;
    private TrayIconController? _trayIcon;
    private WindowHotKeyController? _hotKeyController;
    private Task? _startupTask;
    private bool _isExiting;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, args) =>
        {
            DiagnosticLog.Write(args.Exception);
            System.Windows.MessageBox.Show(
                "程序发生错误，详情已写入诊断日志。",
                "BorayMstsc",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            args.Handled = true;
        };

        var launchOptions = LaunchOptions.Parse(e.Args);
        if (!SingleInstanceLease.TryAcquire(
                InstanceMutexName,
                out _singleInstanceLease))
        {
            Shutdown();
            return;
        }

        try
        {
            ComposeAndStart(launchOptions);
        }
        catch (Exception exception)
        {
            DiagnosticLog.Write(exception);
            _ = ExitAsync();
        }
    }

    public async Task ExitAsync()
    {
        if (_isExiting)
        {
            return;
        }

        _isExiting = true;
        _hotKeyController?.Dispose();

        try
        {
            if (_resourceLifetime is not null)
            {
                await TryCleanupAsync(() => _resourceLifetime.DisposeAsync().AsTask());
            }

            if (_startupTask is not null)
            {
                await TryCleanupAsync(() => _startupTask);
            }

            if (_mainWindow is not null)
            {
                await TryCleanupAsync(_mainWindow.PrepareForExitAsync);
            }
        }
        finally
        {
            TryCleanup(() => _remotePairingHttpClient?.Dispose());
            TryCleanup(() => _singleInstanceLease?.Dispose());
            TryCleanup(() => _trayIcon?.Dispose());
            Shutdown();
        }
    }

    private void ComposeAndStart(LaunchOptions launchOptions)
    {
        var pairCodePath = PairCodeStorage.Prepare(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        var pairCodeResult = new PersistentPairCodeProvider(
                pairCodePath,
                new WindowsDpapiSecretProtector(),
                PairCodeGenerator.Create)
            .GetOrCreate();
        var startupResult = new CurrentUserStartupRegistration()
            .EnsureRegistered(Environment.ProcessPath!);

        var ffmpegPath = ResolveFfmpegPath();
        var screenCaster = new ScreenCastController(
            new LanAddressProvider(),
            new ScreenCastHostFactory(ffmpegPath, TimeProvider.System),
            pairCodeResult.PairCode);

        _remotePairingHttpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(10),
        };
        var remoteViewerController = new RemoteViewerController(
            new RemotePairingClient(_remotePairingHttpClient),
            new ScreenWebSocketClient(),
            new FfmpegVideoDecoderFactory(ffmpegPath));
        var remoteViewer = new RemoteViewerViewModel(remoteViewerController);
        var backgroundShareCoordinator = new BackgroundShareCoordinator(
            new SystemNetworkChangeMonitor(),
            remoteViewer.HandleAutomaticDisconnectAsync,
            screenCaster.StopAsync,
            screenCaster.StartAsync,
            () => screenCaster.IsRunning);
        _resourceLifetime = new ApplicationResourceLifetime(
            backgroundShareCoordinator,
            remoteViewer,
            screenCaster);

        var viewModel = new MainViewModel(
            screenCaster,
            backgroundShareCoordinator,
            remoteViewer,
            startupResult.Warning,
            pairCodeResult.Warning);
        var window = new MainWindow(viewModel, remoteViewerController);
        _mainWindow = window;
        MainWindow = window;

        _trayIcon = new TrayIconController(window, viewModel, ExitAsync);
        _hotKeyController = new WindowHotKeyController(window, window.Restore);
        var startupWarnings = viewModel.StartupWarnings.ToList();
        if (!_hotKeyController.TryRegister(out var hotKeyWarning)
            && hotKeyWarning is not null)
        {
            startupWarnings.Add(hotKeyWarning);
        }
        window.SetStartupWarnings(startupWarnings);

        if (!launchOptions.StartMinimized)
        {
            window.Show();
            window.ShowPendingStartupWarnings();
        }

        _startupTask = ObserveStartupAsync(viewModel.StartAsync());
    }

    private static async Task ObserveStartupAsync(Task startupTask)
    {
        try
        {
            await startupTask;
        }
        catch (Exception exception)
        {
            DiagnosticLog.Write(exception);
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

    private static void TryCleanup(Action? cleanup)
    {
        try
        {
            cleanup?.Invoke();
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
