using System.Runtime.InteropServices;
using Adenvo.Frame.Core;
using Adenvo.Frame.Core.Persistence;
using Microsoft.Win32;

namespace Adenvo.Frame.App;

/// <summary>
/// Lets Windows open .adenvo projects and shared packages (and older .afproj projects) with Adenvo Frame on double-click. Written only when the
/// user presses the button in Settings, and only under the current user's keys (HKCU\Software\Classes; no admin
/// rights, nothing system-wide). Elsewhere it reports that it is unsupported.
/// </summary>
public static class FileAssociation
{
    private static readonly (string Ext, string ProgId, string Description)[] Types =
    [
        (ProjectSchema.LegacyExtension, "AdenvoFrame.Project", "Adenvo Frame project"),
        (ProjectSchema.FileExtension, "AdenvoFrame.Project", "Adenvo Frame project"),
    ];

    public static bool IsSupported => OperatingSystem.IsWindows();

    /// <summary>True when both extensions point at this executable.</summary>
    public static bool IsRegistered()
    {
        if (!OperatingSystem.IsWindows() || Environment.ProcessPath is not { } exe) return false;
        foreach (var (ext, progId, _) in Types)
        {
            using var key = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{ext}");
            if (key?.GetValue(null) as string != progId) return false;
            using var cmd = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{progId}\shell\open\command");
            if (cmd?.GetValue(null) as string != Command(exe)) return false;
        }
        return true;
    }

    public static void Register()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("File associations are only set up on Windows.");
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("The application path is unknown.");
        foreach (var (ext, progId, description) in Types)
        {
            using (var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ext}")) key.SetValue(null, progId);
            using (var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{progId}")) key.SetValue(null, description);
            using (var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{progId}\DefaultIcon")) key.SetValue(null, $"\"{exe}\",0");
            using (var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{progId}\shell\open\command")) key.SetValue(null, Command(exe));
        }
        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); // SHCNE_ASSOCCHANGED: refresh Explorer icons
    }

    private static string Command(string exe) => $"\"{exe}\" \"%1\"";

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
