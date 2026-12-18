using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Newtonsoft.Json;
using ARCMCP.Core.Results;

namespace ARCMCP.Core.Security;

/// <summary>
/// Append-only audit logger for tool operations.
/// Writes structured JSON lines to ~/.arc-mcp/audit.jsonl.
/// Designed for ISO 19650 accountability: who did what, when, on which elements.
/// <para>
/// Many loggers write the same file: every open Revit file has its own router and
/// execution handler, and every running Revit its own add-in. Writers in this process
/// take turns through one gate per file. A file held by another process (a second
/// Revit, or a program reading it without sharing) is retried for a moment; an entry
/// that still could not be written is kept in memory and goes out with the next one,
/// so it arrives late instead of being lost.
/// </para>
/// </summary>
public class AuditLogger
{
    /// <summary>One gate per audit file for the whole process, whatever the number of loggers.</summary>
    private static readonly ConcurrentDictionary<string, FileGate> Gates =
        new ConcurrentDictionary<string, FileGate>(StringComparer.OrdinalIgnoreCase);

    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    /// <summary>How long one entry waits for a file that another process is holding.</summary>
    private const int WaitBudgetMs = 500;

    /// <summary>
    /// After a wait ran out, later entries wait only <see cref="ShortWaitMs"/> for this long:
    /// a file that stays locked must not slow down every tool call.
    /// </summary>
    private const int ShortWaitPeriodMs = 5000;
    private const int ShortWaitMs = 50;

    /// <summary>Tries that only yield the processor, before the waits between tries begin.</summary>
    private const int QuickTries = 20;

    /// <summary>Upper bound for the entries kept in memory while the file is not writable.</summary>
    private const int MaxHeldChars = 2000000;

    private readonly string _logPath;
    private readonly FileGate _gate;

