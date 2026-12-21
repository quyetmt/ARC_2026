using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace ARCMCP.Setup
{
    /// <summary>
    /// arc-mcp-revit-setup-&lt;version&gt;.exe (the name comes from the project's AssemblyName)
    ///   (no args)                  installer window
    ///   /silent                    install every installed Revit 2022-2027 that is not running
    ///   /silent /versions:2024,2025
    ///   /uninstall [/silent]
    ///   /noregister                skip the AI-client registration
    /// Exit code: 0 ok, 1 partly done (e.g. a Revit was running), 2 failed.
    /// Log: %TEMP%\&lt;setup name&gt;.log
    /// </summary>
    internal static class Program
    {
        /// <summary>This setup's name, without version and extension: the project's AssemblyName.</summary>
        public static readonly string SetupName = System.Reflection.Assembly.GetExecutingAssembly().GetName().Name;

        public static readonly string LogPath = Path.Combine(Path.GetTempPath(), SetupName + ".log");

        /// <summary>Older server copies the last RunInstall had to leave because an AI app still runs them.</summary>
        public static int OldServerCopiesKept;

        /// <summary>AI apps configured by the last RunInstall for this Windows user; -1 when it did not register.</summary>
        public static int ConfiguredClients = -1;

        /// <summary>True when the last RunInstall replaced entries registered under the server's old name.</summary>
        public static bool ReplacedOldName;

        [STAThread]
        private static int Main(string[] args)
        {
            var a = args.Select(x => x.Trim()).ToList();

            // Elevated child: --elevated install|uninstall --versions 2022,2024 --log <file>
            int idx = a.FindIndex(x => x == "--elevated");
            if (idx >= 0 && idx + 1 < a.Count)
            {
                var log = Value(a, "--log") ?? LogPath;
                Action<string> write = line => File.AppendAllText(log, line + Environment.NewLine, Encoding.UTF8);
                var installer = new MachineInstaller(write);
                bool ok = a[idx + 1] == "uninstall"
                    ? installer.Uninstall()
                    : installer.Install(ParseVersions(Value(a, "--versions")));
                return ok ? 0 : 1;
            }

            // /check: report what would be installed where. Writes nothing but the log.
            if (a.Any(x => x.Equals("/check", StringComparison.OrdinalIgnoreCase)))
                return RunCheck(line => File.AppendAllText(LogPath, line + Environment.NewLine, Encoding.UTF8));

            bool silent = a.Any(x => x.Equals("/silent", StringComparison.OrdinalIgnoreCase)
                                     || x.Equals("/quiet", StringComparison.OrdinalIgnoreCase));
            bool uninstall = a.Any(x => x.Equals("/uninstall", StringComparison.OrdinalIgnoreCase));
            bool register = !a.Any(x => x.Equals("/noregister", StringComparison.OrdinalIgnoreCase));
            var versionsArg = a.FirstOrDefault(x => x.StartsWith("/versions:", StringComparison.OrdinalIgnoreCase));

            if (silent)
            {
                Action<string> log = line => File.AppendAllText(LogPath, line + Environment.NewLine, Encoding.UTF8);
                log($"=== ARC MCP Revit {MachineInstaller.Version} {(uninstall ? "uninstall" : "install")} {DateTime.Now:yyyy-MM-dd HH:mm:ss} ===");
                var versions = versionsArg != null
                    ? ParseVersions(versionsArg.Substring("/versions:".Length))
                    : MachineInstaller.SupportedVersions.Where(MachineInstaller.IsRevitInstalled).ToList();
                return uninstall ? RunUninstall(log) : RunInstall(versions, register, log);
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new SetupForm());
            return 0;
        }

        /// <summary>Machine part (elevated if needed), then the AI-client registration for this user.</summary>
        public static int RunInstall(IList<int> versions, bool register, Action<string> log)
        {
            ConfiguredClients = -1;
            ReplacedOldName = false;
            OldServerCopiesKept = 0;
            Action<string> machineLog = line =>
            {
                if (line.Contains("older copy still in use")) OldServerCopiesKept++;
                log(line);
            };
            int code = RunMachineStep("install", versions, machineLog);
            if (code == 2) return 2;

            if (register)
            {
                var exe = MachineInstaller.InstalledServerPath();
                if (exe == null) { log("AI registration: server not found, skipped."); return 2; }
                var (exit, output) = RunProcess(exe, "register", hidden: true);
                var lines = output.Split('\n').Where(l => l.Trim().Length > 0).Select(l => l.TrimEnd()).ToList();
                foreach (var line in lines) log(line);
                // "  <client>   registered|unchanged  <file>" is one configured AI app.
                ConfiguredClients = lines.Count(l => l.StartsWith("  ")
                    && (l.Contains(" registered ") || l.Contains(" unchanged ")));
                ReplacedOldName = lines.Any(l => l.Contains("replaced the old "));
                if (exit != 0) code = Math.Max(code, 1);
            }
            log(code == 0 ? "Done." : "Done with warnings (see above).");
            return code;
        }

        public static int RunUninstall(Action<string> log)
        {
            // Unregister for this user first, while the server exe still exists.
            var exe = MachineInstaller.InstalledServerPath();
            if (exe != null)
            {
                var (_, output) = RunProcess(exe, "unregister", hidden: true);
                foreach (var line in output.Split('\n').Where(l => l.Trim().Length > 0)) log(line.TrimEnd());
            }
            int code = RunMachineStep("uninstall", new List<int>(), log);
            log(code == 0 ? "Uninstalled." : "Uninstall finished with warnings (see above).");
            return code;
        }

        private static int RunMachineStep(string action, IList<int> versions, Action<string> log)
        {
            if (MachineInstaller.IsElevated())
            {
                var installer = new MachineInstaller(log);
                return (action == "uninstall" ? installer.Uninstall() : installer.Install(versions)) ? 0 : 1;
            }

            // Re-launch elevated (UAC) for the machine-wide copy, log through a temp file.
            var childLog = Path.Combine(Path.GetTempPath(), SetupName + "-elevated-" + Guid.NewGuid().ToString("N") + ".log");
            var psi = new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName)
            {
                Arguments = $"--elevated {action} --versions {string.Join(",", versions)} --log \"{childLog}\"",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            try
            {
                using (var p = Process.Start(psi))
                {
                    p.WaitForExit();
                    if (File.Exists(childLog))
                    {
                        foreach (var line in File.ReadAllLines(childLog)) log(line);
                        try { File.Delete(childLog); } catch { }
                    }
                    return p.ExitCode == 0 ? 0 : 1;
                }
            }
            catch (Win32Exception)
            {
                log("Administrator permission was refused: nothing was installed.");
                return 2;
            }
        }

        /// <summary>
        /// The log of an install or uninstall started from the setup window: every line goes to the window and
        /// to the log file, under a header like the one a /silent run writes, so the two kinds of run read alike.
        /// </summary>
        public static Action<string> WindowLog(string action, string details, Action<string> window)
        {
            TryAppendLog($"=== ARC MCP Revit {MachineInstaller.Version} {action} {DateTime.Now:yyyy-MM-dd HH:mm:ss} ===");
            if (!string.IsNullOrEmpty(details)) TryAppendLog(details);
            return line =>
            {
                TryAppendLog(line);
                window(line);
            };
        }

        /// <summary>
        /// Appends one line to the log file. A log that cannot be written (temp folder read-only, file held
        /// open by another program) must not stop a setup the user is watching in the window: the line is dropped.
        /// </summary>
        public static void TryAppendLog(string line)
        {
            try { File.AppendAllText(LogPath, line + Environment.NewLine, Encoding.UTF8); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
        }

        public static int RunCheck(Action<string> log)
        {
            log($"=== ARC MCP Revit {MachineInstaller.Version} check {DateTime.Now:yyyy-MM-dd HH:mm:ss} ===");
            var stream = MachineInstaller.OpenPayload();
            if (stream == null) { log("payload: MISSING"); return 2; }
            var running = MachineInstaller.RunningVersions();
            using (stream)
            using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Read))
            {
                foreach (var v in MachineInstaller.SupportedVersions)
                {
                    int files = zip.Entries.Count(e => MachineInstaller.EntryName(e).StartsWith($"plugins/{v}/", StringComparison.OrdinalIgnoreCase)
                                                       && !MachineInstaller.EntryName(e).EndsWith("/"));
                    var state = !MachineInstaller.IsRevitInstalled(v) ? "not installed"
                        : running.Contains(v) ? "installed, RUNNING (would be skipped)" : "installed";
                    log($"Revit {v}: payload {files} files; {state}; target {MachineInstaller.AddinDirectory(v)}");
                }
                int server = zip.Entries.Count(e => MachineInstaller.EntryName(e).StartsWith("server/", StringComparison.OrdinalIgnoreCase) && !MachineInstaller.EntryName(e).EndsWith("/"));
                bool serverExe = MachineInstaller.FindEntry(zip, "server/ARCMCP.Server.exe") != null;
                if (!serverExe) log("server/ARCMCP.Server.exe: MISSING");
                log($"server: payload {server} files; target {System.IO.Path.Combine(MachineInstaller.InstallRoot, "Server", MachineInstaller.Version)}");
                foreach (var m in new[] { "manifests/ARCMCP.addin", "manifests/ARCMCP.R27.addin", "uninstall/Uninstall-ARCMCP.ps1" })
                    log($"{m}: {(MachineInstaller.FindEntry(zip, m) != null ? "ok" : "MISSING")}");
            }
            log("installed server (registry): " + (MachineInstaller.InstalledServerPath() ?? "none"));
            return 0;
        }

        public static (int Exit, string Output) RunProcess(string exe, string args, bool hidden)
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = hidden,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using (var p = Process.Start(psi))
            {
                var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                p.WaitForExit(120000);
                return (p.HasExited ? p.ExitCode : -1, output);
            }
        }

        private static string Value(List<string> a, string name)
        {
            int i = a.FindIndex(x => x == name);
            return i >= 0 && i + 1 < a.Count ? a[i + 1] : null;
        }

        private static List<int> ParseVersions(string csv)
            => (csv ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => int.TryParse(s, out var v) ? v : 0)
                .Where(v => MachineInstaller.SupportedVersions.Contains(v))
                .Distinct().ToList();
    }
}
