using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using AuthBridge.Common;

namespace AuthBridge.Host;

internal sealed partial class StatusIcon : IDisposable
{
    private readonly ShellIcon _shell;
    private readonly Icon _base;
    private Icon? _badged;
    private uint _color;
    private readonly string _name;
    private (string Tip, uint Color)? _shown;

    public StatusIcon(nint window, string name)
    {
        _name = name;
        _shell = new ShellIcon(window);
        var size = (int)(16 * TrayDialog.Scale(window));
        _base = new Icon(TrayDialog.IconPath, size, size);
    }

    public void Show(TunnelStatus[] tunnels)
    {
        var status = TrayNotification.Describe(tunnels, _name);
        if (status != _shown)
            Publish(status);
    }

    public void Restore()
    {
        _shell.Registered = false;
        if (_shown is { } status)
            Publish(status);
    }

    private void Publish((string Tip, uint Color) status)
    {
        if (_badged is null || _color != status.Color)
        {
            _badged?.Dispose();
            _badged = WithDot(status.Color);
            _color = status.Color;
        }
        _shown = _shell.Show(_badged.Handle, _name, status.Tip) ? status : null;
    }

    public void Notify(string message) => _shell.Notify(_name, message);

    private Icon WithDot(uint color)
    {
        using var bitmap = _base.ToBitmap();
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.CompositingMode = CompositingMode.SourceCopy;
            var diameter = bitmap.Width * 0.38f;
            var left = bitmap.Width - diameter;
            var gap = Math.Max(1f, bitmap.Width / 16f);
            graphics.FillEllipse(Brushes.Transparent, left - gap, left - gap, diameter + 2 * gap, diameter + 2 * gap);
            using var brush = new SolidBrush(Color.FromArgb(unchecked((int)(0xFF000000 | color))));
            graphics.FillEllipse(brush, left, left, diameter, diameter);
        }
        var handle = bitmap.GetHicon();
        try
        {
            using var borrowed = Icon.FromHandle(handle);
            return (Icon)borrowed.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    public void Dispose()
    {
        _shell.Remove();
        _badged?.Dispose();
        _base.Dispose();
    }

    [LibraryImport("user32.dll")]
    private static partial int DestroyIcon(nint icon);
}
