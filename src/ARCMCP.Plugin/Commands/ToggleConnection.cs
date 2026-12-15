using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System;

namespace ARCMCP.Plugin.Commands;

/// <summary>
/// ARC MCP Revit "MCP Switch": starts or stops the server of the ACTIVE file only.
/// Servers of other open files are not touched. Servers also start on their own
/// when a file opens (Settings > Auto start).
/// </summary>
[Transaction(TransactionMode.Manual)]
public class ToggleConnection : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        try
        {
            var app = ARCMCPApp.Instance;
            if (app?.Servers == null)
            {
                TaskDialog.Show("ARC MCP Revit", "ARC MCP Revit is not initialized.");
                return Result.Failed;
            }

            var doc = commandData.Application.ActiveUIDocument?.Document;
            if (doc == null)
            {
                TaskDialog.Show("ARC MCP Revit", "Open a Revit file first.");
                return Result.Cancelled;
            }

            if (app.Servers.IsRunning(doc))
            {
                var port = app.GetPortFor(doc);
                app.StopService(doc);
                TaskDialog.Show("ARC MCP Revit", $"Server of '{doc.Title}' stopped (port {port}).");
            }
            else
            {
                app.StartService(doc);
                var port = app.GetPortFor(doc);
                TaskDialog.Show("ARC MCP Revit", port > 0
                    ? $"Server of '{doc.Title}' started on port {port}."
                    : "No free port in the configured range. Change the range in ARC MCP Revit Settings.");
            }

            return Result.Succeeded;
        }
        catch (Exception ex)
        {
            message = ex.Message;
            return Result.Failed;
        }
    }
}
