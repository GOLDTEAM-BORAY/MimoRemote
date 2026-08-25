using System.ComponentModel;
using System.Runtime.CompilerServices;
using LanScreen.Server.Core.Ui;
using LanScreen.Server.Core.Viewer;

namespace LanScreen.Server;

public sealed class RemoteViewerViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    private readonly IRemoteViewerController _controller;
    private readonly RemoteViewerFormState _form = new();
    private readonly SynchronizationContext? _uiContext;
    private readonly Func<TimeSpan, CancellationToken, Task> _retryDelay;
    private readonly object _reconnectGate = new();
    private CancellationTokenSource? _reconnectCancellation;
    private Task _reconnectTask = Task.CompletedTask;
    private RemoteConnectionSettings? _desiredSettings;
    private string? _validationError;
    private bool _hasConnected;
    private bool _isReconnecting;
    private int _reconnectAttempt;
    private bool _disposed;

    public RemoteViewerViewModel(
        IRemoteViewerController controller,
        SynchronizationContext? uiContext = null,
        Func<TimeSpan, CancellationToken, Task>? retryDelay = null)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _uiContext = uiContext ?? SynchronizationContext.Current;
        _retryDelay = retryDelay ?? Task.Delay;
        _controller.StateChanged += Controller_StateChanged;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Host
    {
        get => _form.Host;
        set
        {
            if (string.Equals(_form.Host, value, StringComparison.Ordinal))
            {
                return;
            }

            _form.Host = value ?? string.Empty;
            FormFieldChanged();
        }
    }

    public string Port
    {
        get => _form.Port;
        set
        {
            if (string.Equals(_form.Port, value, StringComparison.Ordinal))
            {
                return;
            }

            _form.Port = value ?? string.Empty;
            FormFieldChanged();
        }
    }

    public string PairCode
    {
        get => _form.PairCode;
        set
        {
            if (string.Equals(_form.PairCode, value, StringComparison.Ordinal))
            {
                return;
            }

            _form.PairCode = value ?? string.Empty;
            FormFieldChanged();
        }
    }

    public bool IsReconnecting
    {
        get
        {
            lock (_reconnectGate)
            {
                return _isReconnecting;
            }
        }
    }

    public string StatusText => _validationError ?? (IsReconnecting
        ? "连接已断开，正在自动重连…"
        : _controller.State switch
    {
        RemoteViewerState.Disconnected => "未连接",
        RemoteViewerState.Pairing => "正在验证配对码…",
        RemoteViewerState.Connecting => "正在连接视频流…",
        RemoteViewerState.Streaming => "正在观看",
        RemoteViewerState.Stopping => "正在断开…",
        RemoteViewerState.Failed => string.IsNullOrWhiteSpace(_controller.StatusText)
            ? "连接失败"
            : _controller.StatusText,
        _ => string.Empty,
    });

    public bool CanConnect => _form.Validate().IsValid
        && !IsReconnecting
        && !_controller.IsBusy
        && !_controller.IsConnected;

    public bool CanDisconnect => IsReconnecting
        || _controller.State is not RemoteViewerState.Disconnected
            and not RemoteViewerState.Stopping;

    public async Task<bool> ConnectAsync()
    {
        var validation = _form.Validate();
        if (!validation.IsValid)
        {
            _validationError = validation.ErrorMessage;
            NotifyState();
            return false;
        }

        if (_controller.IsBusy || _controller.IsConnected)
        {
            return false;
        }

        CancellationTokenSource reconnectCancellation;
        lock (_reconnectGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _reconnectCancellation?.Cancel();
            _reconnectCancellation?.Dispose();
            reconnectCancellation = new CancellationTokenSource();
            _reconnectCancellation = reconnectCancellation;
            _desiredSettings = validation.Settings;
            _hasConnected = false;
            _isReconnecting = false;
            _reconnectAttempt = 0;
        }

        _validationError = null;
        NotifyState();
        var connected = await _controller.ConnectAsync(
            validation.Settings!,
            reconnectCancellation.Token);
        NotifyState();
        return connected;
    }

    public async Task DisconnectAsync()
    {
        _validationError = null;
        var reconnectTask = DisableReconnect();
        await IgnoreCancellationAsync(reconnectTask).ConfigureAwait(false);
        await _controller.DisconnectAsync(CancellationToken.None);
        NotifyState();
    }

    public async Task HandleAutomaticDisconnectAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _controller.DisconnectAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            StartReconnectIfNeeded();
            DispatchNotifyState();
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task reconnectTask;
        lock (_reconnectGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            reconnectTask = DisableReconnectLocked();
        }

        _controller.StateChanged -= Controller_StateChanged;
        await IgnoreCancellationAsync(reconnectTask).ConfigureAwait(false);
        await _controller.DisposeAsync().ConfigureAwait(false);
    }

    private void FormFieldChanged([CallerMemberName] string? propertyName = null)
    {
        _validationError = null;
        OnPropertyChanged(propertyName);
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(CanConnect));
    }

    private void Controller_StateChanged(object? sender, EventArgs e)
    {
        if (_controller.State == RemoteViewerState.Streaming)
        {
            lock (_reconnectGate)
            {
                _hasConnected = true;
                _isReconnecting = false;
                _reconnectAttempt = 0;
            }
        }
        else if (_controller.State == RemoteViewerState.Failed)
        {
            StartReconnectIfNeeded();
        }

        DispatchNotifyState();
    }

    private void NotifyState()
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(CanConnect));
        OnPropertyChanged(nameof(CanDisconnect));
        OnPropertyChanged(nameof(IsReconnecting));
    }

    private void StartReconnectIfNeeded()
    {
        lock (_reconnectGate)
        {
            if (_disposed
                || !_hasConnected
                || _desiredSettings is null
                || _reconnectCancellation is null
                || _reconnectCancellation.IsCancellationRequested
                || !_reconnectTask.IsCompleted)
            {
                return;
            }

            _isReconnecting = true;
            _reconnectTask = ReconnectLoopAsync(
                _desiredSettings,
                _reconnectCancellation.Token);
        }
    }

    private async Task ReconnectLoopAsync(
        RemoteConnectionSettings settings,
        CancellationToken cancellationToken)
    {
        await Task.Yield();
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await _controller.DisconnectAsync(CancellationToken.None)
                        .ConfigureAwait(false);
                }
                catch when (!cancellationToken.IsCancellationRequested)
                {
                    // Cleanup is best-effort here; the next connection attempt still gets a chance.
                }

                int attempt;
                lock (_reconnectGate)
                {
                    attempt = ++_reconnectAttempt;
                }

                var delay = TimeSpan.FromSeconds(Math.Min(attempt, 5));
                DispatchNotifyState();
                await _retryDelay(delay, cancellationToken).ConfigureAwait(false);

                bool connected;
                try
                {
                    connected = await _controller.ConnectAsync(settings, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch
                {
                    connected = false;
                }

                if (connected)
                {
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            lock (_reconnectGate)
            {
                _isReconnecting = false;
            }

            DispatchNotifyState();
        }
    }

    private void DispatchNotifyState()
    {
        if (_uiContext is null || ReferenceEquals(SynchronizationContext.Current, _uiContext))
        {
            NotifyState();
            return;
        }

        _uiContext.Post(static state => ((RemoteViewerViewModel)state!).NotifyState(), this);
    }

    private Task DisableReconnect()
    {
        lock (_reconnectGate)
        {
            return DisableReconnectLocked();
        }
    }

    private Task DisableReconnectLocked()
    {
        _desiredSettings = null;
        _hasConnected = false;
        _isReconnecting = false;
        _reconnectAttempt = 0;
        _reconnectCancellation?.Cancel();
        return _reconnectTask;
    }

    private static async Task IgnoreCancellationAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
