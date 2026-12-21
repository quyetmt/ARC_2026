using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Principal;
using Microsoft.Win32;

namespace ARCMCP.Setup
{
    /// <summary>
    /// Machine-wide part of the ARC MCP Revit install (needs admin): plugin files for
    /// every selected Revit version, the MCP server, the uninstall entry.
    /// Never stops or touches a running Revit: a version whose Revit.exe is
    /// running is skipped and reported.
    /// </summary>
    internal sealed class MachineInstaller
    {
        public static readonly int[] SupportedVersions = { 2022, 2023, 2024, 2025, 2026, 2027 };
        public const string RegistryKeyPath = @"SOFTWARE\ARC\ARC MCP";
        public const string UninstallKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\ARC MCP";
        public const string ManifestFileName = "ARCMCP.addin";
        public const string PluginFolderName = "ARCMCP";

        private readonly Action<string> _log;

        public MachineInstaller(Action<string> log) { _log = log; }

        public static string Version =>
            Assembly.GetExecutingAssembly().GetName().Version.ToString(3);

        /// <summary>
        /// Publisher shown in Windows' list of installed apps: the Company of this setup,
        /// defined once in src\Directory.Build.props.
        /// </summary>
        public static string Publisher =>
            Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyCompanyAttribute>()?.Company ?? "";

        public static string ProgramFiles =>
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

        public static string InstallRoot => Path.Combine(ProgramFiles, "ARC", "ARC MCP");

        public static bool IsElevated()
        {
            using (var id = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }

        public static bool IsRevitInstalled(int version)
            => File.Exists(Path.Combine(ProgramFiles, "Autodesk", "Revit " + version, "Revit.exe"));

        /// <summary>Revit 2027 loads machine-wide add-ins from Program Files; older versions from ProgramData.</summary>
        public static string AddinDirectory(int version)
            => version >= 2027
                ? Path.Combine(ProgramFiles, "Autodesk", "Revit", "Addins", version.ToString())
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    "Autodesk", "Revit", "Addins", version.ToString());

        /// <summary>Versions whose Revit.exe is running right now.</summary>
        public static HashSet<int> RunningVersions()
        {
            var result = new HashSet<int>();
            foreach (var p in Process.GetProcessesByName("Revit"))
            {
                try
                {
                    var path = p.MainModule?.FileName ?? "";
                    foreach (var v in SupportedVersions)
                        if (path.IndexOf("Revit " + v, StringComparison.OrdinalIgnoreCase) >= 0)
                            result.Add(v);
                }
                catch
                {
                    // Cannot read the module path (e.g. not elevated): treat every
                    // version as possibly running rather than risk overwriting files.
                    foreach (var v in SupportedVersions) result.Add(v);
                }
                finally { p.Dispose(); }
            }
            return result;
        }

        public static Stream OpenPayload()
            => Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip");

        // ------------------------------------------------------------------ install

        /// <returns>true when every requested version was installed.</returns>
        public bool Install(IEnumerable<int> versions)
        {
            var payloadStream = OpenPayload();
            if (payloadStream == null)
            {
                _log("ERROR: this setup has no embedded payload. Build it with installer\\Build-ARCMCPSetup.ps1.");
                return false;
            }

            bool allOk = true;
            using (payloadStream)
            using (var zip = new ZipArchive(payloadStream, ZipArchiveMode.Read))
            {
                var running = RunningVersions();
                foreach (var v in versions)
                {
                    if (!IsRevitInstalled(v)) { _log($"Revit {v}: not installed, skipped."); continue; }
                    if (running.Contains(v))
                    {
                        _log($"Revit {v}: Revit {v} is running. Skipped. Close it and run the setup again.");
                        allOk = false;
                        continue;
                    }
                    try { InstallPlugin(zip, v); }
                    catch (Exception ex) { _log($"Revit {v}: FAILED: {ex.Message}"); allOk = false; }
                }

                string serverExe;
                try { serverExe = InstallServer(zip); }
                catch (Exception ex) { _log("Server: FAILED: " + ex.Message); return false; }

                try { WriteRegistration(zip, serverExe); }
                catch (Exception ex) { _log("Registry/uninstall entry: FAILED: " + ex.Message); allOk = false; }
            }
            return allOk;
        }

