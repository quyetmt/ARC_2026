using System.Text.RegularExpressions;
using ARCMCP.Server.Registration;
using Newtonsoft.Json.Linq;
using Xunit;

namespace ARCMCP.Tests.Server;

/// <summary>
/// ARC MCP Revit: the AI-client registration on a machine set up from scratch. A new
/// Claude Desktop keeps its settings outside %APPDATA%\Claude, and a machine with
/// only the desktop app has no Claude Code CLI: both were silently skipped, the
/// setup said "done" and no AI app saw the server. Everything here runs on a fake
/// profile folder; no real config and no real process is looked at.
/// </summary>
public class ClientRegistrationNewMachineTests
{
    private sealed class Machine : IDisposable
    {
        public string Home { get; } = Path.Combine(Path.GetTempPath(), "arcmcp-reg-" + Guid.NewGuid().ToString("N"));
        public string Exe { get; }
        public bool ClaudeDesktopRunning { get; set; }

        public Machine()
        {
            Exe = Path.Combine(Dir("Server"), "ARCMCP.Server.exe");
            File.WriteAllText(Exe, "");
        }

        public string Dir(params string[] parts)
        {
            var dir = Path.Combine(new[] { Home }.Concat(parts).ToArray());
            Directory.CreateDirectory(dir);
            return dir;
        }

        public string Local(params string[] parts) => Dir(new[] { "AppData", "Local" }.Concat(parts).ToArray());
        public string Roaming(params string[] parts) => Dir(new[] { "AppData", "Roaming" }.Concat(parts).ToArray());
        public string Marker => Path.Combine(Home, ".arc-mcp", "registered.txt");
        public string Log => Path.Combine(Home, ".arc-mcp", "client-registration.log");

        public (int Code, string Output) Run(params string[] args)
        {
            var output = new StringWriter();
            var code = ClientRegistrar.Run(args, ClientRegistrar.Profile.Fake(Home), Exe, output, () => ClaudeDesktopRunning);
            return (code, output.ToString());
        }

        public void Dispose()
        {
            try { Directory.Delete(Home, recursive: true); } catch { /* temp folder */ }
        }
    }

    private static string? Command(string configFile, string key = "mcpServers")
        => JObject.Parse(File.ReadAllText(configFile))[key]?["arc-mcp-revit"]?["command"]?.Value<string>();

    /// <summary>The status column of the "  client   status   detail" lines of a status report.</summary>
    private static List<string> Statuses(string report)
        => report.Split('\n')
            .Select(line => Regex.Match(line, @"^  .{16} (ok|missing|broken|other|old-name|error)\s"))
            .Where(m => m.Success).Select(m => m.Groups[1].Value).ToList();

    [Fact]
    public void Register_ClaudeDesktopDataFolderOfANewInstall_GetsTheEntry()
    {
        using var pc = new Machine();
        // Package install on a machine that never had Claude: data in Claude-Data\<package>, no %APPDATA%\Claude.
        var data = pc.Local("Claude-Data", "Claude_pzs8sxrjxfjjc");
        File.WriteAllText(Path.Combine(data, "config.json"), "{}");
        pc.Local("Packages", "Claude_pzs8sxrjxfjjc", "LocalCache", "Local");

        var (code, output) = pc.Run("register");

        Assert.Equal(0, code);
        Assert.Equal(pc.Exe, Command(Path.Combine(data, "claude_desktop_config.json")));
        Assert.Contains("Claude Desktop", output);
        Assert.Contains("registered", output);
        Assert.DoesNotContain("No supported AI client found", output);
    }

