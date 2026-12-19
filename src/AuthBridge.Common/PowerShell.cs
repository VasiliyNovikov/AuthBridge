namespace AuthBridge.Common;

public static class PowerShell
{
    public const string IsAdministrator = "([Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent()))" +
        ".IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)";

    public static string Quote(string value)
    {
        // PowerShell also treats typographic single quotes as delimiters.
        foreach (var quote in "'\u2018\u2019\u201a\u201b")
            value = value.Replace(quote.ToString(), new string(quote, 2));
        return $"'{value}'";
    }
}
