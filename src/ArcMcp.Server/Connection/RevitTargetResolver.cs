using ArcMcp.Core.Session;

namespace ArcMcp.Server.Connection;

/// <summary>
/// ARC MCP: decides which Revit file (= which port) a tool call goes to.
/// Order: ARCMCP_PORT env pin, then the file picked with select_revit_document,
/// then the file the user was active in most recently.
/// </summary>
public sealed class RevitTargetResolver
{
    private readonly string? _registryFolder;
    private readonly Func<int, bool>? _isProcessAlive;
    private readonly object _lock = new();
    private (int Pid, int Port)? _selected;

    public RevitTargetResolver(string? registryFolder = null, Func<int, bool>? isProcessAlive = null)
    {
        _registryFolder = registryFolder;
        _isProcessAlive = isProcessAlive;
    }

    public static int? PinnedPort
    {
        get
        {
            var env = Environment.GetEnvironmentVariable("ARCMCP_PORT");
            return int.TryParse(env, out var p) && p > 0 && p <= 65535 ? p : null;
        }
    }

    public List<InstanceInfo> ListInstances()
        => InstanceRegistry.ReadAll(_registryFolder, _isProcessAlive)
            .OrderByDescending(i => i.LastActiveUtc)
            .ThenByDescending(i => i.StartedUtc)
            .ToList();

    /// <summary>The instance a call should go to, or null with a reason.</summary>
    public (InstanceInfo? Target, string? Error) Resolve()
    {
        var pinned = PinnedPort;
        var instances = ListInstances();

        if (pinned is int pin)
        {
            var match = instances.FirstOrDefault(i => i.Port == pin);
            return (match ?? new InstanceInfo { Port = pin, DocumentTitle = "(ARCMCP_PORT)" }, null);
        }

        if (instances.Count == 0)
            return (null, "No Revit file is served by ARC MCP right now. Open a project in Revit (2023-2027) " +
                          "with the ARC MCP add-in loaded; its server starts automatically. If it does not, " +
                          "click 'MCP Switch' on the ARC MCP ribbon panel.");

        lock (_lock)
        {
            if (_selected is { } sel)
            {
                var chosen = instances.FirstOrDefault(i => i.ProcessId == sel.Pid && i.Port == sel.Port);
                if (chosen != null) return (chosen, null);
                _selected = null; // that file was closed: fall back to the active one
            }
        }

        return (instances[0], null);
    }

    public bool IsSelected(InstanceInfo info)
    {
        lock (_lock)
        {
            return _selected is { } sel && sel.Pid == info.ProcessId && sel.Port == info.Port;
        }
    }

    public bool HasExplicitSelection
    {
        get { lock (_lock) { return _selected != null; } }
    }

    /// <summary>
    /// Pins the target by port, or by a case-insensitive part of the file title or path.
    /// "auto" (or empty) clears the pin so calls follow the active file again.
    /// </summary>
    public (InstanceInfo? Selected, string Message) Select(string? query)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            lock (_lock) { _selected = null; }
            return (null, "Selection cleared: tool calls follow the file that is active in Revit.");
        }

        var q = query.Trim();
        var instances = ListInstances();
        List<InstanceInfo> matches = int.TryParse(q, out var port)
            ? instances.Where(i => i.Port == port).ToList()
            : instances.Where(i =>
                    i.DocumentTitle.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    i.DocumentPath.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                .ToList();

        if (matches.Count == 0)
            return (null, $"No open Revit file matches '{q}'. Call list_revit_documents to see the open files.");
        if (matches.Count > 1)
            return (null, $"'{q}' matches {matches.Count} files: " +
                          string.Join("; ", matches.Select(m => $"{m.DocumentTitle} (port {m.Port}, Revit {m.RevitVersion})")) +
                          ". Use the port number to pick one.");

        var target = matches[0];
        lock (_lock) { _selected = (target.ProcessId, target.Port); }
        return (target, $"Selected '{target.DocumentTitle}' (Revit {target.RevitVersion}, port {target.Port}).");
    }
}
