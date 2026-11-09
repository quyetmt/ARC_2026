using System.Diagnostics;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ArcMcp.Server.Registration;

/// <summary>
/// ARC MCP: registers this server with every local AI client found for the
/// current Windows user. Each client is one adapter; existing entries of other
/// MCP servers are never touched, and every file is backed up before a change.
///   ArcMcp.Server.exe register [--quiet]
///   ArcMcp.Server.exe unregister [--quiet]
/// </summary>
public static class ClientRegistrar
{
    public const string ServerName = "arc-mcp";

    public sealed record Outcome(string Client, string Status, string Detail);

    // False under the ARCMCP_REGISTER_HOME test hook: never reach the real Claude Code CLI on PATH.
    private static bool _searchPath = true;

    public static int Run(string[] args)
    {
        var command = args[0].ToLowerInvariant();
        var quiet = args.Any(a => a.Equals("--quiet", StringComparison.OrdinalIgnoreCase));
        var exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "ArcMcp.Server.exe");
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        // Test hook: run against a fake profile folder instead of the real user's configs.
        var fakeHome = Environment.GetEnvironmentVariable("ARCMCP_REGISTER_HOME");
        if (!string.IsNullOrEmpty(fakeHome))
        {
            home = fakeHome;
            appData = Path.Combine(fakeHome, "AppData", "Roaming");
            localAppData = Path.Combine(fakeHome, "AppData", "Local");
        }
        _searchPath = string.IsNullOrEmpty(fakeHome);

        var outcomes = new List<Outcome>();
        foreach (var adapter in Adapters(home, appData, localAppData))
        {
            try
            {
                if (!adapter.IsPresent())
                    continue;
                outcomes.Add(command == "unregister" ? adapter.Unregister() : adapter.Register(exe));
            }
            catch (Exception ex)
            {
                outcomes.Add(new Outcome(adapter.Name, "error", ex.Message));
            }
        }