    [Fact]
    public void Register_EveryClaudeDesktopDataFolderThatExists_GetsTheEntry()
    {
        using var pc = new Machine();
        var classic = pc.Roaming("Claude");
        var dataRoot = pc.Local("Claude-Data");
        File.WriteAllText(Path.Combine(dataRoot, "Local State"), "{}");
        var store = pc.Local("Packages", "AnthropicPBC.Claude_fnn82j28hfe8t", "LocalCache", "Roaming", "Claude");
        var package = pc.Local("Packages", "Claude_pzs8sxrjxfjjc", "LocalCache", "Roaming", "Claude");
        var archive = pc.Local("Claude-Data", "from-old-data-folder"); // the app's archived copy of old data
        File.WriteAllText(Path.Combine(archive, "config.json"), "{}");
        var empty = pc.Local("Claude-Data", "something-else"); // not a data folder: no app file in it

        pc.Run("register");

        foreach (var dir in new[] { classic, dataRoot, store, package })
            Assert.Equal(pc.Exe, Command(Path.Combine(dir, "claude_desktop_config.json")));
        Assert.False(File.Exists(Path.Combine(archive, "claude_desktop_config.json")));
        Assert.Empty(Directory.GetFiles(empty));
    }

    [Fact]
    public void Register_ClaudeCodeWithoutCli_WritesTheUserScopeEntryAndKeepsTheRest()
    {
        using var pc = new Machine();
        pc.Dir(".claude");
        var file = Path.Combine(pc.Home, ".claude.json");
        const string started = "2026-12-01T05:11:47.2020000+07:00";
        File.WriteAllText(file,
            "{\n  \"numStartups\": 3,\n  \"firstStartTime\": \"" + started + "\",\n" +
            "  \"mcpServers\": { \"other\": { \"type\": \"stdio\", \"command\": \"x.exe\", \"args\": [] } },\n" +
            "  \"projects\": { \"C:/work\": { \"allowedTools\": [] } }\n}");

        var first = pc.Run("register");
        var root = JObject.Parse(File.ReadAllText(file));
        var entry = (JObject)root["mcpServers"]!["arc-mcp-revit"]!;

        Assert.Equal("stdio", entry["type"]!.Value<string>());
        Assert.Equal(pc.Exe, entry["command"]!.Value<string>());
        Assert.Empty((JArray)entry["args"]!);
        Assert.Empty((JObject)entry["env"]!);
        Assert.Equal("x.exe", root["mcpServers"]!["other"]!["command"]!.Value<string>());
        Assert.Equal(3, root["numStartups"]!.Value<int>());
        Assert.NotNull(root["projects"]!["C:/work"]);
        // The client's own values are written back as the exact text they were.
        Assert.Contains("\"" + started + "\"", File.ReadAllText(file));
        Assert.Contains("Claude Code", first.Output);

        var second = pc.Run("register");
        Assert.Contains("unchanged", second.Output);
        Assert.Single(Directory.GetFiles(pc.Home, ".claude.json.bak-arcmcp-*"));
    }

    [Fact]
    public void Unregister_RemovesOnlyOurEntries()
    {
        using var pc = new Machine();
        var data = pc.Local("Claude-Data", "Claude_pzs8sxrjxfjjc");
        var desktop = Path.Combine(data, "claude_desktop_config.json");
        File.WriteAllText(desktop, "{ \"mcpServers\": { \"revitcortex\": { \"command\": \"c.exe\", \"args\": [] } }, \"preferences\": { \"theme\": \"dark\" } }");
        var code = Path.Combine(pc.Home, ".claude.json");
        File.WriteAllText(code, "{ \"mcpServers\": { \"other\": { \"command\": \"x.exe\" } } }");
        pc.Run("register");
        Assert.True(File.Exists(pc.Marker));

        var (exit, output) = pc.Run("unregister");

        Assert.Equal(0, exit);
        Assert.Contains("removed", output);
        var d = JObject.Parse(File.ReadAllText(desktop));
        Assert.Null(d["mcpServers"]!["arc-mcp-revit"]);
        Assert.Equal("c.exe", d["mcpServers"]!["revitcortex"]!["command"]!.Value<string>());
        Assert.Equal("dark", d["preferences"]!["theme"]!.Value<string>());
        var c = JObject.Parse(File.ReadAllText(code));
        Assert.Null(c["mcpServers"]!["arc-mcp-revit"]);
        Assert.Equal("x.exe", c["mcpServers"]!["other"]!["command"]!.Value<string>());
        Assert.False(File.Exists(pc.Marker)); // a later install registers again
    }

