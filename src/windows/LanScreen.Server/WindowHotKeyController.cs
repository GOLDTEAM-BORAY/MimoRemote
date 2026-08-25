using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace LanScreen.Server;

public sealed class WindowHotKeyController : IDisposable
{
    private const int HotKeyMessage = 0x0312;
    private const int HotKeyId = 0xB04A;
    private const uint AltModifier = 0x0001;
    private const uint ControlModifier = 0x0002;
    private const uint VirtualKeyB = 0x42;
    private const string RegistrationWarning =
        "无法注册 Ctrl+Alt+B 快捷键，请使用托盘恢复主窗口。";

    private readonly MainWindow _window;
    private readonly Action _restoreWindow;
    private readonly HwndSourceHook _hook;
    private HwndSource? _source;
    private nint _handle;
    private bool _registered;
    private int _disposed;

    public WindowHotKeyController(MainWindow window, Action restoreWindow)
    {
        _window = window ?? throw new ArgumentNullException(nameof(window));
        _restoreWindow = restoreWindow
            ?? throw new ArgumentNullException(nameof(restoreWindow));
        _hook = WindowProcedure;
    }

    public bool TryRegister(out string? warning)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (_registered)
        {
            warning = null;
            return true;
        }

        nint handle = 0;
        var registered = false;
        try
        {
            handle = new WindowInteropHelper(_window).EnsureHandle();
            if (RegisterHotKey(
                    handle,
                    HotKeyId,
                    AltModifier | ControlModifier,
                    VirtualKeyB) == 0)
            {
                warning = RegistrationWarning;
                return false;
            }

            registered = true;
            var source = HwndSource.FromHwnd(handle);
            if (source is null)
            {
                warning = RegistrationWarning;
                return false;
            }

            source.AddHook(_hook);
            _handle = handle;
            _source = source;
            _registered = true;
            warning = null;
            return true;
        }
        catch (Exception)
        {
            warning = RegistrationWarning;
            return false;
        }
        finally
        {
            if (registered && !_registered)
            {
                _ = UnregisterHotKey(handle, HotKeyId);
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            _source?.RemoveHook(_hook);
        }
        catch (InvalidOperationException)
        {
        }
        finally
        {
            _source = null;
            if (_registered)
            {
                _registered = false;
                _ = UnregisterHotKey(_handle, HotKeyId);
                _handle = 0;
            }
        }
    }

    private nint WindowProcedure(
        nint hwnd,
        int message,
        nint wParam,
        nint lParam,
        ref bool handled)
    {
        if (message == HotKeyMessage && wParam == HotKeyId)
        {
            _restoreWindow();
            handled = true;
        }

        return 0;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int RegisterHotKey(
        nint windowHandle,
        int hotKeyId,
        uint modifiers,
        uint virtualKey);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int UnregisterHotKey(nint windowHandle, int hotKeyId);
}
