using System.Text.RegularExpressions;
using ARCMCP.Server.Registration;
using Newtonsoft.Json.Linq;
using Xunit;

namespace ARCMCP.Tests.Server;

/// <summary>
/// ARC MCP Revit: from 1.0.7 the server is registered under a new name. One run of the
/// registration (the setup does it) must leave every AI client with the new name
/// only, pointing to the new server, without touching any other MCP server and
/// without dropping a launcher the user put in front of the server. Everything
/// here runs on a fake profile folder.
/// </summary>
public class ClientRegistrationRenameTests
{
    private const string New = ClientRegistrar.ServerName;
    private static readonly string Old = ClientRegistrar.LegacyServerNames[0];

    // Another server whose name starts like the old one: never ours.
    private static readonly string Neighbour = Old + "-cad";

    private sealed class Machine : IDisposable
    {
        public string Home { get; } = Path.Combine(Path.GetTempPath(), "arcmcp-rename-" + Guid.NewGuid().ToString("N"));
        public string Exe { get; }
        public string OldExe { get; }
        public string Launcher { get; }

        public Machine()
        {
            Exe = Touch(Path.Combine(Dir("Server", "new"), "ARCMCP.Server.exe"));
            OldExe = Touch(Path.Combine(Dir("Server", "old"), "ARCMCP.Server.exe"));
            Launcher = Touch(Path.Combine(Dir("tools"), "HiddenLaunch.exe"));
        }

        private static string Touch(string file)
        {
            File.WriteAllText(file, "");
            return file;
        }

        public string Dir(params string[] parts)
        {
            var dir = Path.Combine(new[] { Home }.Concat(parts).ToArray());
            Directory.CreateDirectory(dir);
            return dir;
        }

        public string Desktop => Path.Combine(Dir("AppData", "Roaming", "Claude"), "claude_desktop_config.json");
        public string Code => Path.Combine(Home, ".claude.json");
        public string Cursor => Path.Combine(Dir(".cursor"), "mcp.json");
        public string Codex => Path.Combine(Dir(".codex"), "config.toml");
        public string Grok => Path.Combine(Dir(".grok"), "config.toml");

        public (int Code, string Output) Run(params string[] args)
        {
            var output = new StringWriter();
            var code = ClientRegistrar.Run(args, ClientRegistrar.Profile.Fake(Home), Exe, output, () => false);
            return (code, output.ToString());
        }

        public void Dispose()
        {
            try { Directory.Delete(Home, recursive: true); } catch { /* temp folder */ }
        }
    }

    private static JObject Plain(string command, string? type = null)
    {
        var entry = new JObject();
        if (type != null) entry["type"] = type;
        entry["command"] = command;
        entry["args"] = new JArray();
        return entry;
    }

    private static JObject Servers(string file, string key = "mcpServers")
        => (JObject)JObject.Parse(File.ReadAllText(file))[key]!;

    private static string[] Lines(string file)
        => File.ReadAllText(file).Replace("\r\n", "\n").Split('\n');

    private static List<string> Statuses(string report)
        => report.Split('\n')
            .Select(line => Regex.Match(line, @"^  .{16} (ok|missing|broken|other|old-name|error)\s"))
            .Where(m => m.Success).Select(m => m.Groups[1].Value).ToList();

    /// <summary>The five clients as an install of the old version left them, each beside other servers.</summary>
    private static void GivenTheOldNameEverywhere(Machine pc)
    {
        File.WriteAllText(pc.Desktop, new JObject
        {
            ["mcpServers"] = new JObject { ["revitcortex"] = Plain("c.exe"), [Old] = Plain(pc.OldExe), ["Revit"] = Plain("r.exe") },
            ["preferences"] = new JObject { ["theme"] = "dark" },
        }.ToString());

        var codeEntry = Plain(pc.OldExe, "stdio");
        codeEntry["env"] = new JObject();
        File.WriteAllText(pc.Code, new JObject
        {
            ["numStartups"] = 5,
            ["mcpServers"] = new JObject { [Old] = codeEntry, [Neighbour] = Plain("cad.exe", "stdio") },
        }.ToString());

        File.WriteAllText(pc.Cursor, new JObject
        {
            ["mcpServers"] = new JObject
            {
                ["Revit"] = new JObject { ["type"] = "stdio", ["command"] = pc.Launcher, ["args"] = new JArray("other-server.exe") },
                [Old] = new JObject { ["type"] = "stdio", ["command"] = pc.Launcher, ["args"] = new JArray(pc.OldExe) },
            },
        }.ToString());

        File.WriteAllText(pc.Codex,
            "model = \"gpt\"\n\n[mcp_servers.node_repl]\ncommand = \"node\"\n\n" +
            $"[mcp_servers.{Old}]\ncommand = '{pc.OldExe}'\nargs = []\n");

        File.WriteAllText(pc.Grok,
            "[mcp_servers.revit]\ncommand = \"npx\"\nenabled = true\n\n" +
            $"[mcp_servers.{Old}]\ncommand = '{pc.OldExe}'\nargs = []\nenabled = true\n\n" +
            $"[mcp_servers.{Neighbour}]\ncommand = \"cad.exe\"\n");
    }

