using System.Net.Sockets;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ARCMCP.Server.Connection;

/// <summary>
/// TCP bridge to the ARCMCP plugin running inside Revit.
/// Sends JSON-RPC requests and reads line-delimited responses.
/// </summary>
public sealed class RevitBridge : IDisposable
{
    private readonly string _host;
    private readonly int _port;
    private readonly TimeSpan _commandTimeout;
    private TcpClient? _client;
    private StreamReader? _reader;
    private StreamWriter? _writer;
    private int _requestCounter;

    public RevitBridge(string host = "127.0.0.1", int port = 8080, int commandTimeoutSeconds = 300)
    {
        _host = host;
        _port = port;
        _commandTimeout = TimeSpan.FromSeconds(commandTimeoutSeconds);
    }

    private async Task EnsureConnectedAsync(CancellationToken ct)
    {
        if (_client is { Connected: true }) return;

        Disconnect();
        _client = new TcpClient();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            await _client.ConnectAsync(_host, _port, cts.Token);
        }
        catch (SocketException ex)
        {
            throw new InvalidOperationException(
                $"Cannot connect to Revit on {_host}:{_port}. " +
                $"The file served on that port may have just closed. Call list_revit_documents to see " +
                $"the open files, or click 'MCP Switch' on the ARC MCP Revit ribbon panel. " +
                $"(SocketError: {ex.SocketErrorCode})", ex);
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException(
                $"Timed out connecting to Revit on {_host}:{_port}. " +
                $"Make sure Revit is open and the ARC MCP Revit plugin is active.");
        }
        var stream = _client.GetStream();
        _reader = new StreamReader(stream, Encoding.UTF8);
        _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
    }

    /// <summary>
    /// Send a JSON-RPC command to the Revit plugin and return the result.
    /// Opens a TCP connection per call (same pattern as the TS server).
    /// </summary>
    public async Task<JToken> SendCommandAsync(string method, JObject parameters, CancellationToken ct = default)
    {
        await EnsureConnectedAsync(ct);

        var id = Interlocked.Increment(ref _requestCounter).ToString();
        var request = new JObject
        {
            ["jsonrpc"] = "2.0",
            ["method"] = method,
            ["params"] = parameters,
            ["id"] = id
        };

        await _writer!.WriteLineAsync(request.ToString(Formatting.None));

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(_commandTimeout);

        while (!cts.Token.IsCancellationRequested)
        {
            var line = await _reader!.ReadLineAsync(cts.Token);
            if (line == null) throw new IOException("Connection closed by Revit plugin");

            var response = JObject.Parse(line);
            if (response["id"]?.ToString() != id) continue;

            if (response["error"] != null)
            {
                // The plugin uses JSON-RPC `error` as a semantic application-failure channel
                // (CortexResult.Fail). MCP clients render any thrown exception as an opaque
                // "An error occurred invoking <tool>", hiding code/message/suggestion from the
                // model. So we surface the structured CortexError as a normal application
                // payload {"success": false, "error": {...}} that flows through to the LLM.
                var err = response["error"]!;
                var errorPayload = err["data"] is JObject structured
                    ? (JToken)structured.DeepClone()
                    : new JObject
                    {
                        ["message"] = err["message"]?.ToString() ?? "Unknown Revit error"
                    };
                return new JObject
                {
                    ["success"] = false,
                    ["error"] = errorPayload
                };
            }

            return response["result"] ?? JValue.CreateNull();
        }

        throw new TimeoutException($"Command '{method}' timed out after {_commandTimeout.TotalSeconds}s");
    }

    private void Disconnect()
    {
        _reader?.Dispose();
        _writer?.Dispose();
        _client?.Dispose();
        _reader = null;
        _writer = null;
        _client = null;
    }

    public void Dispose() => Disconnect();
}

/// <summary>
/// Manages a per-request TCP connection to the Revit plugin.
/// Serializes access (only one command at a time, like the TS mutex).
/// ARC MCP Revit: the port is resolved on every call through <see cref="RevitTargetResolver"/>:
/// the session stays on the file it is bound to and never follows the user to another one.
/// </summary>
public sealed class RevitConnectionManager
{
    private readonly SemaphoreSlim _mutex = new(1, 1);

    public RevitConnectionManager(RevitTargetResolver resolver)
    {
        Resolver = resolver;
    }

    public RevitTargetResolver Resolver { get; }

    public async Task<JToken> ExecuteAsync(string method, JObject parameters, CancellationToken ct = default)
        => await ExecuteAsync(method, parameters, commandTimeoutSeconds: 300, ct);

    /// <summary>
    /// Overload with explicit command timeout, used for long-running operations
    /// such as IFC export on large models.
    /// </summary>
    public async Task<JToken> ExecuteAsync(string method, JObject parameters, int commandTimeoutSeconds, CancellationToken ct = default)
    {
        await _mutex.WaitAsync(ct);
        try
        {
            var resolution = Resolver.ResolveForCommand();
            var target = resolution.Target;
            if (target == null)
            {
                return new JObject
                {
                    ["success"] = false,
                    ["error"] = new JObject
                    {
                        ["code"] = resolution.ErrorCode ?? "NoRevitDocument",
                        ["message"] = resolution.Error,
                    }
                };
            }

            using var bridge = new RevitBridge(port: target.Port, commandTimeoutSeconds: commandTimeoutSeconds);
            var result = await bridge.SendCommandAsync(method, parameters, ct);

            // Tell the AI once which file this session got bound to (only when it matters:
            // several files open, or the bound file was reopened).
            if (resolution.Note != null && result is JObject json && json["arcMcpNote"] == null)
                json["arcMcpNote"] = resolution.Note;
            return result;
        }
        finally
        {
            _mutex.Release();
        }
    }
}
