# Exercise the installed windowless app, not the console executable or the in-process test host.
param(
    [Parameter(Mandatory)][int]$HelperId,
    [string]$ControlTitle = 'AuthBridgeTray',
    [string]$StatusTitle = 'AuthBridge Status'
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
public static class TrayWindowProbe {
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    public static IntPtr Find(int owner, string title) {
        IntPtr window = IntPtr.Zero;
        while ((window = FindWindowEx(IntPtr.Zero, window, null, title)) != IntPtr.Zero) {
            GetWindowThreadProcessId(window, out int pid);
            if (pid == owner) return window;
        }
        return IntPtr.Zero;
    }
    public static void Post(IntPtr window, uint message, int wParam, int lParam) {
        if (!PostMessage(window, message, (IntPtr)wParam, (IntPtr)lParam))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }
}
'@
$helper = Get-Process -Id $HelperId
function Wait-For($description, [scriptblock]$probe) {
    $timeout = [Diagnostics.Stopwatch]::StartNew()
    do {
        if ($helper.HasExited) { throw "Helper exited with $($helper.ExitCode) while waiting for $description" }
        $result = & $probe
        if ($null -ne $result) { return $result }
        Start-Sleep -Milliseconds 100
    } while ($timeout.Elapsed.TotalSeconds -lt 15)
    throw "Timed out waiting for $description"
}
function Find-Window($title) {
    Wait-For $title {
        $handle = [TrayWindowProbe]::Find($HelperId, $title)
        if ($handle -ne [IntPtr]::Zero) { $handle }
    }
}
function Find-Element($handle, $name) {
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
    $condition = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty, $name)
    $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}
$control = Find-Window $ControlTitle
function Test-Dialog($command, $title, $label) {
    # Post the same context-menu callback as Explorer without moving the mouse or needing a visible taskbar.
    [TrayWindowProbe]::Post($control, 0x8003, 0x00780078, 0x0001007b)
    $item = Wait-For "tray menu item '$command'" { Find-Element $control $command }
    $item.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    $window = Find-Window $title
    $null = Wait-For "'$label' in $title" { Find-Element $window $label }
    if ($command -eq 'Status' -and (Find-Element $window 'Tray menu')) { throw 'Status duplicated the notification-area menu' }
    [TrayWindowProbe]::Post($window, 0x10, 0, 0)
    Write-Output "Opened $title from the tray."
}
Test-Dialog 'About' 'About AuthBridge' 'Sign in on remote Linux or Windows machines with your local browser.'
Test-Dialog 'Status' $StatusTitle 'Connection status'
