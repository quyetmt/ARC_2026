using System.IO;
using Xunit;

namespace ArcMcp.Tests.PowerBiLive;

public class PowerBiDatasetBindingSourceTests
{
    private static readonly string SchemaPath = Path.GetFullPath(
        Path.Combine("..", "..", "..", "..",
            "ArcMcp.Plugin", "PowerBiLive", "PowerBiDatasetSchema.cs"));

    [Fact]
    public void DatasetName_IsDerivedFromCurrentSchemaVersion()
    {
        var source = File.ReadAllText(SchemaPath);

        Assert.Contains("BuildDefaultDatasetName", source);
        Assert.Contains("CurrentVersion", source);
        Assert.DoesNotContain("ArcMcp Live - v1\"", source);
        Assert.DoesNotContain("- v1\";", source);
    }
}
