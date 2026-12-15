using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.RegularExpressions;
using ARCMCP.Core.Session;
using Microsoft.Win32;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ARCMCP.Server.Registration;

/// <summary>
/// ARC MCP Revit: registers this server with every local AI client found for the
/// current Windows user. Each client is one adapter; existing entries of other
/// MCP servers are never touched, and every file is backed up before a change.
///   ARCMCP.Server.exe register [--quiet] [--wait] [--if-changed]
///       --wait        if Claude Desktop is running, wait until it is closed
///                     (a running Claude Desktop writes its old settings back)
///       --if-changed  do nothing when neither this server nor the set of AI
///                     clients changed since the last registration (Revit start)
///   ARCMCP.Server.exe unregister [--quiet]
///   ARCMCP.Server.exe status      read-only report: AI clients, Revit files served
/// </summary>
public static class ClientRegistrar
{
    /// <summary>The name AI clients know this server by (their tools are called mcp__&lt;name&gt;__...).</summary>
    public const string ServerName = "arc-mcp-revit";

    /// <summary>
    /// Names earlier versions registered this server under. An entry with one of
    /// these names is replaced by ServerName, but only when it really starts this
    /// server: an entry of another program that happens to have the name stays.
    /// </summary>
    internal static readonly string[] LegacyServerNames = { "arc-mcp" };

    private const string ServerFileName = "ARCMCP.Server.exe";
    private const string DataFolderName = ".arc-mcp";
    private const string RegistryKeyPath = @"SOFTWARE\ARC\ARC MCP";
    private const string ClaudeDesktopName = "Claude Desktop";
    private const string ReplacedMarker = "replaced the old ";

    /// <summary>Backups kept per config file. The registration can run at every Revit start, so they must not pile up.</summary>
    internal const int BackupsKept = 10;

    public sealed record Outcome(string Client, string Status, string Detail);

    /// <summary>The Windows profile the registration works on (a fake one under the test hook).</summary>
    internal sealed record Profile(string Home, string AppData, string LocalAppData, bool Real)
    {
        public static Profile Fake(string home)
            => new(home, Path.Combine(home, "AppData", "Roaming"), Path.Combine(home, "AppData", "Local"), Real: false);

        public static Profile Current()
        {
            // Test hook: run against a fake profile folder instead of the real user's configs.
            var fakeHome = Environment.GetEnvironmentVariable("ARCMCP_REGISTER_HOME");
            if (!string.IsNullOrEmpty(fakeHome)) return Fake(fakeHome);
            return new Profile(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Real: true);
        }
    }

    public static bool IsCommand(string arg)
        => arg.Equals("register", StringComparison.OrdinalIgnoreCase)
           || arg.Equals("unregister", StringComparison.OrdinalIgnoreCase)
           || arg.Equals("status", StringComparison.OrdinalIgnoreCase);