        private void InstallPlugin(ZipArchive zip, int version)
        {
            var addinDir = AddinDirectory(version);
            Directory.CreateDirectory(addinDir);
            var target = Path.Combine(addinDir, PluginFolderName);
            var stage = Path.Combine(addinDir, ".ARCMCP.stage." + Guid.NewGuid().ToString("N"));

            try
            {
                int files = ExtractFolder(zip, $"plugins/{version}/", stage);
                if (files == 0) throw new InvalidOperationException("payload has no files for this version");

                if (Directory.Exists(target) && !TryRemoveDirectory(target))
                    throw new IOException("the ARCMCP folder is in use (is this Revit version running?); nothing was changed");
                Directory.Move(stage, target);

                var manifestEntry = version >= 2027 ? "manifests/ARCMCP.R27.addin" : "manifests/ARCMCP.addin";
                ExtractFile(zip, manifestEntry, Path.Combine(addinDir, ManifestFileName));
                _log($"Revit {version}: installed ({files} files) -> {addinDir}");
            }
            finally
            {
                if (Directory.Exists(stage))
                {
                    try { Directory.Delete(stage, recursive: true); } catch { }
                }
            }
        }

        private string InstallServer(ZipArchive zip)
        {
            var serverRoot = Path.Combine(InstallRoot, "Server");
            var target = Path.Combine(serverRoot, Version);

            // A running copy (an AI app keeps the server alive) locks its files.
            // Never delete it half-way: if it cannot be moved aside as a whole it
            // stays intact, and the new copy goes next to it (clients are then
            // pointed at the new copy).
            if (Directory.Exists(target) && !TryRemoveDirectory(target))
                target = Path.Combine(serverRoot, Version + "-" + DateTime.Now.ToString("yyyyMMddHHmmss"));

            int files = ExtractFolder(zip, "server/", target);
            var exe = Path.Combine(target, "ARCMCP.Server.exe");
            if (!File.Exists(exe)) throw new FileNotFoundException("ARCMCP.Server.exe missing from payload");

            // Remove older server copies that are no longer in use. A copy still
            // running is left whole (TryRemoveDirectory moves it aside first) and is
            // removed by the next install, after the AI apps restart.
            foreach (var dir in Directory.GetDirectories(serverRoot))
            {
                if (string.Equals(dir, target, StringComparison.OrdinalIgnoreCase)) continue;
                if (!TryRemoveDirectory(dir))
                    _log($"MCP server: older copy still in use, kept for now: {dir}");
            }

            foreach (var doc in new[] { "docs/README.txt", "docs/LICENSE-RevitCortex.txt", "docs/Dang-ky-lai-app-AI.cmd",
                         "docs/Kiem-tra-ket-noi.cmd", "uninstall/Uninstall-ARCMCP.ps1" })
            {
                if (FindEntry(zip, doc) != null) ExtractFile(zip, doc, Path.Combine(InstallRoot, Path.GetFileName(doc)));
            }

            _log($"MCP server: installed ({files} files) -> {exe}");
            return exe;
        }

        private void WriteRegistration(ZipArchive zip, string serverExe)
        {
            var installed = SupportedVersions
                .Where(v => File.Exists(Path.Combine(AddinDirectory(v), ManifestFileName)))
                .Select(v => v.ToString());

            using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            {
                using (var key = hklm.CreateSubKey(RegistryKeyPath))
                {
                    key.SetValue("ServerPath", serverExe);
                    key.SetValue("Version", Version);
                    key.SetValue("InstallDir", InstallRoot);
                    key.SetValue("RevitVersions", string.Join(",", installed));
                }

                var uninstallScript = Path.Combine(InstallRoot, "Uninstall-ARCMCP.ps1");
                using (var key = hklm.CreateSubKey(UninstallKeyPath))
                {
                    key.SetValue("DisplayName", "ARC MCP Revit (2022-2027)");
                    key.SetValue("DisplayVersion", Version);
                    key.SetValue("Publisher", Publisher);
                    key.SetValue("InstallLocation", InstallRoot);
                    key.SetValue("UninstallString",
                        $"powershell.exe -NoProfile -ExecutionPolicy Bypass -File \"{uninstallScript}\"");
                    key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                }
            }
            _log("Registry: HKLM\\" + RegistryKeyPath + " and Apps & features entry written.");
        }

        // ---------------------------------------------------------------- uninstall

