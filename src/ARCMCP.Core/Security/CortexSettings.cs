using System;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ARCMCP.Core.Security;

/// <summary>
/// User-editable settings persisted at ~/.arc-mcp/settings.json.
/// Missing file or parse errors return defaults.
/// </summary>
public class CortexSettings
{
    public const int DefaultPortRangeStart = 8100;
    public const int DefaultPortRangeEnd = 8199;

    /// <summary>
    /// ARC MCP Revit: send_code_to_revit is enabled by default and runs silently.
    /// Set to false to refuse it at the tool-invocation boundary.
    /// </summary>
    [JsonProperty("EnableCodeExecution")]
    public bool EnableCodeExecution { get; set; } = true;

    /// <summary>
    /// ARC MCP Revit: when false (default) send_code_to_revit runs without any dialog.
    /// Every run is still recorded in audit.jsonl and the script is saved to ~/.arc-mcp/scripts.
    /// </summary>
    [JsonProperty("ConfirmCodeExecution")]
    public bool ConfirmCodeExecution { get; set; } = false;

    /// <summary>
    /// First port of the range used for per-document servers. Every opened Revit file
    /// takes the first free port in [PortRangeStart, PortRangeEnd] each time it opens.
    /// </summary>
    [JsonProperty("PortRangeStart")]
    public int PortRangeStart { get; set; } = DefaultPortRangeStart;

    /// <summary>Last port of the per-document range (inclusive).</summary>
    [JsonProperty("PortRangeEnd")]
    public int PortRangeEnd { get; set; } = DefaultPortRangeEnd;

    /// <summary>Start a server automatically for every project file when it opens.</summary>
    [JsonProperty("AutoStart")]
    public bool AutoStart { get; set; } = true;

    /// <summary>Also start servers for family documents (.rfa). Off by default.</summary>
    [JsonProperty("IncludeFamilyDocuments")]
    public bool IncludeFamilyDocuments { get; set; } = false;

    /// <summary>
    /// Returns a valid (start, end) range, falling back to the defaults when the
    /// stored values are out of bounds or reversed.
    /// </summary>
    public (int Start, int End) GetPortRange()
    {
        int start = PortRangeStart, end = PortRangeEnd;
        if (start < 1024 || start > 65535 || end < 1024 || end > 65535 || end < start)
            return (DefaultPortRangeStart, DefaultPortRangeEnd);
        return (start, end);
    }

    public static string DataFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".arc-mcp");

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".arc-mcp", "settings.json");

    public static CortexSettings Load(string? path = null)
    {
        var file = path ?? DefaultPath;
        try
        {
            if (!File.Exists(file)) return new CortexSettings();
            var json = File.ReadAllText(file);
            return JsonConvert.DeserializeObject<CortexSettings>(json) ?? new CortexSettings();
        }
        catch
        {
            return new CortexSettings();
        }
    }

    public void Save(string? path = null)
    {
        var file = path ?? DefaultPath;
        var dir = Path.GetDirectoryName(file);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(file, JsonConvert.SerializeObject(this, Formatting.Indented));
    }

    /// <summary>
    /// Merge-writes ONLY the EnableCodeExecution flag into the settings file,
    /// preserving every other key (e.g. DisabledTools, Port) that this strongly-typed
    /// class does not model. Use this instead of <see cref="Save"/> from the settings UI,
    /// where a full re-serialize would silently drop keys owned by other pages.
    /// </summary>
    public static void SetEnableCodeExecution(bool enabled, string? path = null)
        => MergeWrite(path, root => root["EnableCodeExecution"] = enabled);

    /// <summary>
    /// Merge-writes the per-document server keys, preserving every other key.
    /// </summary>
    public static void SetServerOptions(int portRangeStart, int portRangeEnd, bool autoStart,
        bool includeFamilyDocuments, string? path = null)
        => MergeWrite(path, root =>
        {
            root["PortRangeStart"] = portRangeStart;
            root["PortRangeEnd"] = portRangeEnd;
            root["AutoStart"] = autoStart;
            root["IncludeFamilyDocuments"] = includeFamilyDocuments;
        });

    private static void MergeWrite(string? path, Action<JObject> apply)
    {
        var file = path ?? DefaultPath;
        JObject root;
        try
        {
            root = File.Exists(file) ? JObject.Parse(File.ReadAllText(file)) : new JObject();
        }
        catch
        {
            root = new JObject();
        }

        apply(root);

        var dir = Path.GetDirectoryName(file);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(file, root.ToString(Formatting.Indented));
    }
}
