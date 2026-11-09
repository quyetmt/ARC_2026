using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Microsoft.Win32;
using ARCMCP.Core.Security;

namespace ARCMCP.Plugin.Communication;

/// <summary>
/// ARC MCP: makes sure the Windows user running Revit has ARC MCP registered in
/// their AI clients (Claude, ChatGPT Codex, Grok Build, Cursor...). The installer
/// registers the user who ran it; this covers every other user of the machine.
/// Runs once per server build, hidden, on a background thread.
/// </summary>
internal static class ClientRegistrationBootstrap
{
    public const string RegistryKeyPath = @"SOFTWARE\ARC\ARC MCP";

    public static void RunInBackground()
    {
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { Run(); }
            catch (Exception ex) { Trace.WriteLine($"[ARCMCP] Client registration skipped: {ex.Message}"); }
        });
    }

    private static void Run()
    {
        var exe = FindServerExe();
        if (exe == null) return;

        var marker = Path.Combine(CortexSettings.DataFolder, "registered.txt");
        var stamp = exe + "|" + File.GetLastWriteTimeUtc(exe).Ticks;
        if (File.Exists(marker) && File.ReadAllText(marker).Trim() == stamp) return;

        var psi = new ProcessStartInfo(exe, "register --quiet")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        using var process = Process.Start(psi);
        if (process == null) return;
        if (process.WaitForExit(120000) && process.ExitCode == 0)
        {
            Directory.CreateDirectory(CortexSettings.DataFolder);
            File.WriteAllText(marker, stamp);
        }
    }

    public static string? FindServerExe()
    {
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = hklm.OpenSubKey(RegistryKeyPath);
            var path = key?.GetValue("ServerPath") as string;
            return !string.IsNullOrEmpty(path) && File.Exists(path) ? path : null;
        }
        catch
        {
            return null;
        }
    }
}
