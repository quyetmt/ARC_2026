using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Newtonsoft.Json;

namespace ARCMCP.Core.Session;

/// <summary>
/// One running per-document server, as advertised by the Revit plugin in
/// ~/.arc-mcp/instances/{pid}-{port}.json. The MCP server reads these files to
/// find which port serves which Revit file.
/// </summary>
public sealed class InstanceInfo
{
    [JsonProperty("port")] public int Port { get; set; }
    [JsonProperty("pid")] public int ProcessId { get; set; }
    [JsonProperty("revitVersion")] public string RevitVersion { get; set; } = "";
    [JsonProperty("documentTitle")] public string DocumentTitle { get; set; } = "";
    [JsonProperty("documentPath")] public string DocumentPath { get; set; } = "";
    [JsonProperty("isFamily")] public bool IsFamily { get; set; }
    [JsonProperty("startedUtc")] public DateTime StartedUtc { get; set; }
    [JsonProperty("lastActiveUtc")] public DateTime LastActiveUtc { get; set; }

    [JsonIgnore] public string FilePath { get; set; } = "";
}

/// <summary>
/// File-based registry of per-document servers. Writers: the Revit plugin.
/// Readers: the MCP server. Each entry is one small JSON file so concurrent
/// Revit processes never contend on a shared file.
/// </summary>
public static class InstanceRegistry
{
    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".arc-mcp", "instances");

    public static string GetFilePath(int processId, int port, string? folder = null)
        => Path.Combine(folder ?? DefaultFolder, $"{processId}-{port}.json");

    /// <summary>Writes (or rewrites) an entry atomically: temp file, then replace.</summary>
    public static void Write(InstanceInfo info, string? folder = null)
    {
        var dir = folder ?? DefaultFolder;
        Directory.CreateDirectory(dir);
        var target = GetFilePath(info.ProcessId, info.Port, dir);
        var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temp, JsonConvert.SerializeObject(info, Formatting.Indented));
        try
        {
            if (File.Exists(target))
                File.Replace(temp, target, null);
            else
                File.Move(temp, target);
        }
        finally
        {
            if (File.Exists(temp))
            {
                try { File.Delete(temp); } catch { /* best effort */ }
            }
        }
        info.FilePath = target;
    }

    public static void Delete(int processId, int port, string? folder = null)
    {
        try
        {
            var path = GetFilePath(processId, port, folder);
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Best effort: a leftover entry is pruned by ReadAll once its process is gone.
        }
    }

    /// <summary>Deletes every entry owned by the given process (plugin shutdown).</summary>
    public static void DeleteAllForProcess(int processId, string? folder = null)
    {
        var dir = folder ?? DefaultFolder;
        if (!Directory.Exists(dir)) return;
        foreach (var file in Directory.GetFiles(dir, processId + "-*.json"))
        {
            try { File.Delete(file); } catch { /* best effort */ }
        }
    }

    /// <summary>
    /// Reads every entry whose owning process is still alive. Entries of dead
    /// processes (Revit crashed or was killed) are deleted on the way.
    /// </summary>
    public static List<InstanceInfo> ReadAll(string? folder = null, Func<int, bool>? isProcessAlive = null)
    {
        var dir = folder ?? DefaultFolder;
        var alive = isProcessAlive ?? IsProcessAlive;
        var result = new List<InstanceInfo>();
        if (!Directory.Exists(dir)) return result;

        foreach (var file in Directory.GetFiles(dir, "*.json"))
        {
            InstanceInfo? info;
            try
            {
                info = JsonConvert.DeserializeObject<InstanceInfo>(File.ReadAllText(file));
            }
            catch
            {
                continue; // being rewritten right now, or corrupt — skip this round
            }
            if (info == null || info.Port <= 0) continue;

            if (!alive(info.ProcessId))
            {
                try { File.Delete(file); } catch { /* best effort */ }
                continue;
            }

            info.FilePath = file;
            result.Add(info);
        }
        return result;
    }

    public static bool IsProcessAlive(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch
        {
            return false;
        }
    }
}