    [Fact]
    public void Register_NoAiAppAtAll_SaysSoInsteadOfLookingDone()
    {
        using var pc = new Machine();

        var (code, output) = pc.Run("register");

        Assert.Equal(0, code);
        Assert.Contains("No supported AI client found", output);
        Assert.Contains("Not found for this user: Claude Desktop, Claude Code", output);
        Assert.Contains("NOTE: No AI app was configured", output);
        Assert.Contains("no supported AI client found", File.ReadAllText(pc.Log));
    }

    [Fact]
    public void Register_ClaudeDesktopInstalledButNeverStarted_TellsWhatToDo()
    {
        using var pc = new Machine();
        pc.Local("Packages", "Claude_pzs8sxrjxfjjc"); // installed, no data folder yet

        var (_, output) = pc.Run("register");

        Assert.Contains("Claude Desktop", output);
        Assert.Contains("skipped", output);
        Assert.Contains("Start Claude Desktop once", output);
    }

    [Fact]
    public void IfChanged_DoesNothingUntilANewAiAppAppears()
    {
        using var pc = new Machine();
        var cursor = Path.Combine(pc.Dir(".cursor"), "mcp.json");

        pc.Run("register", "--quiet", "--if-changed");
        Assert.Equal(pc.Exe, Command(cursor));
        var logAfterFirst = File.ReadAllText(pc.Log);

        // Same server, same apps: not even the user's deliberate edit is touched.
        File.WriteAllText(cursor, "{}");
        pc.Run("register", "--quiet", "--if-changed");
        Assert.Equal("{}", File.ReadAllText(cursor));
        Assert.Equal(logAfterFirst, File.ReadAllText(pc.Log));

        // Claude Desktop is installed and started later: the next Revit start registers it.
        var data = pc.Local("Claude-Data", "Claude_pzs8sxrjxfjjc");
        File.WriteAllText(Path.Combine(data, "config.json"), "{}");
        pc.Run("register", "--quiet", "--if-changed");
        Assert.Equal(pc.Exe, Command(Path.Combine(data, "claude_desktop_config.json")));
    }

    [Fact]
    public void Register_WhileClaudeDesktopRuns_WarnsAndIsNotCountedAsDone()
    {
        using var pc = new Machine { ClaudeDesktopRunning = true };
        var config = Path.Combine(pc.Roaming("Claude"), "claude_desktop_config.json");

        var (_, output) = pc.Run("register");

        Assert.Equal(pc.Exe, Command(config));
        Assert.Contains("NOTE: Claude Desktop is running", output);
        Assert.Contains("register --wait", output);
        Assert.False(File.Exists(pc.Marker)); // so the next Revit start checks again

        pc.ClaudeDesktopRunning = false;
        File.WriteAllText(config, "{}"); // what the running app did: wrote its old settings back
        pc.Run("register", "--quiet", "--if-changed");
        Assert.Equal(pc.Exe, Command(config));
        Assert.True(File.Exists(pc.Marker));
    }

    [Fact]
    public void Status_TellsOkFromMissingBrokenAndOther()
    {
        using var pc = new Machine();
        var desktop = Path.Combine(pc.Local("Claude-Data", "Claude_pzs8sxrjxfjjc"), "claude_desktop_config.json");
        File.WriteAllText(desktop, "{}");
        var codex = Path.Combine(pc.Dir(".codex"), "config.toml");
        var cursor = Path.Combine(pc.Dir(".cursor"), "mcp.json");
        var grok = Path.Combine(pc.Dir(".grok"), "config.toml");

        var before = pc.Run("status");
        Assert.Equal(1, before.Code);
        Assert.Equal(new[] { "missing", "missing", "missing", "missing" }, Statuses(before.Output));
        Assert.Contains("No AI app is configured", before.Output);

        pc.Run("register");
        var after = pc.Run("status");
        Assert.Equal(0, after.Code);
        Assert.Equal(new[] { "ok", "ok", "ok", "ok" }, Statuses(after.Output));
        Assert.Contains("Not found for this user: Claude Code", after.Output);
        Assert.Contains("Claude Desktop running: no", after.Output);

        // An old entry of a version that was removed, and one pointing to another copy.
        var gone = Path.Combine(pc.Home, "Server", "old", "ARCMCP.Server.exe");
        File.WriteAllText(cursor, "{ \"mcpServers\": { \"arc-mcp-revit\": { \"type\": \"stdio\", \"command\": " +
                                  JToken.FromObject(gone).ToString(Newtonsoft.Json.Formatting.None) + ", \"args\": [] } } }");
        var other = Path.Combine(pc.Dir("Server", "copy"), "ARCMCP.Server.exe");
        File.WriteAllText(other, "");
        File.WriteAllText(grok, "[mcp_servers.arc-mcp-revit]\ncommand = \"" + other.Replace("\\", "\\\\") + "\"\nargs = []\n");

        var broken = pc.Run("status");
        Assert.Equal(1, broken.Code);
        Assert.Equal(new[] { "ok", "ok", "other", "broken" }, Statuses(broken.Output));
        Assert.Contains("points to a file that does not exist", broken.Output);
        Assert.Contains("points to " + other, broken.Output);
        Assert.True(File.Exists(codex));
    }

