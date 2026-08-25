using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LanScreen.Server.Core.Viewer;

namespace LanScreen.Server;

public partial class ViewerWindow : Window
{
    private readonly RemoteViewerViewModel _viewModel;
    private readonly IRemoteViewerController _controller;
    private CancellationTokenSource? _framePumpCancellation;
    private Task? _framePumpTask;
    private Task? _closeTask;
    private WriteableBitmap? _bitmap;
    private WindowStyle _windowedStyle;
    private ResizeMode _windowedResizeMode;
    private WindowState _windowedState;
    private bool _isFullScreen;
    private bool _closeCompleted;
    private bool _closed;

    public ViewerWindow(
        RemoteViewerViewModel viewModel,
        IRemoteViewerController controller,
        string upstreamHost)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(upstreamHost);
        InitializeComponent();
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        Title = $"BorayMstsc - 观看 {upstreamHost}";
        _controller.StateChanged += Controller_StateChanged;
    }

    public Task CloseAsync()
    {
        if (!Dispatcher.CheckAccess())
        {
            return Dispatcher.InvokeAsync(CloseAsync).Task.Unwrap();
        }

        IsEnabled = false;
        StopFramePump();
        return _closeTask ??= DisconnectAndCloseAsync();
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _controller.StateChanged -= Controller_StateChanged;
        StopFramePump();
        base.OnClosed(e);
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (_controller.State != RemoteViewerState.Streaming)
        {
            ShowDisconnectedOverlay();
            return;
        }

        _ = RestartFramePumpAsync();
    }

    private async Task PumpFramesAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                using var frame = await _controller.ReadFrameAsync(cancellationToken);
                await Dispatcher.InvokeAsync(() => Present(frame));
            }
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            DiagnosticLog.Write(exception);
            await Dispatcher.InvokeAsync(ShowDisconnectedOverlay);
        }
    }

    private void Present(DecodedFrame frame)
    {
        if (_bitmap is null
            || _bitmap.PixelWidth != frame.Width
            || _bitmap.PixelHeight != frame.Height)
        {
            _bitmap = new WriteableBitmap(
                frame.Width,
                frame.Height,
                96,
                96,
                PixelFormats.Bgra32,
                null);
            FrameImage.Source = _bitmap;
        }

        var destination = new Int32Rect(0, 0, frame.Width, frame.Height);
        if (MemoryMarshal.TryGetArray(frame.Pixels, out var pixels))
        {
            _bitmap.WritePixels(destination, pixels.Array!, frame.Stride, pixels.Offset);
            return;
        }

        var copiedPixels = frame.Pixels.ToArray();
        _bitmap.WritePixels(destination, copiedPixels, frame.Stride, 0);
    }

    private async Task DisconnectAndCloseAsync()
    {
        try
        {
            await _viewModel.DisconnectAsync();
        }
        catch (Exception exception)
        {
            DiagnosticLog.Write(exception);
        }

        if (_framePumpTask is not null)
        {
            await _framePumpTask;
        }

        _framePumpCancellation?.Dispose();
        await Dispatcher.InvokeAsync(() =>
        {
            _closeCompleted = true;
            Close();
        });
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_closeCompleted)
        {
            return;
        }

        e.Cancel = true;
        _ = CloseAsync();
    }

    private void Controller_StateChanged(object? sender, EventArgs e)
    {
        if (_closed)
        {
            return;
        }

        if (Dispatcher.CheckAccess())
        {
            HandleControllerStateChanged();
            return;
        }

        _ = Dispatcher.BeginInvoke(HandleControllerStateChanged);
    }

    private void HandleControllerStateChanged()
    {
        if (_closeTask is not null)
        {
            return;
        }

        if (_controller.State == RemoteViewerState.Streaming)
        {
            _ = RestartFramePumpAsync();
            return;
        }

        StopFramePump();
        ShowDisconnectedOverlay();
    }

    private async Task RestartFramePumpAsync()
    {
        var previousPump = _framePumpTask;
        if (previousPump is not null)
        {
            try
            {
                await previousPump;
            }
            catch (Exception exception)
            {
                DiagnosticLog.Write(exception);
            }
        }

        if (_closed
            || _closeTask is not null
            || _controller.State != RemoteViewerState.Streaming)
        {
            return;
        }

        _framePumpCancellation?.Dispose();
        _framePumpCancellation = new CancellationTokenSource();
        DisconnectedOverlay.Visibility = Visibility.Collapsed;
        _framePumpTask = PumpFramesAsync(_framePumpCancellation.Token);
    }

    private void StopFramePump()
    {
        try
        {
            _framePumpCancellation?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void ShowDisconnectedOverlay()
    {
        if (_closed)
        {
            return;
        }

        DisconnectedText.Text = _viewModel.IsReconnecting
            ? "连接已断开，正在自动重连…"
            : "连接已断开";
        DisconnectedOverlay.Visibility = Visibility.Visible;
    }

    private void FullScreenButton_Click(object sender, RoutedEventArgs e)
    {
        ToggleFullScreen();
    }

    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.F11)
        {
            ToggleFullScreen();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && _isFullScreen)
        {
            LeaveFullScreen();
            e.Handled = true;
        }
    }

    private void ToggleFullScreen()
    {
        if (_isFullScreen)
        {
            LeaveFullScreen();
            return;
        }

        _windowedStyle = WindowStyle;
        _windowedResizeMode = ResizeMode;
        _windowedState = WindowState;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowState = WindowState.Maximized;
        FullScreenButton.Content = "退出全屏";
        _isFullScreen = true;
    }

    private void LeaveFullScreen()
    {
        WindowStyle = _windowedStyle;
        ResizeMode = _windowedResizeMode;
        WindowState = _windowedState;
        FullScreenButton.Content = "全屏";
        _isFullScreen = false;
    }
}
