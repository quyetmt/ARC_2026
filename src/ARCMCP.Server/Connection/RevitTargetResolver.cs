using ARCMCP.Core.Session;

namespace ARCMCP.Server.Connection;

public enum TargetMode
{
    /// <summary>ARCMCP_PORT pins this server process to one port.</summary>
    Pinned,
    /// <summary>The AI picked the file with select_revit_document.</summary>
    Selected,
    /// <summary>The session is bound to the first file it sent a command to.</summary>
    Bound,
    /// <summary>No command sent yet: the next one binds to the file active in Revit.</summary>
    Unbound,
}

public sealed class TargetResolution
{
    public InstanceInfo? Target { get; init; }
    public TargetMode Mode { get; init; }
    public string? ErrorCode { get; init; }
    public string? Error { get; init; }
    /// <summary>Set when this call bound (or re-bound) the session to a file.</summary>
    public string? Note { get; init; }
}

/// <summary>
/// ARC MCP Revit: decides which Revit file (= which port) a tool call goes to.
///
/// A session STICKS to one file. Order: ARCMCP_PORT env pin, then the file the
/// session is bound to (picked with select_revit_document, or the file that was
/// active in Revit when the session sent its first command). The binding does
/// not follow the user around: activating another Revit window or opening
/// another file never redirects a running session (2026-11-17: a batch meant for
/// a Revit 2022 file was sent to a Revit 2027 file the user had just opened).
/// When the bound file closes, calls fail with a clear error instead of silently
/// moving to another file.
/// One resolver lives in one server process, i.e. one AI session/connection.
/// </summary>
public sealed class RevitTargetResolver
{
    private sealed record Binding(int Pid, int Port, DateTime StartedUtc, string Title, string Path, bool Explicit);

    private readonly string? _registryFolder;
    private readonly Func<int, bool>? _isProcessAlive;
    private readonly object _lock = new();
    private Binding? _binding;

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

    /// <summary>Open files, most recently active in Revit first.</summary>
    public List<InstanceInfo> ListInstances()
        => InstanceRegistry.ReadAll(_registryFolder, _isProcessAlive)
            .OrderByDescending(i => i.LastActiveUtc)
            .ThenByDescending(i => i.StartedUtc)
            .ToList();

    /// <summary>Where a command would go right now, without binding the session.</summary>
    public TargetResolution Peek() => ResolveCore(bind: false);

    /// <summary>Where this command goes. Binds the session on its first command.</summary>
    public TargetResolution ResolveForCommand() => ResolveCore(bind: true);

    /// <summary>Tuple form of <see cref="ResolveForCommand"/>.</summary>
    public (InstanceInfo? Target, string? Error) Resolve()
    {
        var resolution = ResolveForCommand();
        return (resolution.Target, resolution.Error);
    }

    public bool HasExplicitSelection
    {
        get { lock (_lock) { return _binding is { Explicit: true }; } }
    }

    private TargetResolution ResolveCore(bool bind)
    {
        var instances = ListInstances();

        if (PinnedPort is int pin)
        {
            var match = instances.FirstOrDefault(i => i.Port == pin);
            return new TargetResolution
            {
                Target = match ?? new InstanceInfo { Port = pin, DocumentTitle = "(ARCMCP_PORT)" },
                Mode = TargetMode.Pinned,
            };
        }

        lock (_lock)
        {
            if (_binding is { } bound)
            {
                var mode = bound.Explicit ? TargetMode.Selected : TargetMode.Bound;

                // Same server instance (pid + port + start time): a different file that later
                // takes the same port in the same Revit does NOT match.
                var same = instances.FirstOrDefault(i =>
                    i.ProcessId == bound.Pid && i.Port == bound.Port && i.StartedUtc == bound.StartedUtc);
                if (same != null)
                    return new TargetResolution { Target = same, Mode = mode };

                // The same saved file served again (MCP Switch toggled, file or Revit reopened).
                var reopened = string.IsNullOrEmpty(bound.Path)
                    ? new List<InstanceInfo>()
                    : instances.Where(i => string.Equals(i.DocumentPath, bound.Path, StringComparison.OrdinalIgnoreCase)).ToList();
                if (reopened.Count == 1)
                {
                    var again = reopened[0];
                    if (bind) _binding = ToBinding(again, bound.Explicit);
                    return new TargetResolution
                    {
                        Target = again,
                        Mode = mode,
                        Note = bind ? $"'{again.DocumentTitle}' was reopened: this session continues on it (Revit {again.RevitVersion}, port {again.Port})." : null,
                    };
                }

                return new TargetResolution
                {
                    Mode = mode,
                    ErrorCode = "RevitDocumentClosed",
                    Error = $"The Revit file this session was working on ('{bound.Title}', port {bound.Port}) is no longer open, so nothing was sent. " +
                            (instances.Count == 0
                                ? "No Revit file is served by ARC MCP Revit right now. "
                                : "Open files now: " + Describe(instances) + ". ") +
                            "Call select_revit_document with a port to continue on another file, or with 'auto' to bind to the file that is active in Revit.",
                };
            }

            if (instances.Count == 0)
            {
                return new TargetResolution
                {
                    Mode = TargetMode.Unbound,
                    ErrorCode = "NoRevitDocument",
                    Error = "No Revit file is served by ARC MCP Revit right now. Open a project in Revit (2022-2027) " +
                            "with the ARC MCP Revit add-in loaded; its server starts automatically. If it does not, " +
                            "click 'MCP Switch' on the ARC MCP Revit ribbon panel.",
                };
            }

            var active = instances[0];
            if (!bind)
                return new TargetResolution { Target = active, Mode = TargetMode.Unbound };

            _binding = ToBinding(active, isExplicit: false);
            return new TargetResolution
            {
                Target = active,
                Mode = TargetMode.Bound,
                Note = instances.Count > 1
                    ? $"This session is now bound to '{active.DocumentTitle}' (Revit {active.RevitVersion}, port {active.Port}), the file active in Revit. " +
                      $"{instances.Count - 1} other file(s) are open: " + Describe(instances.Skip(1)) +
                      ". It stays on this file; call select_revit_document to work on another one."
                    : null,
            };
        }
    }

    /// <summary>
    /// Binds the session to a file by port, or by a case-insensitive part of the file title or
    /// path. "auto" (or empty) releases the binding: the next command binds to the file that is
    /// active in Revit at that moment.
    /// </summary>
    public (InstanceInfo? Selected, string Message) Select(string? query)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            lock (_lock) { _binding = null; }
            return (null, "Binding released: the next command binds this session to the file that is active in Revit at that moment, and stays on it.");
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
            return (null, $"'{q}' matches {matches.Count} files: " + Describe(matches) + ". Use the port number to pick one.");

        var target = matches[0];
        lock (_lock) { _binding = ToBinding(target, isExplicit: true); }
        return (target, $"Selected '{target.DocumentTitle}' (Revit {target.RevitVersion}, port {target.Port}). This session stays on this file.");
    }

    private static Binding ToBinding(InstanceInfo info, bool isExplicit)
        => new(info.ProcessId, info.Port, info.StartedUtc, info.DocumentTitle, info.DocumentPath, isExplicit);

    private static string Describe(IEnumerable<InstanceInfo> instances)
        => string.Join("; ", instances.Select(i => $"'{i.DocumentTitle}' (Revit {i.RevitVersion}, port {i.Port})"));
}
