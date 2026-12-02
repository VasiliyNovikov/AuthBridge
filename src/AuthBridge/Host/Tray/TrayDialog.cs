using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.Graphics;
using Windows.System;
using WinRT.Interop;

namespace AuthBridge.Host;

internal static partial class TrayDialog
{
    public static string IconPath => Path.Combine(AppContext.BaseDirectory, "AuthBridge.ico");
    public static double Scale(nint window) => GetDpiForWindow(window) / 96d;

    public static void Configure(Window window, FrameworkElement root, ElementTheme theme, int width, int height, bool showInSwitchers = false)
    {
        root.RequestedTheme = theme;
        var app = window.AppWindow;
        app.IsShownInSwitchers = showInSwitchers;
        app.SetIcon(IconPath);
        app.TitleBar.PreferredTheme = theme switch
        {
            ElementTheme.Dark => TitleBarTheme.Dark,
            ElementTheme.Light => TitleBarTheme.Light,
            _ => TitleBarTheme.UseDefaultAppMode,
        };
        var scale = Scale(WindowNative.GetWindowHandle(window));
        var area = DisplayArea.GetFromWindowId(app.Id, DisplayAreaFallback.Primary).WorkArea;
        var w = Math.Min((int)(width * scale), area.Width);
        var h = Math.Min((int)(height * scale), area.Height);
        var presenter = (OverlappedPresenter)app.Presenter;
        presenter.IsMinimizable = false;
        presenter.PreferredMinimumWidth = Math.Min(w, (int)(420 * scale));
        presenter.PreferredMinimumHeight = Math.Min(h, (int)(240 * scale));
        app.MoveAndResize(new RectInt32(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h));
        var escape = new KeyboardAccelerator { Key = VirtualKey.Escape };
        escape.Invoked += (_, e) => { e.Handled = true; window.Close(); };
        root.KeyboardAccelerators.Add(escape);
    }

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint window);
}
