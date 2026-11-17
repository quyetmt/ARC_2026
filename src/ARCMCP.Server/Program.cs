using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;
using ARCMCP.Server.Connection;
using ARCMCP.Server.Registration;

// ARC MCP: "register" / "unregister" add or remove this server in the MCP config
// of every AI client found for the current user (used by the installer).
if (args.Length > 0 && (args[0].Equals("register", StringComparison.OrdinalIgnoreCase)
                        || args[0].Equals("unregister", StringComparison.OrdinalIgnoreCase)))
{
    return ClientRegistrar.Run(args);
}

var builder = Host.CreateApplicationBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
// ARCMCP_INSTANCES_DIR: test hook, read the per-file server registry from another folder
// so a smoke test can never reach a real Revit session.
var instancesDir = Environment.GetEnvironmentVariable("ARCMCP_INSTANCES_DIR");
builder.Services.AddSingleton(new RevitConnectionManager(
    new RevitTargetResolver(string.IsNullOrWhiteSpace(instancesDir) ? null : instancesDir)));
builder.Services
    .AddMcpServer(options =>
    {
        options.ServerInfo = new()
        {
            Name = "arc-mcp",
            Version = typeof(RevitConnectionManager).Assembly.GetName().Version?.ToString(3) ?? "1.0.0"
        };
        options.ServerInstructions =
            "ARC MCP exposes hundreds of dedicated Revit tools (Revit 2022-2027). Every open Revit file has its own " +
            "server port, and this session works on ONE file: the one picked with select_revit_document, otherwise the file " +
            "that was active in Revit when the session sent its first command. It stays on that file even when the user " +
            "activates or opens another Revit file; if that file is closed, calls fail until you select again. " +
            "When several files are open, call list_revit_documents first, make sure the target is the file the user means, " +
            "and bind to it with select_revit_document before changing anything. " +
            "ALWAYS prefer the dedicated tool that matches the task (parameters, filtering/queries, model statistics, " +
            "views, schedules, tags, dimensions, rebar, steel, IFC, Power BI). Destructive tools accept a dryRun option: " +
            "preview before committing. send_code_to_revit is a LAST RESORT: it runs C# inside Revit without any dialog; use it " +
            "only when no dedicated tool covers the operation, never for modal family editing (Document.EditFamily deadlocks from the " +
            "external-event context).";
    })
    .WithStdioServerTransport()
    .WithToolsFromAssembly();
await builder.Build().RunAsync();
return 0;