    [Fact]
    public void Register_ReplacesTheOldNameInEveryClient_AndKeepsTheOtherServers()
    {
        using var pc = new Machine();
        GivenTheOldNameEverywhere(pc);

        var (code, output) = pc.Run("register");

        Assert.Equal(0, code);
        Assert.Equal(5, Regex.Matches(output, "replaced the old " + Regex.Escape(Old) + " entry").Count);
        Assert.Contains($"NOTE: This server is now called {New} (it was {Old})", output);

        // Claude Desktop: the new entry takes the old one's place; nothing else moves.
        var desktop = Servers(pc.Desktop);
        Assert.Equal(new[] { "revitcortex", New, "Revit" }, desktop.Properties().Select(p => p.Name));
        Assert.Equal(pc.Exe, desktop[New]!["command"]!.Value<string>());
        Assert.Equal("c.exe", desktop["revitcortex"]!["command"]!.Value<string>());
        Assert.Equal("dark", JObject.Parse(File.ReadAllText(pc.Desktop))["preferences"]!["theme"]!.Value<string>());

        // Claude Code (no CLI on this machine): user-scope entry, the neighbour untouched.
        var codeFile = JObject.Parse(File.ReadAllText(pc.Code));
        var claudeCode = (JObject)codeFile["mcpServers"]!;
        Assert.Null(claudeCode[Old]);
        Assert.Equal("stdio", claudeCode[New]!["type"]!.Value<string>());
        Assert.Equal(pc.Exe, claudeCode[New]!["command"]!.Value<string>());
        Assert.Equal("cad.exe", claudeCode[Neighbour]!["command"]!.Value<string>());
        Assert.Equal(5, codeFile["numStartups"]!.Value<int>());

        // Cursor: the user's launcher stays in front, only the server path is new.
        var cursor = Servers(pc.Cursor);
        Assert.Null(cursor[Old]);
        Assert.Equal("stdio", cursor[New]!["type"]!.Value<string>());
        Assert.Equal(pc.Launcher, cursor[New]!["command"]!.Value<string>());
        Assert.Equal(new[] { pc.Exe }, cursor[New]!["args"]!.Values<string>());
        Assert.Equal(new[] { "other-server.exe" }, cursor["Revit"]!["args"]!.Values<string>());

        // Codex and Grok: one table with the new name, the others verbatim.
        var codex = Lines(pc.Codex);
        Assert.DoesNotContain($"[mcp_servers.{Old}]", codex);
        Assert.Contains($"[mcp_servers.{New}]", codex);
        Assert.Contains($"command = '{pc.Exe}'", codex);
        Assert.Contains("model = \"gpt\"", codex);
        Assert.Contains("[mcp_servers.node_repl]", codex);

        var grok = Lines(pc.Grok);
        Assert.DoesNotContain($"[mcp_servers.{Old}]", grok);
        Assert.Single(grok, line => line == $"[mcp_servers.{New}]");
        Assert.Contains($"command = '{pc.Exe}'", grok);
        Assert.Contains($"[mcp_servers.{Neighbour}]", grok);
        Assert.Contains("command = \"cad.exe\"", grok);
        Assert.Contains("[mcp_servers.revit]", grok);

        // Every file was backed up before it changed.
        foreach (var file in new[] { pc.Desktop, pc.Code, pc.Cursor, pc.Codex, pc.Grok })
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(file)!, Path.GetFileName(file) + ".bak-arcmcp-*"));

        // Nothing is left to do: a second run changes no file.
        var second = pc.Run("register");
        Assert.DoesNotContain("registered", second.Output);
        Assert.Equal(5, Regex.Matches(second.Output, " unchanged ").Count);
        Assert.Equal(new[] { "ok", "ok", "ok", "ok", "ok" }, Statuses(pc.Run("status").Output));
    }

    [Fact]
    public void Register_AnEntryWithTheOldNameThatIsNotThisServer_IsLeftAlone()
    {
        using var pc = new Machine();
        File.WriteAllText(pc.Cursor, new JObject
        {
            ["mcpServers"] = new JObject { [Old] = Plain(@"C:\other\something.exe", "stdio") },
        }.ToString());
        File.WriteAllText(pc.Codex, $"[mcp_servers.{Old}]\ncommand = \"npx\"\nargs = [\"-y\", \"something\"]\n");

        var (_, output) = pc.Run("register");

        Assert.DoesNotContain("replaced the old", output);
        var cursor = Servers(pc.Cursor);
        Assert.Equal(@"C:\other\something.exe", cursor[Old]!["command"]!.Value<string>());
        Assert.Equal(pc.Exe, cursor[New]!["command"]!.Value<string>());
        var codex = Lines(pc.Codex);
        Assert.Contains($"[mcp_servers.{Old}]", codex);
        Assert.Contains("command = \"npx\"", codex);
        Assert.Contains($"[mcp_servers.{New}]", codex);
        Assert.Equal(new[] { "ok", "ok" }, Statuses(pc.Run("status").Output));
    }

    [Fact]
    public void Register_ALauncherThatNoLongerExists_IsNotKept()
    {
        using var pc = new Machine();
        var gone = Path.Combine(pc.Home, "tools", "removed", "HiddenLaunch.exe");
        File.WriteAllText(pc.Cursor, new JObject
        {
            ["mcpServers"] = new JObject
            {
                [Old] = new JObject { ["type"] = "stdio", ["command"] = gone, ["args"] = new JArray(pc.OldExe) },
            },
        }.ToString());

        Assert.Equal(new[] { "old-name" }, Statuses(pc.Run("status").Output));
        pc.Run("register");

        var cursor = Servers(pc.Cursor);
        Assert.Null(cursor[Old]);
        Assert.Equal(pc.Exe, cursor[New]!["command"]!.Value<string>());
        Assert.Empty((JArray)cursor[New]!["args"]!);
    }

    [Fact]
    public void Register_ALauncherFoundOnPath_IsKept()
    {
        using var pc = new Machine();
        File.WriteAllText(pc.Cursor, new JObject
        {
            ["mcpServers"] = new JObject
            {
                [New] = new JObject { ["command"] = "cmd", ["args"] = new JArray("/c", pc.OldExe, "--flag") },
            },
        }.ToString());

        pc.Run("register");

        var entry = Servers(pc.Cursor)[New]!;
        Assert.Equal("cmd", entry["command"]!.Value<string>());
        Assert.Equal(new[] { "/c", pc.Exe, "--flag" }, entry["args"]!.Values<string>());
        Assert.Equal(new[] { "ok" }, Statuses(pc.Run("status").Output));
    }

    [Fact]
    public void Status_FlagsTheOldName_UntilTheRegistrationRan()
    {
        using var pc = new Machine();
        GivenTheOldNameEverywhere(pc);

        var before = pc.Run("status");
        Assert.Equal(1, before.Code);
        Assert.Equal(new[] { "old-name", "old-name", "old-name", "old-name", "old-name" }, Statuses(before.Output));
        Assert.Contains($"Name in AI apps:  {New}", before.Output);

        pc.Run("register");
        var after = pc.Run("status");
        Assert.Equal(0, after.Code);
        Assert.Equal(new[] { "ok", "ok", "ok", "ok", "ok" }, Statuses(after.Output));
    }

    [Fact]
    public void Unregister_RemovesTheNewAndTheOldName_AndNothingElse()
    {
        using var pc = new Machine();
        GivenTheOldNameEverywhere(pc);
        // A half-migrated machine: Cursor already has the new name next to the old one.
        var cursorFile = JObject.Parse(File.ReadAllText(pc.Cursor));
        ((JObject)cursorFile["mcpServers"]!)[New] = Plain(pc.Exe, "stdio");
        File.WriteAllText(pc.Cursor, cursorFile.ToString());

        var (code, output) = pc.Run("unregister");

        Assert.Equal(0, code);
        Assert.Equal(5, Regex.Matches(output, " removed ").Count);
        Assert.Equal(new[] { "revitcortex", "Revit" }, Servers(pc.Desktop).Properties().Select(p => p.Name));
        Assert.Equal(new[] { Neighbour }, Servers(pc.Code).Properties().Select(p => p.Name));
        Assert.Equal(new[] { "Revit" }, Servers(pc.Cursor).Properties().Select(p => p.Name));
        var codex = Lines(pc.Codex);
        Assert.DoesNotContain(codex, line => line.Contains("ARCMCP.Server.exe"));
        Assert.Contains("[mcp_servers.node_repl]", codex);
        var grok = Lines(pc.Grok);
        Assert.DoesNotContain($"[mcp_servers.{Old}]", grok);
        Assert.Contains($"[mcp_servers.{Neighbour}]", grok);
        Assert.Contains("[mcp_servers.revit]", grok);
    }

    [Theory]
    [InlineData(@"C:\Program Files\X\Server\1.0.3\ARCMCP.Server.exe", true)]
    [InlineData(@"c:/tools/arcmcp.server.EXE", true)]
    [InlineData("\"C:\\a b\\ARCMCP.Server.exe\"", true)]
    [InlineData("ARCMCP.Server.exe", true)]
    [InlineData(@"C:\tools\HiddenLaunch.exe", false)]
    [InlineData(@"C:\tools\NotARCMCP.Server.exe", false)]
    [InlineData(@"C:\ARCMCP.Server.exe\other.exe", false)]
    [InlineData("--flag", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsServerPath_KnowsACopyOfThisServerByItsFileName(string? path, bool expected)
        => Assert.Equal(expected, ClientRegistrar.IsServerPath(path));
}
