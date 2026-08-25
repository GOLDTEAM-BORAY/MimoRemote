using System.ComponentModel;
using System.Runtime.CompilerServices;
using LanScreen.Server.Core.Ui;
using LanScreen.Server.Core.Viewer;

namespace LanScreen.Server;

public sealed class RemoteViewerViewModel : INotifyPropertyChanged
{
    private readonly IRemoteViewerController _controller;
    private readonly RemoteViewerFormState _form = new();
    private readonly SynchronizationContext? _uiContext;
    private string? _validationError;

    public RemoteViewerViewModel(
        IRemoteViewerController controller,
        SynchronizationContext? uiContext = null)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _uiContext = uiContext ?? SynchronizationContext.Current;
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

    public string StatusText => _validationError ?? _controller.State switch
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
    };

    public bool CanConnect => _form.Validate().IsValid
        && !_controller.IsBusy
        && !_controller.IsConnected;

    public bool CanDisconnect => _controller.State is not RemoteViewerState.Disconnected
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

        _validationError = null;
        NotifyState();
        var connected = await _controller.ConnectAsync(
            validation.Settings!,
            CancellationToken.None);
        NotifyState();
        return connected;
    }

    public async Task DisconnectAsync()
    {
        _validationError = null;
        await _controller.DisconnectAsync(CancellationToken.None);
        NotifyState();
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
        if (_uiContext is null || ReferenceEquals(SynchronizationContext.Current, _uiContext))
        {
            NotifyState();
            return;
        }

        _uiContext.Post(static state => ((RemoteViewerViewModel)state!).NotifyState(), this);
    }

    private void NotifyState()
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(CanConnect));
        OnPropertyChanged(nameof(CanDisconnect));
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