    public AuditLogger(string? logPath = null)
    {
        // ARCMCP_AUDIT_FILE: test hook, so automated tests never append to the user's real audit trail.
        var fromEnvironment = Environment.GetEnvironmentVariable("ARCMCP_AUDIT_FILE");
        _logPath = logPath
            ?? (string.IsNullOrWhiteSpace(fromEnvironment) ? null : fromEnvironment)
            ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".arc-mcp", "audit.jsonl");
        _gate = Gates.GetOrAdd(GateKey(_logPath), _ => new FileGate());
    }

    private static string GateKey(string path)
    {
        try { return Path.GetFullPath(path); }
        catch { return path; }
    }

    /// <summary>
    /// Log a tool execution to the audit trail (legacy overload, schema v1).
    /// </summary>
    public void Log(string toolName, string inputSummary, bool success,
        CortexErrorCode? errorCode = null, int elementsAffected = 0)
    {
        WriteEntry(new AuditEntry
        {
            Timestamp = DateTime.UtcNow.ToString("o"),
            Tool = toolName,
            InputSummary = Truncate(inputSummary, 500),
            Result = success ? "ok" : "fail",
            ErrorCode = errorCode?.ToString(),
            ElementsAffected = elementsAffected
        }, toolName);
    }

    /// <summary>
    /// Log a tool execution with performance data and optional send_code_to_revit
    /// snippet/hash (schema v2). Used by CortexRouter so rclog can diagnose
    /// perf bottlenecks and token-heavy tools.
    /// errorMessage is the human-readable failure detail (truncated to 200 chars)
    /// and lets triage distinguish e.g. "Unhandled exception: NRE" from
    /// "No result from tool execution" when both surface as Unknown.
    /// </summary>
    public void LogWithPerf(string toolName, string inputSummary, bool success,
        CortexErrorCode? errorCode = null, int elementsAffected = 0,
        long? durationMs = null, long? responseBytes = null,
        string? codeSnippet = null, string? codeHash = null,
        string? errorMessage = null)
    {
        WriteEntry(new AuditEntryV2
        {
            Timestamp = DateTime.UtcNow.ToString("o"),
            SchemaVersion = 2,
            Tool = toolName,
            InputSummary = Truncate(inputSummary, 500),
            Result = success ? "ok" : "fail",
            ErrorCode = errorCode?.ToString(),
            ErrorMessage = success ? null : Truncate(errorMessage ?? "", 200),
            ElementsAffected = elementsAffected,
            DurationMs = durationMs,
            ResponseBytes = responseBytes,
            CodeSnippet = codeSnippet,
            CodeHash = codeHash
        }, toolName);
    }

    private void WriteEntry(object entry, string toolName)
    {
        var json = JsonConvert.SerializeObject(entry, Formatting.None);

        try
        {
            lock (_gate)
            {
                var dir = Path.GetDirectoryName(_logPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                if (AppendWhenFree(json + Environment.NewLine)) return;
            }
        }
        catch
        {
            // Audit logging must never crash the application.
        }

        Trace.WriteLine($"[ARCMCP] Audit log entry for tool '{toolName}' was not written now");
    }

    /// <summary>
    /// Appends the entry, together with any entries held back earlier. When the file is in use
    /// by someone else it tries again for up to <see cref="WaitBudgetMs"/>; if the file stays
    /// busy the entry is held in memory for the next call and false is returned.
    /// Called under the gate.
    /// </summary>
    private bool AppendWhenFree(string text)
    {
        var started = Clock.ElapsedMilliseconds;
        var budget = started < _gate.ShortWaitUntilMs ? ShortWaitMs : WaitBudgetMs;
        var held = _gate.Held;
        var payload = held.Length == 0 ? text : held.ToString() + text;
        var tries = 0;
        var pause = 2;
        while (true)
        {
            try
            {
                File.AppendAllText(_logPath, payload);
                held.Clear();
                _gate.ShortWaitUntilMs = 0;
                return true;
            }
            catch (IOException ex) when (IsInUse(ex))
            {
                if (Clock.ElapsedMilliseconds - started >= budget)
                {
                    _gate.ShortWaitUntilMs = Clock.ElapsedMilliseconds + ShortWaitPeriodMs;
                    if (held.Length + text.Length <= MaxHeldChars) held.Append(text);
                    return false;
                }

                // Another writer holds the file for well under a millisecond: yield first,
                // and only start waiting when that did not help.
                if (++tries <= QuickTries)
                {
                    Thread.Yield();
                }
                else
                {
                    Thread.Sleep(pause);
                    pause = Math.Min(pause * 2, 40);
                }
            }
        }
    }

    /// <summary>ERROR_SHARING_VIOLATION (32) or ERROR_LOCK_VIOLATION (33): somebody else has the file open.</summary>
    private static bool IsInUse(IOException ex)
    {
        var code = ex.HResult & 0xFFFF;
        return code == 32 || code == 33;
    }

    /// <summary>What the loggers of one audit file share. Its fields are used under the lock on it.</summary>
    private sealed class FileGate
    {
        /// <summary>Until this moment (on <see cref="Clock"/>) a busy file is waited for only briefly.</summary>
        public long ShortWaitUntilMs;

        /// <summary>Entries that could not be written yet, complete lines in the order they were logged.</summary>
        public readonly System.Text.StringBuilder Held = new System.Text.StringBuilder();
    }

    private static string Truncate(string value, int maxLength)
    {
        if (string.IsNullOrEmpty(value)) return "";
        return value.Length <= maxLength ? value : value.Substring(0, maxLength) + "...";
    }

    private class AuditEntry
    {
        [JsonProperty("ts")] public string Timestamp { get; set; } = "";
        [JsonProperty("tool")] public string Tool { get; set; } = "";
        [JsonProperty("input_summary")] public string InputSummary { get; set; } = "";
        [JsonProperty("result")] public string Result { get; set; } = "";
        [JsonProperty("error_code", NullValueHandling = NullValueHandling.Ignore)]
        public string? ErrorCode { get; set; }
        [JsonProperty("elements_affected")] public int ElementsAffected { get; set; }
    }

    private class AuditEntryV2
    {
        [JsonProperty("ts")] public string Timestamp { get; set; } = "";
        [JsonProperty("v")] public int SchemaVersion { get; set; }
        [JsonProperty("tool")] public string Tool { get; set; } = "";
        [JsonProperty("input_summary")] public string InputSummary { get; set; } = "";
        [JsonProperty("result")] public string Result { get; set; } = "";
        [JsonProperty("error_code", NullValueHandling = NullValueHandling.Ignore)]
        public string? ErrorCode { get; set; }
        [JsonProperty("error_message", NullValueHandling = NullValueHandling.Ignore)]
        public string? ErrorMessage { get; set; }
        [JsonProperty("elements_affected")] public int ElementsAffected { get; set; }
        [JsonProperty("duration_ms", NullValueHandling = NullValueHandling.Ignore)]
        public long? DurationMs { get; set; }
        [JsonProperty("response_bytes", NullValueHandling = NullValueHandling.Ignore)]
        public long? ResponseBytes { get; set; }
        [JsonProperty("code_snippet", NullValueHandling = NullValueHandling.Ignore)]
        public string? CodeSnippet { get; set; }
        [JsonProperty("code_hash", NullValueHandling = NullValueHandling.Ignore)]
        public string? CodeHash { get; set; }
    }
}
