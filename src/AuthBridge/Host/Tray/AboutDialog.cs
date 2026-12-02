using AuthBridge.Common;
using Microsoft.UI.Xaml;

namespace AuthBridge.Host;

public sealed partial class AboutDialog : Window
{
    internal AboutDialog(ElementTheme theme)
    {
        InitializeComponent();
        VersionText.Text = $"Version {AppVersion.Release}";
        TrayDialog.Configure(this, Root, theme, 420, 270);
    }

    private void CloseWindow(object sender, RoutedEventArgs args) => Close();
}
