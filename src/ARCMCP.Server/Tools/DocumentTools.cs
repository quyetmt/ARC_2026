using System.ComponentModel;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ARCMCP.Server.Connection;

namespace ARCMCP.Server.Tools;

/// <summary>
/// ARC MCP Revit: every open Revit file has its own server/port, and a session stays on
/// one file. These tools let the AI see which files are open, which one it is
/// bound to, and pick another one.
/// </summary>
[McpServerToolType]
public static class DocumentTools
{
    [McpServerTool(Name = "list_revit_documents"), Description(
        "List the Revit files that ARC MCP Revit serves right now (one port per open file, across every running Revit 2022-2027) and show which " +
        "file this session's tool calls go to. A session stays on ONE file: the one picked with select_revit_document, otherwise the file that " +
        "was active in Revit when the session sent its first command. It does not follow the user to another Revit window. " +
        "Call this first when several files are open, and before a batch of changes.")]
    public static string ListRevitDocuments(RevitConnectionManager revit)
    {
        var resolver = revit.Resolver;
        var instances = resolver.ListInstances();
        var resolution = resolver.Peek();
        var target = resolution.Target;

        var docs = new JArray(instances.Select((i, index) => new JObject
        {
            ["port"] = i.Port,
            ["title"] = i.DocumentTitle,
            ["path"] = i.DocumentPath,
            ["revitVersion"] = i.RevitVersion,
            ["isFamily"] = i.IsFamily,
            ["processId"] = i.ProcessId,
            ["lastActiveUtc"] = i.LastActiveUtc == DateTime.MinValue ? null : i.LastActiveUtc,
            ["isActiveInRevit"] = index == 0,
            ["isTarget"] = target != null && target.Port == i.Port && target.ProcessId == i.ProcessId,
        }));

        var result = new JObject
        {
            ["documents"] = docs,
            ["count"] = instances.Count,
            ["targetMode"] = resolution.Mode switch
            {
                TargetMode.Pinned => "pinned by ARCMCP_PORT",
                TargetMode.Selected => "selected with select_revit_document (this session stays on this file)",
                TargetMode.Bound => "bound to the first file this session used (stays on it; select_revit_document to change)",
                _ => "not bound yet: the next command binds this session to the file active in Revit at that moment",
            },
        };
        if (target != null) result["targetPort"] = target.Port;
        if (resolution.Error != null) result["message"] = resolution.Error;
        return result.ToString(Formatting.Indented);
    }

    [McpServerTool(Name = "select_revit_document"), Description(
        "Bind this session to one open Revit file: the following tool calls go to that file and stay on it, whatever the user activates in Revit. " +
        "Pass the port number, or part of the file name or path. Pass 'auto' to release the binding: the next command then binds to the file " +
        "that is active in Revit at that moment. If the bound file is closed, calls fail until you select again.")]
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