    public static int Run(string[] args)
    {
        var profile = Profile.Current();
        var exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, ServerFileName);
        // A fake profile never looks at the real machine's processes.
        return Run(args, profile, exe, Console.Out, profile.Real ? ClaudeDesktop.IsRunning : () => false);
    }

    internal static int Run(string[] args, Profile profile, string exe, TextWriter output, Func<bool> desktopRunning)
    {
        var command = args[0].ToLowerInvariant();
        bool Has(string flag) => args.Skip(1).Any(a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));
        var console = Has("--quiet") ? TextWriter.Null : output;

        if (command == "status") return Status(profile, exe, output, desktopRunning);
        bool register = command == "register";

        var adapters = Adapters(profile).ToList();
        var outcomes = new List<Outcome>();
        var present = new List<IClientAdapter>();
        foreach (var adapter in adapters)
        {
            try { if (adapter.IsPresent()) present.Add(adapter); }
            catch (Exception ex) { outcomes.Add(new Outcome(adapter.Name, "error", ex.Message)); }
        }

        var marker = Path.Combine(profile.Home, DataFolderName, "registered.txt");
        var signature = Signature(exe, present);
        if (register && Has("--if-changed") && ReadText(marker) == signature) return 0;

        bool running = register && desktopRunning();
        if (running && Has("--wait"))
        {
            console.WriteLine("Claude Desktop is running. Quit it completely: right-click the Claude icon in the system tray > Quit.");
            console.WriteLine("Waiting for Claude Desktop to close...");
            while (desktopRunning()) Thread.Sleep(2000);
            Thread.Sleep(2000); // let it finish writing its settings
            running = false;
        }

        foreach (var adapter in present)
        {
            try { outcomes.Add(register ? adapter.Register(exe) : adapter.Unregister()); }
            catch (Exception ex) { outcomes.Add(new Outcome(adapter.Name, "error", ex.Message)); }
        }

        var notes = new List<string>();
        var missing = adapters.Select(a => a.Name).Distinct()
            .Where(name => present.All(p => p.Name != name)).ToList();
        if (register && missing.Contains(ClaudeDesktopName) && ClaudeDesktop.IsInstalled(profile.LocalAppData))
        {
            missing.Remove(ClaudeDesktopName);
            outcomes.Add(new Outcome(ClaudeDesktopName, "skipped",
                "installed, but it has no data folder yet. Start Claude Desktop once, quit it, then run register again."));
        }

        bool desktopChanged = outcomes.Any(o => o.Client == ClaudeDesktopName && o.Status == "registered");
        if (running && desktopChanged)
            notes.Add("Claude Desktop is running and may write its old settings back. Quit it (tray icon > Quit), " +
                      $"then run: \"{exe}\" register --wait");
        if (register && !outcomes.Any(o => o.Status is "registered" or "unchanged"))
            notes.Add("No AI app was configured. Start the AI app once so it creates its settings folder, quit it, then run register again.");
        if (register && outcomes.Any(o => o.Detail.Contains(ReplacedMarker)))
            notes.Add($"This server is now called {ServerName} (it was {LegacyServerNames[0]}). Restart the AI apps. " +
                      $"Its tools are now mcp__{ServerName}__...: a permission rule or a prompt that names the old tools needs the new name.");

        bool failed = outcomes.Any(o => o.Status == "error");
        try
        {
            if (!register)
            {
                if (File.Exists(marker)) File.Delete(marker);
            }
            else if (!failed && !(running && desktopChanged))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
                File.WriteAllText(marker, signature);
            }
        }
        catch { /* the marker only saves work on the next Revit start */ }

        WriteLog(profile.Home, command, exe, outcomes, missing, notes);
        console.WriteLine($"ARC MCP Revit {command} ({ServerName} -> {exe})");
        foreach (var o in outcomes)
            console.WriteLine($"  {o.Client,-16} {o.Status,-10} {o.Detail}");
        if (outcomes.Count == 0)
            console.WriteLine("  No supported AI client found for this user.");
        if (register && missing.Count > 0)
            console.WriteLine("  Not found for this user: " + string.Join(", ", missing));
        foreach (var note in notes)
            console.WriteLine("  NOTE: " + note);
        return failed ? 1 : 0;
    }

    private static IEnumerable<IClientAdapter> Adapters(Profile profile)
    {
        var home = profile.Home;
        var appData = profile.AppData;

        // Claude Desktop: one adapter per data folder that exists (see ClaudeDesktop).
        var desktopFolders = ClaudeDesktop.DataFolders(appData, profile.LocalAppData);
        if (desktopFolders.Count == 0) desktopFolders.Add(Path.Combine(appData, "Claude"));
        foreach (var dir in desktopFolders)
            yield return new JsonAdapter(ClaudeDesktopName, dir, ClaudeDesktop.ConfigFileName, "mcpServers", typeField: null);

        yield return new ClaudeCodeAdapter(home, searchPath: profile.Real);

        // ChatGPT: the Codex app/CLI reads ~/.codex/config.toml.
        yield return new TomlAdapter("ChatGPT Codex", Path.Combine(home, ".codex"), "config.toml", withEnabled: false);
        // Grok: Grok Build (CLI + desktop) reads ~/.grok/config.toml.
        yield return new TomlAdapter("Grok Build", Path.Combine(home, ".grok"), "config.toml", withEnabled: true);

        yield return new JsonAdapter("Cursor", Path.Combine(home, ".cursor"), "mcp.json", "mcpServers", typeField: "stdio");
        yield return new JsonAdapter("VS Code", Path.Combine(appData, "Code", "User"), "mcp.json", "servers", typeField: "stdio");
        yield return new JsonAdapter("Windsurf", Path.Combine(home, ".codeium", "windsurf"), "mcp_config.json", "mcpServers", typeField: null);
        yield return new JsonAdapter("Gemini CLI", Path.Combine(home, ".gemini"), "settings.json", "mcpServers", typeField: null);
    }

    /// <summary>This server build plus the AI clients present: when it is the same as last time, nothing is new.</summary>
    private static string Signature(string exe, List<IClientAdapter> present)
    {
        long ticks = 0;
        try { ticks = File.GetLastWriteTimeUtc(exe).Ticks; } catch { /* keep 0 */ }
        var keys = present.Select(p => p.Key).OrderBy(k => k, StringComparer.OrdinalIgnoreCase);
        return (exe + "|" + ticks + "\n" + string.Join("\n", keys)).TrimEnd();
    }

    private static string? ReadText(string file)
    {
        try { return File.Exists(file) ? File.ReadAllText(file).Replace("\r\n", "\n").TrimEnd() : null; }
        catch { return null; }
    }

    // ------------------------------------------------------------------ status

    private static int Status(Profile profile, string exe, TextWriter o, Func<bool> desktopRunning)
    {
        var version = typeof(ClientRegistrar).Assembly.GetName().Version?.ToString(3) ?? "?";
        o.WriteLine($"ARC MCP Revit {version} status ({DateTime.Now:yyyy-MM-dd HH:mm})");
        o.WriteLine($"Name in AI apps:  {ServerName}");
        o.WriteLine($"This server:      {exe}");
        var target = exe;
        bool problem = false;
        if (profile.Real)
        {
            var installed = InstalledServerPath();
            if (installed == null)
            {
                o.WriteLine("Installed server: none (registry key not found: ARC MCP Revit is not installed)");
                problem = true;
            }
            else if (!File.Exists(installed))
            {
                o.WriteLine($"Installed server: {installed}  <-- FILE MISSING, install ARC MCP Revit again");
                problem = true;
            }
            else
            {
                o.WriteLine($"Installed server: {installed}");
                target = installed;
            }
        }

        o.WriteLine();
        o.WriteLine("AI apps of this Windows user:");
        var missing = new List<string>();
        var shown = new HashSet<string>();
        int ok = 0;
        foreach (var adapter in Adapters(profile))
        {
            Outcome s;
            try
            {
                if (!adapter.IsPresent())
                {
                    if (!missing.Contains(adapter.Name)) missing.Add(adapter.Name);
                    continue;
                }
                s = adapter.Status(target);
            }
            catch (Exception ex) { s = new Outcome(adapter.Name, "error", ex.Message); }
            shown.Add(adapter.Name);
            if (s.Status == "ok") ok++; else problem = true;
            o.WriteLine($"  {s.Client,-16} {s.Status,-10} {s.Detail}");
        }
        missing.RemoveAll(shown.Contains);
        if (missing.Count > 0) o.WriteLine("  Not found for this user: " + string.Join(", ", missing));
        if (ok == 0)
        {
            o.WriteLine("  No AI app is configured. Start the AI app once, quit it, then run: register --wait");
            problem = true;
        }
        o.WriteLine("  (ok = points to the installed server; missing / broken / other / old-name = run: register --wait)");
        o.WriteLine($"Claude Desktop running: {(desktopRunning() ? "yes (it reads its settings only when it starts)" : "no")}");

        o.WriteLine();
        o.WriteLine("Revit files served right now (one port per open file):");
        var folder = Environment.GetEnvironmentVariable("ARCMCP_INSTANCES_DIR");
        if (string.IsNullOrWhiteSpace(folder)) folder = Path.Combine(profile.Home, DataFolderName, "instances");
        // Read-only: nothing is pruned here, and no connection is made to Revit.
        var instances = InstanceRegistry.ReadAll(folder, _ => true);
        var listening = ListeningPorts();
        int served = 0;
        foreach (var i in instances.OrderBy(i => i.Port))
        {
            if (!InstanceRegistry.IsProcessAlive(i.ProcessId)) continue;
            served++;
            var state = listening == null ? "" : listening.Contains(i.Port) ? "listening" : "NOT listening";
            o.WriteLine($"  Revit {i.RevitVersion,-5} port {i.Port}  pid {i.ProcessId}  {(i.IsFamily ? "family" : "project")}  {state}");
        }
        if (served == 0)
            o.WriteLine("  none. Open a file in Revit: the ARC MCP Revit add-in gives every open file its own port.");

        if (profile.Real)
        {
            o.WriteLine();
            o.WriteLine("Revit add-in:");
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            int revits = 0;
            foreach (var year in new[] { 2022, 2023, 2024, 2025, 2026, 2027 })
            {
                if (!File.Exists(Path.Combine(programFiles, "Autodesk", "Revit " + year, "Revit.exe"))) continue;
                revits++;
                var addins = Path.Combine(year >= 2027 ? programFiles : programData, "Autodesk", "Revit", "Addins", year.ToString());
                bool installed = File.Exists(Path.Combine(addins, "ARCMCP.addin"))
                                 && File.Exists(Path.Combine(addins, "ARCMCP", "ARCMCP.Plugin.dll"));
                o.WriteLine($"  Revit {year}: {(installed ? "installed" : "NOT installed (run the setup with this Revit closed)")}");
            }
            if (revits == 0) o.WriteLine("  no Revit 2022-2027 found on this machine");
        }
        return problem ? 1 : 0;
    }

    private static HashSet<int>? ListeningPorts()
    {
        try
        {
            return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
                .Select(e => e.Port).ToHashSet();
        }
        catch { return null; }
    }

    private static string? InstalledServerPath()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = hklm.OpenSubKey(RegistryKeyPath);
            var path = key?.GetValue("ServerPath") as string;
            return string.IsNullOrEmpty(path) ? null : path;
        }
        catch { return null; }
    }

    /// <summary>ok / missing / broken (points to a file that is gone) / other (another copy of the server).</summary>
    private static Outcome Compare(string name, string file, string? command, string target)
    {
        if (string.IsNullOrEmpty(command)) return new Outcome(name, "missing", $"no {ServerName} entry in {file}");
        if (string.Equals(command, target, StringComparison.OrdinalIgnoreCase)) return new Outcome(name, "ok", file);
        return File.Exists(command)
            ? new Outcome(name, "other", $"{file} points to {command}")
            : new Outcome(name, "broken", $"{file} points to a file that does not exist: {command}");
    }

    // ------------------------------------------------------------------ entries of this server

    /// <summary>True when the path is a copy of this server, whatever its version or folder.</summary>
    internal static bool IsServerPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var trimmed = path.Trim().Trim('"');
        var slash = trimmed.LastIndexOfAny(new[] { '\\', '/' });
        return string.Equals(trimmed.Substring(slash + 1), ServerFileName, StringComparison.OrdinalIgnoreCase);
    }

    private static string? Text(JToken? token)
        => token != null && token.Type == JTokenType.String ? token.Value<string>() : null;

    /// <summary>
    /// The server path a JSON entry starts: its command, or the argument handed to a
    /// launcher the user put in front of the server (command = launcher). Null when
    /// the entry does not start this server at all.
    /// </summary>
    internal static string? ServerPathOf(JToken? entry)
    {
        if (entry is not JObject o) return null;
        var command = Text(o["command"]);
        if (IsServerPath(command)) return command;
        return o["args"] is JArray args ? args.Select(Text).FirstOrDefault(IsServerPath) : null;
    }

    /// <summary>The user's own launcher in front of the server, or null for a plain entry.</summary>
    private static string? LauncherOf(JToken? entry)
    {
        if (entry is not JObject o) return null;
        var command = Text(o["command"]);
        return !string.IsNullOrEmpty(command) && !IsServerPath(command) && ServerPathOf(o) != null ? command : null;
    }

    private static bool LauncherIsGone(string launcher)
        => Path.IsPathRooted(launcher) && !File.Exists(launcher);

    /// <summary>The entries with an old name that start this server: the ones to replace.</summary>
    internal static List<string> OurLegacyEntries(JObject servers)
        => LegacyServerNames.Where(name => ServerPathOf(servers[name]) != null).ToList();

    /// <summary>
    /// The entry to write for this server. A launcher of the user's own in front of
    /// the server (for example one that hides the console window) is kept, with only
    /// the server path updated; a launcher that no longer exists is not.
    /// </summary>
    internal static JObject BuildEntry(JObject servers, string exe, string? typeField, bool withEnv)
    {
        var current = servers[ServerName] as JObject
                      ?? OurLegacyEntries(servers).Select(name => servers[name] as JObject).FirstOrDefault();
        var launcher = LauncherOf(current);
        if (launcher != null && !LauncherIsGone(launcher))
        {
            var kept = (JObject)current!.DeepClone();
            kept["args"] = new JArray(((JArray)current["args"]!)
                .Select(a => IsServerPath(Text(a)) ? (JToken)exe : a.DeepClone()));
            return kept;
        }

        var entry = new JObject();
        if (typeField != null) entry["type"] = typeField;
        entry["command"] = exe;
        entry["args"] = new JArray();
        if (withEnv) entry["env"] = new JObject();
        return entry;
    }

    /// <summary>
    /// Puts the entry under ServerName and removes this server's entries with an old
    /// name (the new one takes the old one's place in the file). False when nothing changes.
    /// </summary>
    private static bool ApplyEntry(JObject servers, JObject entry, out List<string> replaced)
    {
        replaced = OurLegacyEntries(servers);
        if (replaced.Count == 0 && JToken.DeepEquals(servers[ServerName], entry)) return false;

        if (servers[ServerName] == null && replaced.Count > 0)
        {
            servers.Property(replaced[0])!.Replace(new JProperty(ServerName, entry));
            foreach (var name in replaced.Skip(1)) servers.Remove(name);
        }
        else
        {
            foreach (var name in replaced) servers.Remove(name);
            servers[ServerName] = entry;
        }
        return true;
    }

    /// <summary>Removes this server's entries, old names included. Returns the names removed.</summary>
    private static List<string> RemoveEntries(JObject servers)
    {
        var names = OurLegacyEntries(servers);
        if (servers[ServerName] != null) names.Insert(0, ServerName);
        foreach (var name in names) servers.Remove(name);
        return names;
    }

    private static string Detail(string file, string? backup, List<string> replaced)
        => file
           + (backup != null ? $" (backup {Path.GetFileName(backup)})" : "")
           + (replaced.Count > 0 ? $"; {ReplacedMarker}{string.Join(", ", replaced)} entry" : "");

    private static Outcome JsonStatus(string name, string file, JObject? servers, string target)
    {
        var legacy = servers == null ? new List<string>() : OurLegacyEntries(servers);
        var entry = servers?[ServerName];
        if (entry == null && legacy.Count > 0)
            return new Outcome(name, "old-name", $"{file} has the old {legacy[0]} entry and no {ServerName} entry");

        var launcher = LauncherOf(entry);
        if (launcher != null && LauncherIsGone(launcher))
            return new Outcome(name, "broken", $"{file} starts the server through a launcher that does not exist: {launcher}");

        var outcome = Compare(name, file, ServerPathOf(entry) ?? Text((entry as JObject)?["command"]), target);
        return legacy.Count > 0 && outcome.Status == "ok"
            ? new Outcome(name, "old-name", $"{file} also still has the old {legacy[0]} entry")
            : outcome;
    }

    // ------------------------------------------------------------------ files

    private static void WriteLog(string home, string command, string exe, List<Outcome> outcomes,
        List<string> missing, List<string> notes)
    {
        try
        {
            var dir = Path.Combine(home, DataFolderName);
            Directory.CreateDirectory(dir);
            var sb = new StringBuilder();
            sb.AppendLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {command} {exe}");
            foreach (var o in outcomes) sb.AppendLine($"  {o.Client}: {o.Status} {o.Detail}");
            if (outcomes.Count == 0) sb.AppendLine("  no supported AI client found");
            if (missing.Count > 0) sb.AppendLine("  not found: " + string.Join(", ", missing));
            foreach (var note in notes) sb.AppendLine("  note: " + note);
            File.AppendAllText(Path.Combine(dir, "client-registration.log"), sb.ToString());
        }
        catch { /* logging must never fail the registration */ }
    }

    internal static string Backup(string file)
    {
        // Never overwrite an earlier backup (register + unregister can run in the same second).
        var stem = $"{file}.bak-arcmcp-{DateTime.Now:yyyyMMddHHmmss}";
        var backup = stem;
        for (int n = 2; File.Exists(backup); n++) backup = $"{stem}-{n}";
        File.Copy(file, backup, overwrite: false);
        PruneBackups(file);
        return backup;
    }

    /// <summary>Deletes our own oldest backups of this file beyond the newest BackupsKept; nothing else.</summary>
    private static void PruneBackups(string file)
    {
        try
        {
            var dir = Path.GetDirectoryName(file);
            if (string.IsNullOrEmpty(dir)) return;
            var old = new DirectoryInfo(dir)
                .GetFiles(Path.GetFileName(file) + ".bak-arcmcp-*")
                .OrderByDescending(f => f.LastWriteTimeUtc).ThenByDescending(f => f.Name, StringComparer.Ordinal)
                .Skip(BackupsKept);
            foreach (var f in old)
            {
                try { f.Delete(); } catch { /* a backup that stays is harmless */ }
            }
        }
        catch { /* pruning must never fail the registration */ }
    }

    internal static void WriteAtomic(string file, string content)
    {
        var temp = file + ".arcmcp-tmp";
        File.WriteAllText(temp, content, new UTF8Encoding(false));
        if (File.Exists(file)) File.Replace(temp, file, null);
        else File.Move(temp, file);
    }

    /// <summary>
    /// Parses a client's JSON config without reinterpreting its values: a string
    /// that looks like a date stays the exact text the client wrote.
    /// </summary>
    internal static JObject ParseJson(string text)
    {
        using var reader = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None };
        return JObject.Load(reader, new JsonLoadSettings { CommentHandling = CommentHandling.Ignore });
    }

    private static JObject? LoadJson(string file, out string? error)
    {
        error = null;
        if (!File.Exists(file)) return new JObject();
        var text = File.ReadAllText(file);
        if (string.IsNullOrWhiteSpace(text)) return new JObject();
        try
        {
            return ParseJson(text);
        }
        catch (Exception ex)
        {
            // Never overwrite a file we could not parse.
            error = $"could not parse {file}: {ex.Message}";
            return null;
        }
    }

    private interface IClientAdapter
    {
        string Name { get; }
        /// <summary>The config this adapter writes; part of the registration signature.</summary>
        string Key { get; }
        bool IsPresent();
        Outcome Register(string exe);
        Outcome Unregister();
        Outcome Status(string target);
    }

    /// <summary>JSON config with a map of servers: { "<key>": { "<name>": { command, args } } }.</summary>
    private sealed class JsonAdapter : IClientAdapter
    {
        private readonly string _dir, _file, _key;
        private readonly string? _typeField;

        public JsonAdapter(string name, string dir, string file, string key, string? typeField)
        {
            Name = name; _dir = dir; _file = Path.Combine(dir, file); _key = key; _typeField = typeField;
        }

        public string Name { get; }
        public string Key => _file;
        public bool IsPresent() => Directory.Exists(_dir);

        public Outcome Register(string exe)
        {
            var root = LoadJson(_file, out var error);
            if (root == null) return new Outcome(Name, "skipped", error!);

            if (root[_key] is not JObject servers)
            {
                servers = new JObject();
                root[_key] = servers;
            }

            var entry = BuildEntry(servers, exe, _typeField, withEnv: false);
            if (!ApplyEntry(servers, entry, out var replaced))
                return new Outcome(Name, "unchanged", _file);

            var backup = File.Exists(_file) ? Backup(_file) : null;
            WriteAtomic(_file, root.ToString(Formatting.Indented));
            return new Outcome(Name, "registered", Detail(_file, backup, replaced));
        }

        public Outcome Unregister()
        {
            if (!File.Exists(_file)) return new Outcome(Name, "unchanged", "no config file");
            var root = LoadJson(_file, out var error);
            if (root == null) return new Outcome(Name, "skipped", error!);
            if (root[_key] is not JObject servers || RemoveEntries(servers).Count == 0)
                return new Outcome(Name, "unchanged", "not registered");

            // The file on disk is still the state before the removal.
            var backup = Backup(_file);
            WriteAtomic(_file, root.ToString(Formatting.Indented));
            return new Outcome(Name, "removed", $"{_file} (backup {Path.GetFileName(backup)})");
        }

        public Outcome Status(string target)
        {
            var root = LoadJson(_file, out var error);
            if (root == null) return new Outcome(Name, "error", error!);
            return JsonStatus(Name, _file, root[_key] as JObject, target);
        }
    }

    /// <summary>TOML config with [mcp_servers.<name>] tables (Codex, Grok Build).</summary>
    private sealed class TomlAdapter : IClientAdapter
    {
        private readonly string _dir, _file;
        private readonly bool _withEnabled;

        public TomlAdapter(string name, string dir, string file, bool withEnabled)
        {
            Name = name; _dir = dir; _file = Path.Combine(dir, file); _withEnabled = withEnabled;
        }

        public string Name { get; }
        public string Key => _file;
        public bool IsPresent() => Directory.Exists(_dir);

        public Outcome Register(string exe)
        {
            if (exe.Contains('\''))
                return new Outcome(Name, "skipped", "server path contains a quote");

            var text = File.Exists(_file) ? File.ReadAllText(_file) : "";
            var block = new StringBuilder()
                .Append("[mcp_servers.").Append(ServerName).Append("]\n")
                .Append("command = '").Append(exe).Append("'\n")
                .Append("args = []\n");
            if (_withEnabled) block.Append("enabled = true\n");

            var replaced = OurLegacyTables(text);
            var without = RemoveTable(text, ServerName, out _);
            foreach (var name in replaced) without = RemoveTable(without, name, out _);
            var updated = without.TrimEnd('\r', '\n') + (without.Trim().Length > 0 ? "\n\n" : "") + block;
            if (Normalize(updated) == Normalize(text))
                return new Outcome(Name, "unchanged", _file);

            var backup = File.Exists(_file) ? Backup(_file) : null;
            WriteAtomic(_file, updated);
            return new Outcome(Name, "registered", Detail(_file, backup, replaced));
        }

        public Outcome Unregister()
        {
            if (!File.Exists(_file)) return new Outcome(Name, "unchanged", "no config file");
            var text = File.ReadAllText(_file);
            var without = RemoveTable(text, ServerName, out var found);
            foreach (var name in OurLegacyTables(text))
            {
                without = RemoveTable(without, name, out _);
                found = true;
            }
            if (!found) return new Outcome(Name, "unchanged", "not registered");

            var backup = Backup(_file);
            WriteAtomic(_file, without.TrimEnd('\r', '\n') + "\n");
            return new Outcome(Name, "removed", $"{_file} (backup {Path.GetFileName(backup)})");
        }

        public Outcome Status(string target)
        {
            var text = File.Exists(_file) ? File.ReadAllText(_file) : "";
            var legacy = OurLegacyTables(text);
            var command = ReadCommand(text, ServerName);
            if (command == null && legacy.Count > 0)
                return new Outcome(Name, "old-name", $"{_file} has the old {legacy[0]} entry and no {ServerName} entry");
            var outcome = Compare(Name, _file, command, target);
            return legacy.Count > 0 && outcome.Status == "ok"
                ? new Outcome(Name, "old-name", $"{_file} also still has the old {legacy[0]} entry")
                : outcome;
        }

        private static string Normalize(string s) => s.Replace("\r\n", "\n").TrimEnd();

        /// <summary>The tables with an old name that start this server: the ones to replace.</summary>
        private static List<string> OurLegacyTables(string text)
            => LegacyServerNames
                .Where(name => TableLines(text, name).Any(line => line.Contains(ServerFileName, StringComparison.OrdinalIgnoreCase)))
                .ToList();

        /// <summary>Is this line the header of [mcp_servers.name] (exact) or of one of its sub-tables?</summary>
        private static bool IsHeaderOf(string trimmedLine, string name, out bool exact)
        {
            var header = trimmedLine.Trim('[', ']', ' ').Replace("\"", "");
            exact = header == $"mcp_servers.{name}";
            return exact || header.StartsWith($"mcp_servers.{name}.", StringComparison.Ordinal);
        }

        /// <summary>The lines of [mcp_servers.name] and its sub-tables, headers excluded.</summary>
        private static IEnumerable<string> TableLines(string text, string name)
        {
            bool inTable = false;
            foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
            {
                var t = line.Trim();
                if (t.StartsWith("["))
                {
                    inTable = IsHeaderOf(t, name, out _);
                    continue;
                }
                if (inTable) yield return line;
            }
        }

        /// <summary>The command of [mcp_servers.name], or null when the table is not there.</summary>
        internal static string? ReadCommand(string text, string name)
        {
            bool inTable = false;
            foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
            {
                var t = line.Trim();
                if (t.StartsWith("["))
                {
                    inTable = IsHeaderOf(t, name, out var exact) && exact;
                    continue;
                }
                if (!inTable) continue;
                var literal = Regex.Match(t, @"^command\s*=\s*'([^']*)'");
                if (literal.Success) return literal.Groups[1].Value;
                var basic = Regex.Match(t, "^command\\s*=\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
                if (basic.Success) return basic.Groups[1].Value.Replace("\\\\", "\\").Replace("\\\"", "\"");
            }
            return null;
        }

        /// <summary>Removes [mcp_servers.name] and its sub-tables, keeping everything else verbatim.</summary>
        internal static string RemoveTable(string text, string name, out bool found)
        {
            found = false;
            var lines = text.Replace("\r\n", "\n").Split('\n');
            var kept = new List<string>();
            bool skipping = false;
            foreach (var line in lines)
            {
                var t = line.Trim();
                if (t.StartsWith("["))
                {
                    if (IsHeaderOf(t, name, out _)) { skipping = true; found = true; continue; }
                    skipping = false;
                }
                if (!skipping) kept.Add(line);
            }
            return string.Join("\n", kept);
        }
    }

    /// <summary>
    /// Claude Code (terminal, IDE extensions, and the Code tab of the Claude desktop
    /// app): the user-scope servers live in ~/.claude.json. The official CLI writes it
    /// when it is on this machine (claude mcp add/remove --scope user); a machine that
    /// only has the desktop app has no CLI on PATH, so the same entry is written to the
    /// file directly.
    /// </summary>
    private sealed class ClaudeCodeAdapter : IClientAdapter
    {
        private readonly string _home, _file;
        private readonly bool _searchPath;

        public ClaudeCodeAdapter(string home, bool searchPath)
        {
            _home = home; _searchPath = searchPath;
            _file = Path.Combine(home, ".claude.json");
        }

        public string Name => "Claude Code";
        public string Key => _file;

        public bool IsPresent()
            => File.Exists(_file) || Directory.Exists(Path.Combine(_home, ".claude")) || FindCli() != null;

        public Outcome Register(string exe)
        {
            var before = LoadJson(_file, out _);
            var wanted = BuildEntry(before?["mcpServers"] as JObject ?? new JObject(), exe, "stdio", withEnv: true);

            // The CLI writes the plain entry only: an entry with the user's own launcher goes to the file.
            string? cliError = null;
            var cli = LauncherOf(wanted) == null ? FindCli() : null;
            if (cli != null)
            {
                Run(cli, "mcp", "remove", "--scope", "user", ServerName); // idempotent re-register
                var (code, output) = Run(cli, "mcp", "add", "--scope", "user", ServerName, "--", exe);
                if (code == 0)
                {
                    // The old name is ours to remove, and the CLI does not know about it.
                    var replaced = RemoveLegacyFromFile();
                    return new Outcome(Name, "registered", "claude mcp add --scope user"
                        + (replaced.Count > 0 ? $"; {ReplacedMarker}{string.Join(", ", replaced)} entry" : ""));
                }
                cliError = output.Trim();
            }

            var root = LoadJson(_file, out var error);
            if (root == null) return new Outcome(Name, cliError != null ? "error" : "skipped", cliError ?? error!);
            if (root["mcpServers"] is not JObject servers)
            {
                servers = new JObject();
                root["mcpServers"] = servers;
            }
            if (!ApplyEntry(servers, wanted, out var replacedInFile))
                return new Outcome(Name, "unchanged", _file);

            var backup = File.Exists(_file) ? Backup(_file) : null;
            WriteAtomic(_file, root.ToString(Formatting.Indented));
            return new Outcome(Name, "registered", Detail(_file, backup, replacedInFile));
        }

        private List<string> RemoveLegacyFromFile()
        {
            if (!File.Exists(_file)) return new List<string>();
            var root = LoadJson(_file, out _);
            if (root?["mcpServers"] is not JObject servers) return new List<string>();
            var replaced = OurLegacyEntries(servers);
            if (replaced.Count == 0) return replaced;
            Backup(_file);
            foreach (var name in replaced) servers.Remove(name);
            WriteAtomic(_file, root.ToString(Formatting.Indented));
            return replaced;
        }

        public Outcome Unregister()
        {
            bool removedByCli = false;
            var cli = FindCli();
            if (cli != null)
                removedByCli = Run(cli, "mcp", "remove", "--scope", "user", ServerName).Code == 0;

            // Whatever the CLI did, the file must not keep the entry, under any of its names.
            if (File.Exists(_file))
            {
                var root = LoadJson(_file, out _);
                if (root?["mcpServers"] is JObject servers && RemoveEntries(servers).Count > 0)
                {
                    var backup = Backup(_file);
                    WriteAtomic(_file, root.ToString(Formatting.Indented));
                    return new Outcome(Name, "removed", $"{_file} (backup {Path.GetFileName(backup)})");
                }
            }
            return removedByCli
                ? new Outcome(Name, "removed", "claude mcp remove --scope user")
                : new Outcome(Name, "unchanged", "not registered");
        }

        public Outcome Status(string target)
        {
            var root = LoadJson(_file, out var error);
            if (root == null) return new Outcome(Name, "error", error!);
            return JsonStatus(Name, _file, root["mcpServers"] as JObject, target);
        }

        private string? FindCli()
        {
            var candidates = new List<string>
            {
                Path.Combine(_home, ".local", "bin", "claude.exe"),
                Path.Combine(_home, ".claude", "local", "claude.exe"),
            };
            // A fake profile never reaches the real Claude Code CLI on PATH.
            if (!_searchPath) return candidates.FirstOrDefault(File.Exists);

            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm", "claude.cmd"));
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                candidates.Add(Path.Combine(dir.Trim(), "claude.exe"));
                candidates.Add(Path.Combine(dir.Trim(), "claude.cmd"));
            }
            return candidates.FirstOrDefault(File.Exists);
        }

        private static (int Code, string Output) Run(string cli, params string[] args)
        {
            var psi = new ProcessStartInfo
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            if (cli.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase))
            {
                // npm shim: run through cmd with /s and an outer pair of quotes so paths
                // with spaces (the .cmd itself or the server exe) survive cmd's parsing.
                psi.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
                psi.Arguments = "/d /s /c \"" + Quote(cli) + " " + string.Join(" ", args.Select(Quote)) + "\"";
            }
            else
            {
                psi.FileName = cli;
                foreach (var a in args) psi.ArgumentList.Add(a);
            }

            try
            {
                using var p = Process.Start(psi)!;
                var stdout = p.StandardOutput.ReadToEndAsync();
                var stderr = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(60000)) { try { p.Kill(true); } catch { } return (-1, "timed out"); }
                return (p.ExitCode, stdout.Result + stderr.Result);
            }
            catch (Exception ex)
            {
                return (-1, ex.Message);
            }
        }

        private static string Quote(string arg)
            => arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"', '&', '(', ')' }) < 0
                ? arg
                : "\"" + arg.Replace("\"", "\\\"") + "\"";
    }
}
