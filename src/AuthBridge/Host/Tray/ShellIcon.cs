using System.Runtime.InteropServices;
using AuthBridge.Common;

namespace AuthBridge.Host;

/// <summary>The Explorer notification-area API. The WinUI dispatcher owns the HWND and the borrowed HICON.</summary>
internal sealed unsafe partial class ShellIcon(nint window)
{
    private const uint Add = 0, Modify = 1, Delete = 2, SetVersion = 4;
    private const uint Message = 1, Icon = 2, Tip = 4, Info = 16, ShowTip = 128;
    private bool _warned;
    public bool Registered { get; set; }

    public bool Show(nint icon, string name, string tooltip)
    {
        var data = Data(Message | Icon | Tip | ShowTip);
        data.Icon = icon;
        if (!Registered)
        {
            // Explorer retains the first tooltip as the app name in taskbar settings.
            Copy(name, data.Tip, 128);
            Registered = Shell_NotifyIconW(Add, ref data);
            if (!Registered)
                return Failed();
            data.Version = 4;
            if (!Shell_NotifyIconW(SetVersion, ref data))
            {
                Remove();
                return Failed();
            }
        }
        Copy(tooltip, data.Tip, 128);
        if (!Shell_NotifyIconW(Modify, ref data))
        {
            Remove();
            return Failed();
        }
        _warned = false;
        return true;
    }

    private bool Failed()
    {
        if (!_warned)
            Log.Warn("Explorer did not accept the notification icon; will retry");
        _warned = true;
        return false;
    }

    public void Notify(string title, string message)
    {
        var data = Data(Info);
        Copy(title, data.InfoTitle, 64);
        Copy(message, data.Info, 256);
        data.InfoFlags = 1; // NIIF_INFO
        if (!Shell_NotifyIconW(Modify, ref data))
            Log.Warn($"could not show tray notification: {message}");
    }

    public void Remove()
    {
        var data = Data(0);
        if (Registered)
            Shell_NotifyIconW(Delete, ref data);
        Registered = false;
    }

    private NotifyIconData Data(uint flags) => new()
    {
        Size = (uint)sizeof(NotifyIconData), Window = window, Id = 1, Flags = flags, Callback = TrayControlWindow.IconMessage,
    };

    private static void Copy(string value, char* target, int capacity)
    {
        var count = Math.Min(value.Length, capacity - 1);
        value.AsSpan(0, count).CopyTo(new Span<char>(target, count));
        target[count] = '\0';
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint Size;
        public nint Window;
        public uint Id, Flags, Callback;
        public nint Icon;
        public fixed char Tip[128];
        public uint State, StateMask;
        public fixed char Info[256];
        public uint Version;
        public fixed char InfoTitle[64];
        public uint InfoFlags;
        public Guid Guid;
        public nint BalloonIcon;
    }

    [LibraryImport("shell32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Shell_NotifyIconW(uint message, ref NotifyIconData data);
}