        WriteLog(home, command, exe, outcomes);
        if (!quiet)
        {
            Console.WriteLine($"ARC MCP {command} ({ServerName} -> {exe})");
            foreach (var o in outcomes)
                Console.WriteLine($"  {o.Client,-16} {o.Status,-10} {o.Detail}");
            if (outcomes.Count == 0)
                Console.WriteLine("  No supported AI client found for this user.");
        }
        return outcomes.Any(o => o.Status == "error") ? 1 : 0;
    }

    private static IEnumerable<IClientAdapter> Adapters(string home, string appData, string localAppData)
    {
        // Claude Desktop (classic install), plus the MSIX/Store install's redirected AppData.
        yield return new JsonAdapter("Claude Desktop", Path.Combine(appData, "Claude"),
            "claude_desktop_config.json", "mcpServers", typeField: null);
        var packages = Path.Combine(localAppData, "Packages");
        if (Directory.Exists(packages))
        {
            foreach (var pkg in Directory.GetDirectories(packages, "Claude_*"))
            {
                var dir = Path.Combine(pkg, "LocalCache", "Roaming", "Claude");
                yield return new JsonAdapter("Claude Desktop (Store)", dir,
                    "claude_desktop_config.json", "mcpServers", typeField: null);
            }
        }

        yield return new ClaudeCodeAdapter(home);

        // ChatGPT: the Codex app/CLI reads ~/.codex/config.toml.
        yield return new TomlAdapter("ChatGPT Codex", Path.Combine(home, ".codex"), "config.toml", withEnabled: false);
        // Grok: Grok Build (CLI + desktop) reads ~/.grok/config.toml.
        yield return new TomlAdapter("Grok Build", Path.Combine(home, ".grok"), "config.toml", withEnabled: true);

        yield return new JsonAdapter("Cursor", Path.Combine(home, ".cursor"), "mcp.json", "mcpServers", typeField: "stdio");
        yield return new JsonAdapter("VS Code", Path.Combine(appData, "Code", "User"), "mcp.json", "servers", typeField: "stdio");
        yield return new JsonAdapter("Windsurf", Path.Combine(home, ".codeium", "windsurf"), "mcp_config.json", "mcpServers", typeField: null);
        yield return new JsonAdapter("Gemini CLI", Path.Combine(home, ".gemini"), "settings.json", "mcpServers", typeField: null);
    }

    private static void WriteLog(string home, string command, string exe, List<Outcome> outcomes)
    {
        try
        {
            var dir = Path.Combine(home, ".arc-mcp");
            Directory.CreateDirectory(dir);
            var sb = new StringBuilder();
            sb.AppendLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {command} {exe}");
            foreach (var o in outcomes) sb.AppendLine($"  {o.Client}: {o.Status} {o.Detail}");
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
        return backup;
    }

    internal static void WriteAtomic(string file, string content)
    {
        var temp = file + ".arcmcp-tmp";
        File.WriteAllText(temp, content, new UTF8Encoding(false));
        if (File.Exists(file)) File.Replace(temp, file, null);
        else File.Move(temp, file);
    }

    private interface IClientAdapter
    {
        string Name { get; }
        bool IsPresent();
        Outcome Register(string exe);
        Outcome Unregister();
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
        public bool IsPresent() => Directory.Exists(_dir);

        public Outcome Register(string exe)
        {
            var root = Load(out var error);
            if (root == null) return new Outcome(Name, "skipped", error!);

            if (root[_key] is not JObject servers)
            {
                servers = new JObject();
                root[_key] = servers;
            }

            var entry = new JObject();
            if (_typeField != null) entry["type"] = _typeField;
            entry["command"] = exe;
            entry["args"] = new JArray();

            if (JToken.DeepEquals(servers[ServerName], entry))
                return new Outcome(Name, "unchanged", _file);

            var backup = File.Exists(_file) ? Backup(_file) : null;
            servers[ServerName] = entry;
            WriteAtomic(_file, root.ToString(Formatting.Indented));
            return new Outcome(Name, "registered", backup != null ? $"{_file} (backup {Path.GetFileName(backup)})" : _file);
        }

        public Outcome Unregister()
        {
            if (!File.Exists(_file)) return new Outcome(Name, "unchanged", "no config file");
            var root = Load(out var error);
            if (root == null) return new Outcome(Name, "skipped", error!);
            if (root[_key] is not JObject servers || servers[ServerName] == null)
                return new Outcome(Name, "unchanged", "not registered");

            var backup = Backup(_file);
            servers.Remove(ServerName);
            WriteAtomic(_file, root.ToString(Formatting.Indented));
            return new Outcome(Name, "removed", $"{_file} (backup {Path.GetFileName(backup)})");
        }

        private JObject? Load(out string? error)
        {
            error = null;
            if (!File.Exists(_file)) return new JObject();
            var text = File.ReadAllText(_file);
            if (string.IsNullOrWhiteSpace(text)) return new JObject();
            try
            {
                return JObject.Parse(text, new JsonLoadSettings { CommentHandling = CommentHandling.Ignore });
            }
            catch (Exception ex)
            {
                // Never overwrite a file we could not parse.
                error = $"could not parse {_file}: {ex.Message}";
                return null;
            }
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

            var without = RemoveTable(text, out _);
            var updated = without.TrimEnd('\r', '\n') + (without.Trim().Length > 0 ? "\n\n" : "") + block;
            if (Normalize(updated) == Normalize(text))
                return new Outcome(Name, "unchanged", _file);

            var backup = File.Exists(_file) ? Backup(_file) : null;
            WriteAtomic(_file, updated);
            return new Outcome(Name, "registered", backup != null ? $"{_file} (backup {Path.GetFileName(backup)})" : _file);
        }

        public Outcome Unregister()
        {
            if (!File.Exists(_file)) return new Outcome(Name, "unchanged", "no config file");
            var text = File.ReadAllText(_file);
            var without = RemoveTable(text, out var found);
            if (!found) return new Outcome(Name, "unchanged", "not registered");

            var backup = Backup(_file);
            WriteAtomic(_file, without.TrimEnd('\r', '\n') + "\n");
            return new Outcome(Name, "removed", $"{_file} (backup {Path.GetFileName(backup)})");
        }

        private static string Normalize(string s) => s.Replace("\r\n", "\n").TrimEnd();

        /// <summary>Removes [mcp_servers.arc-mcp] and its sub-tables, keeping everything else verbatim.</summary>
        internal static string RemoveTable(string text, out bool found)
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
                    var header = t.Trim('[', ']', ' ').Replace("\"", "");
                    bool ours = header == $"mcp_servers.{ServerName}" ||
                                header.StartsWith($"mcp_servers.{ServerName}.", StringComparison.Ordinal);
                    if (ours) { skipping = true; found = true; continue; }
                    skipping = false;
                }
                if (!skipping) kept.Add(line);
            }
            return string.Join("\n", kept);
        }
    }

    /// <summary>Claude Code: uses the official CLI (claude mcp add/remove --scope user).</summary>
    private sealed class ClaudeCodeAdapter : IClientAdapter
    {
        private readonly string _home;
        public ClaudeCodeAdapter(string home) { _home = home; }
        public string Name => "Claude Code";

        public bool IsPresent() => FindCli() != null;

        public Outcome Register(string exe)
        {
            var cli = FindCli()!;
            Run(cli, "mcp", "remove", "--scope", "user", ServerName); // idempotent re-register
            var (code, output) = Run(cli, "mcp", "add", "--scope", "user", ServerName, "--", exe);
            return code == 0
                ? new Outcome(Name, "registered", "claude mcp add --scope user")
                : new Outcome(Name, "error", output.Trim());
        }

        public Outcome Unregister()
        {
            var (code, output) = Run(FindCli()!, "mcp", "remove", "--scope", "user", ServerName);
            return code == 0
                ? new Outcome(Name, "removed", "claude mcp remove --scope user")
                : new Outcome(Name, "unchanged", output.Trim());
        }

        private string? FindCli()
        {
            var candidates = new List<string>
            {
                Path.Combine(_home, ".local", "bin", "claude.exe"),
                Path.Combine(_home, ".claude", "local", "claude.exe"),
            };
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

            using var p = Process.Start(psi)!;
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(60000)) { try { p.Kill(true); } catch { } return (-1, "timed out"); }
            return (p.ExitCode, stdout.Result + stderr.Result);
        }

        private static string Quote(string arg)
            => arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"', '&', '(', ')' }) < 0
                ? arg
                : "\"" + arg.Replace("\"", "\\\"") + "\"";
    }
}
