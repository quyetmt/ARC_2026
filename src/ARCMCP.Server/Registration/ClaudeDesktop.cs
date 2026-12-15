using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace ARCMCP.Server.Registration;

/// <summary>
/// ARC MCP Revit: where Claude Desktop keeps claude_desktop_config.json on Windows, and
/// whether the app is running. The file sits in the app's data folder, and that
/// folder depends on how and when the app was installed:
///   %APPDATA%\Claude                                   classic install, or a package
///                                                      install on a machine that had it
///   %LOCALAPPDATA%\Claude-Data[\&lt;package name&gt;]        package install that moved its
///                                                      data out of the package (new machines)
///   %LOCALAPPDATA%\Packages\&lt;package&gt;\LocalCache\Roaming\Claude
///                                                      package install, data still redirected
/// The registration writes to every one that exists: only the one the app really
/// uses is read, and a machine that was never registered in the right one shows
/// no MCP server at all.
/// </summary>
internal static class ClaudeDesktop
{
    public const string ConfigFileName = "claude_desktop_config.json";

    private static readonly string[] PackagePatterns = { "Claude_*", "AnthropicPBC.Claude_*" };

    // Files the app creates in its data folder on first start.
    private static readonly string[] DataMarkers = { ConfigFileName, "config.json", "Local State", "Preferences" };

    // The copy of an old data folder the app keeps after moving its data: an archive, never read again.
    private const string ArchivedCopyName = "from-old-data-folder";

    public static List<string> DataFolders(string appData, string localAppData)
    {
        var found = new List<string>();
        void Add(string dir)
        {
            if (Directory.Exists(dir) && !found.Contains(dir, StringComparer.OrdinalIgnoreCase))
                found.Add(dir);
        }

        Add(Path.Combine(appData, "Claude"));

        var dataRoot = Path.Combine(localAppData, "Claude-Data");
        if (Directory.Exists(dataRoot))
        {
            if (LooksLikeDataFolder(dataRoot)) Add(dataRoot);
            foreach (var child in SafeDirectories(dataRoot, "*"))
                if (LooksLikeDataFolder(child)) Add(child);
        }

        foreach (var package in PackageFolders(localAppData))
            Add(Path.Combine(package, "LocalCache", "Roaming", "Claude"));

        return found;
    }

    /// <summary>True when Claude Desktop is installed for this user, even if it never ran.</summary>
    public static bool IsInstalled(string localAppData)
        => PackageFolders(localAppData).Any()
           || Directory.Exists(Path.Combine(localAppData, "AnthropicClaude"));

    private static IEnumerable<string> PackageFolders(string localAppData)
    {
        var packages = Path.Combine(localAppData, "Packages");
        if (!Directory.Exists(packages)) yield break;
        foreach (var pattern in PackagePatterns)
            foreach (var dir in SafeDirectories(packages, pattern))
                yield return dir;
    }

    private static string[] SafeDirectories(string dir, string pattern)
    {
        try { return Directory.GetDirectories(dir, pattern); }
        catch { return Array.Empty<string>(); }
    }

    private static bool LooksLikeDataFolder(string dir)
        => !string.Equals(Path.GetFileName(dir), ArchivedCopyName, StringComparison.OrdinalIgnoreCase)
           && DataMarkers.Any(name => File.Exists(Path.Combine(dir, name)));

    /// <summary>
    /// True when the Claude Desktop app is running for this user. The Claude Code
    /// CLI is also called claude.exe, so the name is not enough: the path decides.
    /// </summary>
    public static bool IsRunning()
    {
        foreach (var process in Process.GetProcessesByName("claude"))
        {
            try
            {
                if (IsDesktopAppPath(ImagePath(process.Id))) return true;
            }
            catch
            {
                // A process we cannot look at is not ours to judge.
            }
            finally { process.Dispose(); }
        }
        return false;
    }

    internal static bool IsDesktopAppPath(string? path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        var p = path.Replace('/', Path.DirectorySeparatorChar);
        return p.Contains(@"\WindowsApps\Claude_", StringComparison.OrdinalIgnoreCase)
               || p.Contains(@"\WindowsApps\AnthropicPBC.Claude_", StringComparison.OrdinalIgnoreCase)
               || p.Contains(@"\AnthropicClaude\", StringComparison.OrdinalIgnoreCase);
    }

    private static string? ImagePath(int processId)
    {
        const uint QueryLimitedInformation = 0x1000;
        var handle = OpenProcess(QueryLimitedInformation, false, processId);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var buffer = new StringBuilder(1024);
            uint size = (uint)buffer.Capacity;
            return QueryFullProcessImageName(handle, 0, buffer, ref size) ? buffer.ToString() : null;
        }
        finally { CloseHandle(handle); }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