    [Fact]
    public void Register_KeepsDateLikeStringsOfAJsonConfigVerbatim()
    {
        using var pc = new Machine();
        var config = Path.Combine(pc.Roaming("Claude"), "claude_desktop_config.json");
        const string stamp = "2026-11-09T16:34:48.0000000+07:00";
        File.WriteAllText(config, "{ \"lastSeen\": \"" + stamp + "\", \"mcpServers\": {} }");

        pc.Run("register");

        Assert.Contains("\"" + stamp + "\"", File.ReadAllText(config));
        Assert.Equal(pc.Exe, Command(config));
    }

    [Fact]
    public void Backups_OnlyTheNewestAreKept_AndNothingElseIsDeleted()
    {
        using var pc = new Machine();
        var dir = pc.Dir(".cursor");
        var config = Path.Combine(dir, "mcp.json");
        File.WriteAllText(Path.Combine(dir, "mcp.json.bak"), "the user's own backup");
        File.WriteAllText(Path.Combine(dir, "other.json.bak-arcmcp-20200101000000"), "backup of another file");

        // Every round: something else rewrites the config without our entry, then we register again.
        for (int round = 0; round < ClientRegistrar.BackupsKept + 5; round++)
        {
            File.WriteAllText(config, "{ \"round\": " + round + " }");
            pc.Run("register", "--quiet");
        }

        Assert.Equal(pc.Exe, Command(config));
        Assert.Equal(ClientRegistrar.BackupsKept, Directory.GetFiles(dir, "mcp.json.bak-arcmcp-*").Length);
        Assert.True(File.Exists(Path.Combine(dir, "mcp.json.bak")));
        Assert.True(File.Exists(Path.Combine(dir, "other.json.bak-arcmcp-20200101000000")));
        // The newest backup is the state just before the last registration.
        var newest = new DirectoryInfo(dir).GetFiles("mcp.json.bak-arcmcp-*")
            .OrderByDescending(f => f.LastWriteTimeUtc).ThenByDescending(f => f.Name, StringComparer.Ordinal).First();
        Assert.Contains("\"round\": " + (ClientRegistrar.BackupsKept + 4), File.ReadAllText(newest.FullName));
    }

    [Theory]
    [InlineData(@"C:\Program Files\WindowsApps\Claude_18.19841.1.0_x64__pzs8sxrjxfjjc\app\claude.exe", true)]
    [InlineData(@"C:\Program Files\WindowsApps\AnthropicPBC.Claude_1.2.3.0_x64__fnn82j28hfe8t\app\Claude.exe", true)]
    [InlineData(@"C:\Users\someone\AppData\Local\AnthropicClaude\app-1.0.0\claude.exe", true)]
    [InlineData(@"C:\Users\someone\.local\bin\claude.exe", false)]
    [InlineData(@"C:\Users\someone\AppData\Roaming\Claude\claude-code\2.1.334\1e0f0968ccce\claude.exe", false)]
    [InlineData(@"C:\Users\someone\AppData\Roaming\npm\node_modules\@anthropic-ai\claude-code\bin\claude.exe", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsDesktopAppPath_TellsTheDesktopAppFromTheCli(string? path, bool expected)
        => Assert.Equal(expected, ClaudeDesktop.IsDesktopAppPath(path));
}
