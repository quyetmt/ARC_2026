using System;
using System.IO;
using ARCMCP.Core.Session;
using ARCMCP.Server.Connection;
using Xunit;

namespace ARCMCP.Tests.Server;

/// <summary>ARC MCP: one port per open Revit file; the MCP server must pick the right one.</summary>
public class RevitTargetResolverTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "arcmcp-reg-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private void Add(int pid, int port, string title, DateTime lastActive)
        => InstanceRegistry.Write(new InstanceInfo
        {
            ProcessId = pid, Port = port, DocumentTitle = title, DocumentPath = @"D:\Projects\" + title + ".rvt",
            RevitVersion = "2026", StartedUtc = DateTime.UtcNow, LastActiveUtc = lastActive,
        }, _dir);

    private RevitTargetResolver Resolver(Func<int, bool>? alive = null)
        => new RevitTargetResolver(_dir, alive ?? (_ => true));

    [Fact]
    public void Resolve_NoInstance_ReturnsHelpfulError()
    {
        var (target, error) = Resolver().Resolve();
        Assert.Null(target);
        Assert.Contains("No Revit file", error);
    }

    [Fact]
    public void Resolve_FollowsMostRecentlyActiveFile()
    {
        Add(100, 8100, "A", DateTime.UtcNow.AddMinutes(-5));
        Add(100, 8101, "B", DateTime.UtcNow);
        Add(200, 8102, "C", DateTime.UtcNow.AddMinutes(-1));

        var (target, _) = Resolver().Resolve();
        Assert.Equal(8101, target!.Port);
    }

    [Fact]
    public void Select_ByTitleThenAuto_SwitchesTarget()
    {
        Add(100, 8100, "Tower-ARCH", DateTime.UtcNow.AddMinutes(-5));
        Add(100, 8101, "Tower-STR", DateTime.UtcNow);
        var resolver = Resolver();

        var (selected, _) = resolver.Select("arch");
        Assert.Equal(8100, selected!.Port);
        Assert.Equal(8100, resolver.Resolve().Target!.Port);

        resolver.Select("auto");
        Assert.Equal(8101, resolver.Resolve().Target!.Port);
    }

    [Fact]
    public void Select_Ambiguous_DoesNotChangeTarget()
    {
        Add(100, 8100, "Tower-ARCH", DateTime.UtcNow);
        Add(100, 8101, "Tower-STR", DateTime.UtcNow.AddMinutes(-1));
        var resolver = Resolver();

        var (selected, message) = resolver.Select("Tower");
        Assert.Null(selected);
        Assert.Contains("matches 2 files", message);
        Assert.Equal(8100, resolver.Resolve().Target!.Port);
    }

    [Fact]
    public void Select_ByPort_ThenFileClosed_FallsBackToActive()
    {
        Add(100, 8100, "A", DateTime.UtcNow);
        Add(100, 8101, "B", DateTime.UtcNow.AddMinutes(-1));
        var resolver = Resolver();
        resolver.Select("8101");

        InstanceRegistry.Delete(100, 8101, _dir); // file B closed in Revit
        Assert.Equal(8100, resolver.Resolve().Target!.Port);
    }

    [Fact]
    public void ReadAll_DeadProcess_EntryPruned()
    {
        Add(100, 8100, "A", DateTime.UtcNow);
        Add(999, 8101, "Crashed", DateTime.UtcNow.AddHours(1));

        var list = Resolver(pid => pid == 100).ListInstances();
        Assert.Single(list);
        Assert.False(File.Exists(InstanceRegistry.GetFilePath(999, 8101, _dir)));
    }
}
