using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using LanScreen.Server.Core.Startup;
using LanScreen.Server.Core.Ui;
using Media = System.Windows.Media;

namespace LanScreen.Server;

public sealed class MainViewModel : INotifyPropertyChanged
{
    private readonly ScreenCastController _controller;
    private readonly BackgroundShareCoordinator _backgroundShareCoordinator;
    private string? _networkStatusText;

    public MainViewModel(
        ScreenCastController controller,
        BackgroundShareCoordinator backgroundShareCoordinator,
        RemoteViewerViewModel remoteViewer,
        params string?[] startupWarnings)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _backgroundShareCoordinator = backgroundShareCoordinator
            ?? throw new ArgumentNullException(nameof(backgroundShareCoordinator));
        RemoteViewer = remoteViewer ?? throw new ArgumentNullException(nameof(remoteViewer));
        ArgumentNullException.ThrowIfNull(startupWarnings);
        StartupWarnings = Array.AsReadOnly(startupWarnings
            .Where(warning => !string.IsNullOrWhiteSpace(warning))
            .Select(warning => warning!)
            .Distinct(StringComparer.Ordinal)
            .ToArray());
        _controller.StateChanged += Controller_StateChanged;
        _backgroundShareCoordinator.NetworkHandled +=
            BackgroundShareCoordinator_NetworkHandled;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public RemoteViewerViewModel RemoteViewer { get; }

    public IReadOnlyList<string> StartupWarnings { get; }

    public string PairCode => _controller.PairCode;

    public string StatusText => _networkStatusText ?? _controller.StatusText;

    public string AddressText => _controller.AddressText;

    public bool CanStart => !_controller.IsRunning && !_controller.IsBusy;

    public bool CanStop => _controller.IsRunning && !_controller.IsBusy;

    public Media.Brush StatusBrush => _controller.IsRunning
        ? new Media.SolidColorBrush(Media.Color.FromRgb(29, 153, 99))
        : new Media.SolidColorBrush(Media.Color.FromRgb(145, 158, 171));

    public Task StartAsync()
    {
        _networkStatusText = null;
        OnPropertyChanged(nameof(StatusText));
        return _backgroundShareCoordinator.EnableAndStartAsync(CancellationToken.None);
    }

    public Task StopAsync()
    {
        _networkStatusText = null;
        OnPropertyChanged(nameof(StatusText));
        return _backgroundShareCoordinator.StopAndDisableAsync(CancellationToken.None);
    }

    private void BackgroundShareCoordinator_NetworkHandled(
        object? sender,
        BackgroundShareChangedEventArgs e)
    {
        var status = e.Restarted && e.Failures.Count == 0
            ? "网络地址已变化，本机共享已自动重新启动；上游观看请手动重连"
            : "网络地址已变化，请检查手机热点连接";
        RunOnUiThread(() =>
        {
            _networkStatusText = status;
            OnPropertyChanged(nameof(StatusText));
        });
    }

    private void Controller_StateChanged(object? sender, EventArgs e)
    {
        RunOnUiThread(NotifyAll);
    }

    private void NotifyAll()
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(AddressText));
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(CanStop));
        OnPropertyChanged(nameof(StatusBrush));
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    private static void RunOnUiThread(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
            return;
        }

        dispatcher.Invoke(action);
    }
}
