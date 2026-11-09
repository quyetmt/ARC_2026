using System.ComponentModel;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ArcMcp.Server.Connection;

namespace ArcMcp.Server.Tools;

/// <summary>
/// ARC MCP: every open Revit file has its own server/port. These tools let the AI
/// see which files are open and pick the one to work on.
/// </summary>
[McpServerToolType]
public static class DocumentTools
{
    [McpServerTool(Name = "list_revit_documents"), Description(
        "List the Revit files that ARC MCP serves right now (one port per open file, across every running Revit 2023-2027). " +
        "Shows which file tool calls currently go to. Call this first when several files are open.")]
    public static string ListRevitDocuments(RevitConnectionManager revit)
    {
        var resolver = revit.Resolver;
        var instances = resolver.ListInstances();
        var (target, error) = resolver.Resolve();

        var docs = new JArray(instances.Select(i => new JObject
        {
            ["port"] = i.Port,
            ["title"] = i.DocumentTitle,
            ["path"] = i.DocumentPath,
            ["revitVersion"] = i.RevitVersion,
            ["isFamily"] = i.IsFamily,
            ["processId"] = i.ProcessId,
            ["lastActiveUtc"] = i.LastActiveUtc == DateTime.MinValue ? null : i.LastActiveUtc,
            ["isTarget"] = target != null && target.Port == i.Port && target.ProcessId == i.ProcessId,
        }));

        var result = new JObject
        {
            ["documents"] = docs,
            ["count"] = instances.Count,
            ["targetMode"] = RevitTargetResolver.PinnedPort != null ? "pinned by ARCMCP_PORT"
                : resolver.HasExplicitSelection ? "selected with select_revit_document"
                : "follows the file active in Revit",
        };
        if (target != null) result["targetPort"] = target.Port;
        if (error != null) result["message"] = error;
        return result.ToString(Formatting.Indented);
    }

    [McpServerTool(Name = "select_revit_document"), Description(
        "Choose which open Revit file the following tool calls work on. Pass the port number, or part of the file name or path. " +
        "Pass 'auto' to go back to following the file that is active in Revit.")]
    public static string SelectRevitDocument(
        RevitConnectionManager revit,
        [Description("Port number, part of the file title/path, or 'auto'")] string document)
    {
        var (selected, message) = revit.Resolver.Select(document);
        var result = new JObject
        {
            ["success"] = selected != null || document.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase),
            ["message"] = message,
        };
        if (selected != null)
        {
            result["port"] = selected.Port;
            result["title"] = selected.DocumentTitle;
            result["revitVersion"] = selected.RevitVersion;
        }
        return result.ToString(Formatting.Indented);
    }
}
