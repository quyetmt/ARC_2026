using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace ARCMCP.Setup
{
    /// <summary>
    /// ARC MCP Revit: is the Claude Desktop app running? While it runs it keeps its settings
    /// in memory and writes them back, so an MCP entry added meanwhile is lost. The
    /// Claude Code CLI is also called claude.exe: the path tells them apart.
    /// (Same rule as ARCMCP.Server's ClaudeDesktop.IsRunning.)
    /// </summary>
    internal static class ClaudeDesktopProcess
    {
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

        internal static bool IsDesktopAppPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            var p = path.Replace('/', System.IO.Path.DirectorySeparatorChar);
            return p.IndexOf(@"\WindowsApps\Claude_", StringComparison.OrdinalIgnoreCase) >= 0
                   || p.IndexOf(@"\WindowsApps\AnthropicPBC.Claude_", StringComparison.OrdinalIgnoreCase) >= 0
                   || p.IndexOf(@"\AnthropicClaude\", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string ImagePath(int processId)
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
}
