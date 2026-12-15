using System.IO;
using ARCMCP.Core.Security;
using Xunit;

namespace ARCMCP.Tests.Security;

public class CortexSettingsTests
{
    [Fact]
    public void Load_MissingFile_ReturnsARCMCPDefaults()
    {
        var tempPath = Path.Combine(Path.GetTempPath(), $"rc-test-{System.Guid.NewGuid():N}.json");
        var settings = CortexSettings.Load(tempPath);
        // ARC MCP Revit: code execution on and silent, per-file ports 8100-8199, auto start.
        Assert.True(settings.EnableCodeExecution);
        Assert.False(settings.ConfirmCodeExecution);
        Assert.Equal((8100, 8199), settings.GetPortRange());
        Assert.True(settings.AutoStart);
        Assert.False(settings.IncludeFamilyDocuments);
    }

    [Theory]
    [InlineData(80, 9000)]      // below 1024
    [InlineData(9000, 8000)]    // reversed
    [InlineData(8100, 70000)]   // above 65535
    public void GetPortRange_InvalidValues_FallsBackToDefault(int start, int end)
    {
        var settings = new CortexSettings { PortRangeStart = start, PortRangeEnd = end };
        Assert.Equal((8100, 8199), settings.GetPortRange());
    }

    [Fact]
    public void Load_ExistingFile_ParsesEnableCodeExecution()
    {
        var tempPath = Path.Combine(Path.GetTempPath(), $"rc-test-{System.Guid.NewGuid():N}.json");
        File.WriteAllText(tempPath, "{\"EnableCodeExecution\": false, \"PortRangeStart\": 9000, \"PortRangeEnd\": 9010}");
        try
        {
            var settings = CortexSettings.Load(tempPath);
            Assert.False(settings.EnableCodeExecution);
            Assert.Equal((9000, 9010), settings.GetPortRange());
        }
        finally { File.Delete(tempPath); }
    }

    [Fact]
    public void Load_CorruptJson_ReturnsDefaults()
    {
        var tempPath = Path.Combine(Path.GetTempPath(), $"rc-test-{System.Guid.NewGuid():N}.json");
        File.WriteAllText(tempPath, "{ not valid json");
        try
        {
            var settings = CortexSettings.Load(tempPath);
            Assert.True(settings.EnableCodeExecution); // defaults
        }
        finally { File.Delete(tempPath); }
    }

    [Fact]
    public void SaveThenLoad_RoundTrip_PreservesValues()
    {
        var tempPath = Path.Combine(Path.GetTempPath(), $"rc-test-{System.Guid.NewGuid():N}.json");
        try
        {
            var settings = new CortexSettings { EnableCodeExecution = false, PortRangeStart = 9100, PortRangeEnd = 9150 };
            settings.Save(tempPath);
            var loaded = CortexSettings.Load(tempPath);
            Assert.False(loaded.EnableCodeExecution);
            Assert.Equal((9100, 9150), loaded.GetPortRange());
        }
        finally { if (File.Exists(tempPath)) File.Delete(tempPath); }
    }

    [Fact]
    public void SetEnableCodeExecution_PreservesUnmodeledKeys()
    {
        var tempPath = Path.Combine(Path.GetTempPath(), $"rc-test-{System.Guid.NewGuid():N}.json");
        File.WriteAllText(tempPath,
            "{\"EnableCodeExecution\": false, \"Port\": 9090, \"DisabledTools\": [\"foo\",\"bar\"]}");
        try
        {
            CortexSettings.SetEnableCodeExecution(true, tempPath);

            var json = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(tempPath));
            Assert.True(json.Value<bool>("EnableCodeExecution"));
            // keys not modeled by CortexSettings must survive the write
            Assert.Equal(9090, json.Value<int>("Port"));
            Assert.Equal(new[] { "foo", "bar" }, json["DisabledTools"]!.ToObject<string[]>());
            // and the strongly-typed loader still parses the flag
            Assert.True(CortexSettings.Load(tempPath).EnableCodeExecution);
        }
        finally { if (File.Exists(tempPath)) File.Delete(tempPath); }
    }

    [Fact]
    public void SetEnableCodeExecution_MissingFile_CreatesFileWithFlag()
    {
        var tempPath = Path.Combine(Path.GetTempPath(), $"rc-test-{System.Guid.NewGuid():N}.json");
        try
        {
            CortexSettings.SetEnableCodeExecution(true, tempPath);
            Assert.True(CortexSettings.Load(tempPath).EnableCodeExecution);

            CortexSettings.SetEnableCodeExecution(false, tempPath);
            Assert.False(CortexSettings.Load(tempPath).EnableCodeExecution);
        }
        finally { if (File.Exists(tempPath)) File.Delete(tempPath); }
    }
}