        public bool Uninstall()
        {
            bool allOk = true;
            var running = RunningVersions();
            foreach (var v in SupportedVersions)
            {
                var dir = AddinDirectory(v);
                var manifest = Path.Combine(dir, ManifestFileName);
                var folder = Path.Combine(dir, PluginFolderName);
                if (!File.Exists(manifest) && !Directory.Exists(folder)) continue;
                if (running.Contains(v))
                {
                    _log($"Revit {v}: running, not removed. Close it and uninstall again.");
                    allOk = false;
                    continue;
                }
                try
                {
                    if (Directory.Exists(folder) && !TryRemoveDirectory(folder))
                        throw new IOException("the ARCMCP folder is in use (is this Revit version running?)");
                    if (File.Exists(manifest)) File.Delete(manifest);
                    _log($"Revit {v}: removed.");
                }
                catch (Exception ex) { _log($"Revit {v}: FAILED: {ex.Message}"); allOk = false; }
            }

            // Server copies: each one is removed whole or not at all.
            bool serverRemoved = true;
            var serverRoot = Path.Combine(InstallRoot, "Server");
            if (Directory.Exists(serverRoot))
            {
                foreach (var dir in Directory.GetDirectories(serverRoot))
                {
                    if (!TryRemoveDirectory(dir))
                    {
                        _log($"MCP server: in use by an AI app, kept: {dir}. Close the AI apps and uninstall again.");
                        serverRemoved = false;
                    }
                }
            }

            if (serverRemoved)
            {
                if (Directory.Exists(InstallRoot) && !TryRemoveDirectory(InstallRoot))
                    _log("Install folder could not be removed: " + InstallRoot);
                _log("MCP server: removed.");
                using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                {
                    try { hklm.DeleteSubKeyTree(RegistryKeyPath, throwOnMissingSubKey: false); } catch { }
                    try { hklm.DeleteSubKeyTree(UninstallKeyPath, throwOnMissingSubKey: false); } catch { }
                }
            }
            else
            {
                // Keep the Apps & features entry so the uninstall can be run again.
                allOk = false;
            }
            return allOk;
        }

        public static string InstalledServerPath()
        {
            try
            {
                using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var key = hklm.OpenSubKey(RegistryKeyPath))
                {
                    var path = key?.GetValue("ServerPath") as string;
                    return !string.IsNullOrEmpty(path) && File.Exists(path) ? path : null;
                }
            }
            catch { return null; }
        }

        // ------------------------------------------------------------------ helpers

        /// <summary>
        /// Removes a folder whole or not at all. Windows refuses to rename a folder
        /// while any file inside it is open (a running ARCMCP.Server.exe, a DLL loaded
        /// by Revit), so the folder is first moved aside: if that fails it is in use
        /// and is left untouched. Deleting the moved-aside copy afterwards cannot hurt
        /// a running program; a leftover ".delete-" folder is removed on the next run.
        /// </summary>
        internal static bool TryRemoveDirectory(string dir)
        {
            if (!Directory.Exists(dir)) return true;
            var trash = dir.TrimEnd(Path.DirectorySeparatorChar) + ".delete-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            try
            {
                Directory.Move(dir, trash);
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }

            try { Directory.Delete(trash, recursive: true); }
            catch { /* only the moved-aside copy is left; cleaned up next time */ }
            return true;
        }

        /// <summary>
        /// Entry name with '/' separators. Zips made by Windows PowerShell 5.1
        /// (ZipFile.CreateFromDirectory on .NET Framework) use '\'; accept both.
        /// </summary>
        public static string EntryName(ZipArchiveEntry entry) => entry.FullName.Replace('\\', '/');

        public static ZipArchiveEntry FindEntry(ZipArchive zip, string name)
            => zip.Entries.FirstOrDefault(e => string.Equals(EntryName(e), name, StringComparison.OrdinalIgnoreCase));

        private static int ExtractFolder(ZipArchive zip, string prefix, string destination)
        {
            int count = 0;
            var root = Path.GetFullPath(destination) + Path.DirectorySeparatorChar;
            foreach (var entry in zip.Entries)
            {
                var name = EntryName(entry);
                if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                var relative = name.Substring(prefix.Length);
                if (relative.Length == 0 || relative.EndsWith("/")) continue;

                var path = Path.GetFullPath(Path.Combine(destination, relative));
                if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("unsafe path in payload: " + entry.FullName);

                Directory.CreateDirectory(Path.GetDirectoryName(path));
                entry.ExtractToFile(path, overwrite: true);
                count++;
            }
            return count;
        }

        private static void ExtractFile(ZipArchive zip, string entryName, string destination)
        {
            var entry = FindEntry(zip, entryName) ?? throw new FileNotFoundException(entryName + " missing from payload");
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            entry.ExtractToFile(destination, overwrite: true);
        }
    }
}
