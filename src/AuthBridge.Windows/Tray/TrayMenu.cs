using Microsoft.UI.Xaml.Controls;

namespace AuthBridge.Host;

internal static class TrayMenu
{
    public static MenuFlyout Create(ITrayUpdates updates, Action status, Action openLog, Action about, Action exit, Action<string> report)
    {
        var menu = new MenuFlyout();
        var displayed = updates.AvailableVersion;
        menu.Items.Add(Item("Status", Symbol.View, status));
        menu.Items.Add(Item("Open log", Symbol.Document, openLog));
        menu.Items.Add(new MenuFlyoutSeparator());
        var check = new MenuFlyoutItem
        {
            Text = displayed is null ? "Check for updates" : $"Update to {displayed}",
            Icon = new SymbolIcon(Symbol.Sync), IsEnabled = !updates.IsBusy,
        };
        check.Click += async (_, _) =>
        {
            if (await updates.CheckOrUpdateAsync(displayed) is { } message)
                report(message);
        };
        menu.Items.Add(check);
        var automatic = new ToggleMenuFlyoutItem { Text = "Auto-update", IsChecked = updates.UpdateAutomatically };
        automatic.Click += (_, _) => updates.SetUpdateAutomatically(automatic.IsChecked);
        menu.Items.Add(automatic);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item("About", Symbol.Help, about));
        menu.Items.Add(Item("Exit", Symbol.LeaveChat, exit));
        return menu;
    }

    private static MenuFlyoutItem Item(string text, Symbol icon, Action click)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = new SymbolIcon(icon) };
        item.Click += (_, _) => click();
        return item;
    }
}
