namespace AuthBridge.Common;

/// <summary>Per-account state, rooted at the home directory supplied by the platform app.</summary>
public sealed class StateDirectory(string home)
{
    public const string Name = ".authbridge";
    public string FullName { get; } = Path.Combine(home, Name);

    public void Create()
    {
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(FullName);
        else
            Directory.CreateDirectory(FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
