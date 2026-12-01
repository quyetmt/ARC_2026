using System.Runtime.CompilerServices;

namespace ARCMCP.Tests;

/// <summary>
/// Runs once when the test assembly loads. Routers and execution handlers built by
/// the tests use the default AuditLogger; without this they appended test entries
/// to the real audit trail in the user's profile. The audit file is redirected to
/// a throwaway folder for the whole test run.
/// </summary>
internal static class TestEnvironment
{
    public static string AuditFile { get; private set; } = string.Empty;

    [ModuleInitializer]
    internal static void Initialize()
    {
        var dir = Path.Combine(Path.GetTempPath(), "arcmcp-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        AuditFile = Path.Combine(dir, "audit.jsonl");
        Environment.SetEnvironmentVariable("ARCMCP_AUDIT_FILE", AuditFile);
    }
}
