using System.Reflection;
using ARCMCP.Server.Registration;
using Xunit;

namespace ARCMCP.Tests.Server;

/// <summary>
/// ARC MCP Revit: the AI-client registration must only touch its own table in TOML
/// configs (Codex, Grok Build) and keep every other server and setting verbatim.
/// The table of the old name and the table of the new name are two tables:
/// removing one never takes the other, nor a server whose name merely starts alike.
/// </summary>
public class ClientRegistrarTests
{
    private const string New = ClientRegistrar.ServerName;
    private static readonly string Old = ClientRegistrar.LegacyServerNames[0];

    private static string RemoveTable(string text, string name, out bool found)
    {
        var tomlAdapter = typeof(ClientRegistrar).GetNestedType("TomlAdapter", BindingFlags.NonPublic)!;
        var method = tomlAdapter.GetMethod("RemoveTable", BindingFlags.NonPublic | BindingFlags.Static)!;
        var args = new object?[] { text, name, false };
        var result = (string)method.Invoke(null, args)!;
        found = (bool)args[2]!;
        return result;
    }

    private static string Sample() => string.Join("\n",
        "[cli]",
        "auto_update = true",
        "",
        "[mcp_servers.revit]",
        "command = \"npx\"",
        "args = [\"-y\", \"mcp-server-for-revit\"]",
        "",
        $"[mcp_servers.{Old}]",
        "command = 'C:\\Program Files\\Old\\Server.exe'",
        "args = []",
        "",
        $"[mcp_servers.{Old}.env]",
        "OLD = \"1\"",
        "",
        $"[mcp_servers.{New}]",
        "command = 'C:\\Program Files\\New\\Server.exe'",
        "args = []",
        "",
        $"[mcp_servers.{New}.env]",
        "NEW = \"1\"",
        "",
        $"[mcp_servers.{Old}-cad]",
        "command = \"cad.exe\"",
        "",
        "[ui]",
        "yolo = false");

    [Fact]
    public void RemoveTable_NewName_KeepsTheOldNameAndEverythingElse()
    {
        var result = RemoveTable(Sample(), New, out var found);

        Assert.True(found);
        Assert.DoesNotContain($"[mcp_servers.{New}]", result);
        Assert.DoesNotContain("NEW = \"1\"", result);
        Assert.Contains($"[mcp_servers.{Old}]\ncommand = 'C:\\Program Files\\Old\\Server.exe'", result);
        Assert.Contains("OLD = \"1\"", result);
        Assert.Contains($"[mcp_servers.{Old}-cad]\ncommand = \"cad.exe\"", result);
        Assert.Contains("[mcp_servers.revit]", result);
        Assert.Contains("args = [\"-y\", \"mcp-server-for-revit\"]", result);
        Assert.Contains("[cli]", result);
        Assert.Contains("[ui]\nyolo = false", result);
    }

    [Fact]
    public void RemoveTable_OldName_KeepsTheNewNameAndServersNamedAlike()
    {
        var result = RemoveTable(Sample(), Old, out var found);

        Assert.True(found);
        Assert.DoesNotContain($"[mcp_servers.{Old}]", result);
        Assert.DoesNotContain("OLD = \"1\"", result);
        Assert.Contains($"[mcp_servers.{New}]\ncommand = 'C:\\Program Files\\New\\Server.exe'", result);
        Assert.Contains("NEW = \"1\"", result);
        Assert.Contains($"[mcp_servers.{Old}-cad]\ncommand = \"cad.exe\"", result);
        Assert.Contains("[mcp_servers.revit]", result);
        Assert.Contains("[ui]\nyolo = false", result);
    }

    [Fact]
    public void RemoveTable_NotPresent_ReturnsSameContent()
    {
        var toml = "[mcp_servers.revit]\ncommand = \"npx\"\n";
        var result = RemoveTable(toml, New, out var found);
        Assert.False(found);
        Assert.Equal(toml, result);
    }
}
