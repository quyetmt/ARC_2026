using System.Reflection;
using Xunit;

namespace ARCMCP.Tests.Server;

/// <summary>
/// ARC MCP: the AI-client registration must only touch the arc-mcp table in TOML
/// configs (Codex, Grok Build) and keep every other server and setting verbatim.
/// </summary>
public class ClientRegistrarTests
{
    private static string RemoveTable(string text, out bool found)
    {
        var tomlAdapter = typeof(ARCMCP.Server.Registration.ClientRegistrar)
            .GetNestedType("TomlAdapter", BindingFlags.NonPublic)!;
        var method = tomlAdapter.GetMethod("RemoveTable", BindingFlags.NonPublic | BindingFlags.Static)!;
        var args = new object?[] { text, false };
        var result = (string)method.Invoke(null, args)!;
        found = (bool)args[1]!;
        return result;
    }

    [Fact]
    public void RemoveTable_KeepsOtherServersAndSettings()
    {
        var toml = string.Join("\n",
            "[cli]",
            "auto_update = true",
            "",
            "[mcp_servers.revit]",
            "command = \"npx\"",
            "args = [\"-y\", \"mcp-server-for-revit\"]",
            "",
            "[mcp_servers.arc-mcp]",
            "command = 'C:\\Program Files\\ARC\\ARC MCP\\Server\\1.0.0\\ARCMCP.Server.exe'",
            "args = []",
            "",
            "[mcp_servers.arc-mcp.env]",
            "X = \"1\"",
            "",
            "[ui]",
            "yolo = false");

        var result = RemoveTable(toml, out var found);

        Assert.True(found);
        Assert.DoesNotContain("arc-mcp", result);
        Assert.DoesNotContain("X = \"1\"", result);
        Assert.Contains("[mcp_servers.revit]", result);
        Assert.Contains("args = [\"-y\", \"mcp-server-for-revit\"]", result);
        Assert.Contains("[cli]", result);
        Assert.Contains("[ui]\nyolo = false", result);
    }

    [Fact]
    public void RemoveTable_NotPresent_ReturnsSameContent()
    {
        var toml = "[mcp_servers.revit]\ncommand = \"npx\"\n";
        var result = RemoveTable(toml, out var found);
        Assert.False(found);
        Assert.Equal(toml, result);
    }
}
