using Newtonsoft.Json.Linq;
using ARCMCP.Core.Results;
using ARCMCP.Core.Session;
using ARCMCP.Core.Tools;

namespace ARCMCP.Plugin;

/// <summary>
/// ARC MCP Revit: internal no-op tool (never registered with the router, so it is not
/// exposed over MCP). Dispatching it with a target document makes
/// ToolExecutionHandler switch the session to that document on the Revit main
/// thread; the tool itself does nothing.
/// </summary>
internal sealed class DocumentSwitchTool : ICortexTool
{
    public static readonly DocumentSwitchTool Instance = new DocumentSwitchTool();

    public string Name => "__arcmcp_switch_document";
    public string Category => "Internal";
    public bool RequiresDocument => false;
    public bool IsDynamic => false;
    public string Description => "Internal: switch the session to the target document.";

    public CortexResult<object> Execute(JObject input, CortexSession session)
        => CortexResult<object>.Ok(new JObject { ["switched"] = true });
}
