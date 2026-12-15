using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Autodesk.Revit.DB;
using Newtonsoft.Json.Linq;
using ARCMCP.Core.Results;
using ARCMCP.Core.Security;
using ARCMCP.Core.Session;

namespace ARCMCP.Plugin.Communication;

/// <summary>
/// ARC MCP Revit: one TCP server per open Revit document. Each server gets the first
/// free port in the configured range every time its document opens, advertises
/// itself in ~/.arc-mcp/instances, and routes every request to its own document.
/// All public members are called on the Revit main thread except
/// <see cref="RouteFor"/>, which runs on socket worker threads.
/// </summary>
public sealed class DocumentServerManager
{
    public sealed class DocumentServer
    {
        internal DocumentServer(Document document, SocketService socket, InstanceInfo info)
        {
            Document = document;
            Socket = socket;
            Info = info;
        }

        public Document Document { get; }
        public SocketService Socket { get; }
        public InstanceInfo Info { get; }
        public int Port => Socket.Port;
        public bool IsOpen { get; internal set; } = true;
    }

    private readonly CortexRouter _router;
    private readonly string _revitVersion;
    private readonly int _processId;
    private readonly List<DocumentServer> _servers = new List<DocumentServer>();
    private readonly object _listLock = new object();

    // Serializes requests across every document's socket: the router, session and
    // external-event handler are shared, so two documents must never interleave.
    private readonly object _requestGate = new object();

    public DocumentServerManager(CortexRouter router, string revitVersion)
    {
        _router = router;
        _revitVersion = revitVersion;
        using var current = Process.GetCurrentProcess();
        _processId = current.Id;
    }

    /// <summary>Raised (main thread) whenever a server starts or stops.</summary>
    public event Action? Changed;

    public IReadOnlyList<DocumentServer> Servers
    {
        get { lock (_listLock) { return _servers.ToList(); } }
    }

    public DocumentServer? Find(Document? document)
    {
        if (document == null) return null;
        lock (_listLock)
        {
            return _servers.FirstOrDefault(s => CortexRouter.IsSameDocument(s.Document, document));
        }
    }

    public bool IsRunning(Document? document) => Find(document)?.Socket.IsRunning == true;

    /// <summary>Whether a document should get a server when it opens.</summary>
    public static bool IsEligible(Document? document, CortexSettings settings)
    {
        if (document == null || !document.IsValidObject) return false;
        if (document.IsLinked) return false;
        if (document.IsFamilyDocument && !settings.IncludeFamilyDocuments) return false;
        return true;
    }

    /// <summary>
    /// Starts a server for the document on the first free port of the range.
    /// Silent: never shows UI. Returns null when the range is exhausted.
    /// </summary>
    public DocumentServer? Start(Document document, bool markActive)
    {
        var existing = Find(document);
        if (existing != null)
        {
            if (markActive) MarkActive(document);
            return existing;
        }

        var settings = CortexSettings.Load();
        var (start, end) = settings.GetPortRange();
        var busy = GetListeningPorts();

        for (int port = start; port <= end; port++)
        {
            if (busy.Contains(port)) continue;

            var socket = new SocketService(
                (method, input) => RouteFor(document, method, input), port);
            try
            {
                socket.Start();
            }
            catch (SocketException ex)
            {
                Trace.WriteLine($"[ARCMCP] Port {port} busy ({ex.SocketErrorCode}), trying next.");
                continue;
            }

            var now = DateTime.UtcNow;
            var info = new InstanceInfo
            {
                Port = port,
                ProcessId = _processId,
                RevitVersion = _revitVersion,
                DocumentTitle = SafeTitle(document),
                DocumentPath = SafePath(document),
                IsFamily = document.IsFamilyDocument,
                StartedUtc = now,
                LastActiveUtc = markActive ? now : DateTime.MinValue,
            };
            var server = new DocumentServer(document, socket, info);
            lock (_listLock) { _servers.Add(server); }
            TryWrite(info);

            Trace.WriteLine($"[ARCMCP] Server started for '{info.DocumentTitle}' on port {port}.");
            Changed?.Invoke();
            return server;
        }

        Trace.WriteLine($"[ARCMCP] No free port in {start}-{end} for '{SafeTitle(document)}'.");
        return null;
    }

    public void Stop(Document? document)
    {
        var server = Find(document);
        if (server == null) return;

        lock (_listLock) { _servers.Remove(server); }
        server.IsOpen = false;
        server.Socket.Stop();
        InstanceRegistry.Delete(_processId, server.Port);
        Trace.WriteLine($"[ARCMCP] Server stopped for '{server.Info.DocumentTitle}' (port {server.Port}).");
        Changed?.Invoke();
    }

    public void StopAll()
    {
        List<DocumentServer> all;
        lock (_listLock)
        {
            all = _servers.ToList();
            _servers.Clear();
        }
        foreach (var server in all)
        {
            server.IsOpen = false;
            server.Socket.Stop();
        }
        InstanceRegistry.DeleteAllForProcess(_processId);
        if (all.Count > 0) Changed?.Invoke();
    }

    /// <summary>
    /// Marks the document as the one the user is working in, so MCP clients
    /// that did not pick a document explicitly follow it.
    /// </summary>
    public void MarkActive(Document? document)
    {
        var server = Find(document);
        if (server == null) return;
        server.Info.LastActiveUtc = DateTime.UtcNow;
        server.Info.DocumentTitle = SafeTitle(server.Document);
        server.Info.DocumentPath = SafePath(server.Document);
        TryWrite(server.Info);
    }

    /// <summary>Refreshes title/path after Save As.</summary>
    public void Refresh(Document? document)
    {
        var server = Find(document);
        if (server == null) return;
        server.Info.DocumentTitle = SafeTitle(server.Document);
        server.Info.DocumentPath = SafePath(server.Document);
        TryWrite(server.Info);
    }

    private CortexResult<object> RouteFor(Document document, string method, JObject input)
    {
        lock (_requestGate)
        {
            var server = Find(document);
            if (server == null || !server.IsOpen)
                return CortexResult<object>.Fail(CortexErrorCode.InvalidInput,
                    "The Revit document served on this port has been closed.",
                    suggestion: "Call list_revit_documents to see the documents that are open now.");

            return _router.Route(method, input, document);
        }
    }

    private void TryWrite(InstanceInfo info)
    {
        try
        {
            InstanceRegistry.Write(info);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[ARCMCP] Could not write instance registry: {ex.Message}");
        }
    }

    private static HashSet<int> GetListeningPorts()
    {
        try
        {
            return new HashSet<int>(IPGlobalProperties.GetIPGlobalProperties()
                .GetActiveTcpListeners().Select(ep => ep.Port));
        }
        catch
        {
            return new HashSet<int>();
        }
    }

    private static string SafeTitle(Document document)
    {
        try { return document.Title ?? ""; } catch { return ""; }
    }

    private static string SafePath(Document document)
    {
        try { return document.PathName ?? ""; } catch { return ""; }
    }
}
