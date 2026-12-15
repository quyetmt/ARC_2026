using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Microsoft.Win32;
using ARCMCP.Core.Security;

namespace ARCMCP.Plugin.Communication;

/// <summary>
/// ARC MCP Revit: makes sure the Windows user running Revit has ARC MCP Revit registered in
/// their AI clients (Claude, ChatGPT Codex, Grok Build, Cursor...). The installer
/// registers the user who ran it; this covers every other user of the machine,
/// and an AI app that was installed or first started after ARC MCP Revit.
/// Runs at every Revit start, hidden, on a background thread: the server itself
/// does nothing when neither its build nor the set of AI apps changed.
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

        var psi = new ProcessStartInfo(exe, "register --quiet --if-changed")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        using var process = Process.Start(psi);
        process?.WaitForExit(120000);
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
