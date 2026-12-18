using ARCMCP.Core.Security;
using Xunit;

namespace ARCMCP.Tests.Security;

/// <summary>
/// The test run must never write to the audit trail in the user's profile
/// (it used to: every router test appended entries to the real audit.jsonl).
/// </summary>
public class AuditLoggerRedirectTests
{
    [Fact]
    public void DefaultLogger_WritesToTheTestFolder_NotTheUserProfile()
    {
        Assert.False(string.IsNullOrEmpty(TestEnvironment.AuditFile));
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var marker = "redirect-check-" + Guid.NewGuid().ToString("N");

        new AuditLogger().Log(marker, "(no params)", success: true);

        Assert.True(File.Exists(TestEnvironment.AuditFile));
        // Every test of this run logs to the same file: read it without locking the writers out.
        Assert.Contains(marker, ReadWhileInUse(TestEnvironment.AuditFile));
        foreach (var folder in Directory.GetDirectories(profile, ".*-mcp"))
        {
            var real = Path.Combine(folder, "audit.jsonl");
            if (File.Exists(real))
                Assert.DoesNotContain(marker, ReadWhileInUse(real));
        }
    }

    /// <summary>
    /// An audit file is read without asking for exclusive access: a running Revit may be
    /// appending to the user's real one at this very moment, and the other tests of this
    /// run append to the test one.
    /// </summary>
    private static string ReadWhileInUse(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [Fact]
    public void ExplicitPath_StillWins()
    {
        var path = Path.Combine(Path.GetTempPath(), "audit-explicit-" + Guid.NewGuid().ToString("N") + ".jsonl");
        try
        {
            new AuditLogger(path).Log("explicit-path", "(no params)", success: true);
            Assert.Contains("explicit-path", File.ReadAllText(path));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
}
