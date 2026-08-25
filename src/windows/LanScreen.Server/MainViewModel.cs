using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using LanScreen.Server.Core.Ui;
using Media = System.Windows.Media;

namespace LanScreen.Server;

public sealed class MainViewModel : INotifyPropertyChanged
{
    private readonly ScreenCastController _controller;

    public MainViewModel(
        ScreenCastController controller,
        RemoteViewerViewModel remoteViewer)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        RemoteViewer = remoteViewer ?? throw new ArgumentNullException(nameof(remoteViewer));
        _controller.StateChanged += Controller_StateChanged;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public RemoteViewerViewModel RemoteViewer { get; }

    public string PairCode => _controller.PairCode;

    public string StatusText => _controller.StatusText;

    public string AddressText => _controller.AddressText;

    public bool CanStart => !_controller.IsRunning && !_controller.IsBusy;

    public bool CanStop => _controller.IsRunning && !_controller.IsBusy;

    public Media.Brush StatusBrush => _controller.IsRunning
        ? new Media.SolidColorBrush(Media.Color.FromRgb(29, 153, 99))
        : new Media.SolidColorBrush(Media.Color.FromRgb(145, 158, 171));

    public Task StartAsync() => _controller.StartAsync(CancellationToken.None);

    public Task StopAsync() => _controller.StopAsync(CancellationToken.None);

    private void Controller_StateChanged(object? sender, EventArgs e)
    {
        if (System.Windows.Application.Current.Dispatcher.CheckAccess())
        {
            NotifyAll();
            return;
        }

        System.Windows.Application.Current.Dispatcher.Invoke(NotifyAll);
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
}
