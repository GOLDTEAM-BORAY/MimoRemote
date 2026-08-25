using System.ComponentModel;
using System.Windows;
using LanScreen.Server.Core.Viewer;

namespace LanScreen.Server;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly IRemoteViewerController _remoteViewerController;
    private ViewerWindow? _viewerWindow;
    private IReadOnlyList<string> _pendingStartupWarnings = [];
    private bool _allowClose;

    public MainWindow(
        MainViewModel viewModel,
        IRemoteViewerController remoteViewerController)
    {
        InitializeComponent();
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _remoteViewerController = remoteViewerController
            ?? throw new ArgumentNullException(nameof(remoteViewerController));
        DataContext = viewModel;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_allowClose)
        {
            base.OnClosing(e);
            return;
        }

        e.Cancel = true;
        Hide();
        base.OnClosing(e);
    }

    public void Restore()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
        ShowPendingStartupWarnings();
    }

    public async Task PrepareForExitAsync()
    {
        try
        {
            if (_viewerWindow is not null)
            {
                await _viewerWindow.CloseAsync();
            }
        }
        finally
        {
            _allowClose = true;
        }
    }

    public void SetStartupWarnings(IReadOnlyList<string> warnings)
    {
        ArgumentNullException.ThrowIfNull(warnings);
        _pendingStartupWarnings = Array.AsReadOnly(warnings
            .Where(warning => !string.IsNullOrWhiteSpace(warning))
            .Distinct(StringComparer.Ordinal)
            .ToArray());
    }

    public void ShowPendingStartupWarnings()
    {
        if (_pendingStartupWarnings.Count == 0)
        {
            return;
        }

        var warnings = _pendingStartupWarnings;
        _pendingStartupWarnings = [];
        System.Windows.MessageBox.Show(
            string.Join(Environment.NewLine, warnings),
            "BorayMstsc",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    private async void StartButton_Click(object sender, RoutedEventArgs e)
    {
        await _viewModel.StartAsync();
    }

    private async void StopButton_Click(object sender, RoutedEventArgs e)
    {
        await _viewModel.StopAsync();
    }

    private void HideButton_Click(object sender, RoutedEventArgs e)
    {
        Hide();
    }

    private async void ConnectViewerButton_Click(object sender, RoutedEventArgs e)
    {
        if (_viewerWindow is not null)
        {
            ActivateViewerWindow();
            return;
        }

        if (!await _viewModel.RemoteViewer.ConnectAsync())
        {
            return;
        }

        var viewerWindow = new ViewerWindow(
            _viewModel.RemoteViewer,
            _remoteViewerController,
            _viewModel.RemoteViewer.Host);
        _viewerWindow = viewerWindow;
        viewerWindow.Closed += ViewerWindow_Closed;
        viewerWindow.Show();
    }

    private async void DisconnectViewerButton_Click(object sender, RoutedEventArgs e)
    {
        if (_viewerWindow is not null)
        {
            await _viewerWindow.CloseAsync();
            return;
        }

        await _viewModel.RemoteViewer.DisconnectAsync();
    }

    private void ViewerWindow_Closed(object? sender, EventArgs e)
    {
        if (sender is ViewerWindow viewerWindow)
        {
            viewerWindow.Closed -= ViewerWindow_Closed;
        }

        _viewerWindow = null;
    }

    private void ActivateViewerWindow()
    {
        if (_viewerWindow is null)
        {
            return;
        }

        if (_viewerWindow.WindowState == WindowState.Minimized)
        {
            _viewerWindow.WindowState = WindowState.Normal;
        }

        _viewerWindow.Show();
        _viewerWindow.Activate();
    }
}
