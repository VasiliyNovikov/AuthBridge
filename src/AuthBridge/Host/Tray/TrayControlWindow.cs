using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Graphics;
using WinRT.Interop;

namespace AuthBridge.Host;

/// <summary>The hidden top-level window receives shell callbacks, stop and idle-update messages.
/// A one-pixel client area gives the WinUI menu a XamlRoot at the notification icon.</summary>
internal sealed partial class TrayControlWindow : IAsyncDisposable
{
    internal const string HelperName = "AuthBridge";
    private const int CloseMessage = 0x0010, AutomaticUpdateReady = 0x8002;
    internal const uint IconMessage = 0x8003;
    private const uint AbortIfHung = 0x0002;
    private readonly uint _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
    private readonly Window _window = new();
    private readonly Grid _anchor = new();
    private readonly SubclassProc _callback;
    private readonly Func<int, Func<bool>, bool> _tryIdleRestart;
    private readonly TaskCompletionSource _closeRequested = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private nint _handle;
    private MenuFlyout? _menu;
    private Task _menuClosed = Task.CompletedTask;

    public TrayControlWindow(Func<int, Func<bool>, bool> tryIdleRestart, ElementTheme theme, string name)
    {
        _tryIdleRestart = tryIdleRestart;
        _anchor.RequestedTheme = theme;
        _window.Content = _anchor;
        _window.Title = name + "Tray";
        _window.AppWindow.IsShownInSwitchers = false;
        var presenter = (OverlappedPresenter)_window.AppWindow.Presenter;
        presenter.SetBorderAndTitleBar(false, false);
        presenter.IsResizable = false;
        presenter.PreferredMinimumWidth = presenter.PreferredMinimumHeight = 0;
        _window.Activated += OnActivationChanged;
        _handle = WindowNative.GetWindowHandle(_window);
        _callback = WndProc;
        if (_taskbarCreated == 0 || !SetWindowSubclass(_handle, _callback, 1, 0))
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not initialize the tray control window.");
    }

    public nint Handle => _handle;
    public Task CloseRequested => _closeRequested.Task;
    public event Action? ExplorerRestarted;
    public event Action<PointInt32>? MenuRequested;

    private void OnActivationChanged(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated)
            _menu?.Hide();
    }

    public async Task ShowMenuAsync(MenuFlyout menu, PointInt32 point)
    {
        if (CloseRequested.IsCompleted)
            return;
        ReplaceMenu(menu);
        // WinUI can queue ShowAt behind a closing flyout; Hide cannot cancel a queued ShowAt.
        await _menuClosed;
        if (!IsRequested(menu))
            return;
        menu.ShouldConstrainToRootBounds = false;
        _window.AppWindow.MoveAndResize(new RectInt32(point.X, point.Y, 1, 1));
        _window.AppWindow.Show();
        _window.Activate();
        SetForegroundWindow(_handle);
        if (_anchor.IsLoaded)
            ShowAtAnchor(menu);
        else
            _anchor.Loaded += Loaded;

        void Loaded(object sender, RoutedEventArgs args)
        {
            _anchor.Loaded -= Loaded;
            ShowAtAnchor(menu);
        }
    }

    private void ReplaceMenu(MenuFlyout? next)
    {
        var previous = _menu;
        _menu = next;
        if (previous is { IsOpen: true })
            previous.Hide();
    }

    private bool IsRequested(MenuFlyout menu) => _menu == menu && !CloseRequested.IsCompleted;

    private void ShowAtAnchor(MenuFlyout menu)
    {
        if (!IsRequested(menu))
            return;
        menu.XamlRoot = _anchor.XamlRoot;
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        menu.Opened += (_, _) =>
        {
            if (!IsRequested(menu))
                menu.Hide();
        };
        menu.Closed += (_, _) =>
        {
            if (_menu == menu)
            {
                _menu = null;
                _window.AppWindow.Hide();
            }
            closed.TrySetResult();
        };
        menu.ShowAt(_anchor, new FlyoutShowOptions { Position = new Windows.Foundation.Point(0, 0) });
        _menuClosed = closed.Task;
    }

    public bool PostClose() => PostClose(Volatile.Read(ref _handle));

    private nint WndProc(nint hwnd, uint message, nint wParam, nint lParam, nuint id, nuint data)
    {
        switch (message)
        {
            case CloseMessage:
                _closeRequested.TrySetResult();
                return 0;
            case AutomaticUpdateReady:
                return TryAcceptIdleRestart((int)wParam) ? 1 : 0;
        }
        return ShellWindowProc(hwnd, message, wParam, lParam);
    }

    private bool TryAcceptIdleRestart(int updaterPid) => !CloseRequested.IsCompleted && _tryIdleRestart(updaterPid, PostClose);

    private nint ShellWindowProc(nint hwnd, uint message, nint wParam, nint lParam)
    {
        if (message == IconMessage)
        {
            // NOTIFYICON_VERSION_4: context menu, mouse selection, or keyboard selection.
            if ((lParam & 0xFFFF) is 0x007B or 0x0400 or 0x0401)
                MenuRequested?.Invoke(new PointInt32((short)wParam, (short)(wParam >> 16)));
            return 0;
        }
        if (message == _taskbarCreated)
            ExplorerRestarted?.Invoke();
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    public async ValueTask DisposeAsync()
    {
        _closeRequested.TrySetResult();
        MenuRequested = null;
        ExplorerRestarted = null;
        ReplaceMenu(null);
        await _menuClosed;
        var handle = Interlocked.Exchange(ref _handle, 0);
        if (handle != 0)
        {
            RemoveWindowSubclass(handle, _callback, 1);
            _window.Close();
        }
    }

    public static bool RequestExit(int processId) => Request(processId, PostClose);

    public static bool RequestIdleExit(int processId) => Request(processId, window =>
        SendMessageTimeoutW(window, AutomaticUpdateReady, Environment.ProcessId, 0, AbortIfHung, 5000, out var accepted) != 0 && accepted != 0);

    private static bool Request(int processId, Func<nint, bool> send)
    {
        // Earlier helpers have the same caption and messages, but different window classes.
        for (nint window = 0; (window = FindWindowExW(0, window, null, HelperName + "Tray")) != 0;)
        {
            if (GetWindowThreadProcessId(window, out var owner) != 0 && owner == processId)
                return send(window);
        }
        return false;
    }

    private static bool PostClose(nint window) => window != 0 && PostMessageW(window, CloseMessage, 0, 0) != 0;

    private delegate nint SubclassProc(nint hwnd, uint message, nint wParam, nint lParam, nuint id, nuint data);

    [LibraryImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowSubclass(nint window, SubclassProc proc, nuint id, nuint data);
    [LibraryImport("comctl32.dll")]
    private static partial int RemoveWindowSubclass(nint window, SubclassProc proc, nuint id);
    [LibraryImport("comctl32.dll")]
    private static partial nint DefSubclassProc(nint window, uint message, nint wParam, nint lParam);
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial uint RegisterWindowMessageW(string message);
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindWindowExW(nint parent, nint after, string? className, string windowName);
    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, out uint processId);
    [LibraryImport("user32.dll")]
    private static partial int PostMessageW(nint window, uint message, nint wParam, nint lParam);
    [LibraryImport("user32.dll")]
    private static partial nint SendMessageTimeoutW(nint window, uint message, nint wParam, nint lParam, uint flags, uint timeout, out nuint result);
    [LibraryImport("user32.dll")]
    private static partial int SetForegroundWindow(nint window);
}
