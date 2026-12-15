using System;
using System.IO;
using ARCMCP.Core.Session;
using ARCMCP.Server.Connection;
using Xunit;

namespace ARCMCP.Tests.Server;

/// <summary>
/// ARC MCP Revit: one port per open Revit file; a session sticks to one file.
/// Incident behind the sticky rule (2026-11-17): a batch running on a Revit 2022
/// file was sent to a Revit 2027 file the moment the user opened it, because the
/// target used to follow the file most recently active in Revit.
/// </summary>
public class RevitTargetResolverTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "arcmcp-reg-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private InstanceInfo Add(int pid, int port, string title, DateTime lastActive, string? path = null, string version = "2026")
    {
        var info = new InstanceInfo
        {
            ProcessId = pid, Port = port, DocumentTitle = title,
            DocumentPath = path ?? @"D:\Projects\" + title + ".rvt",
            RevitVersion = version, StartedUtc = DateTime.UtcNow, LastActiveUtc = lastActive,
        };
        InstanceRegistry.Write(info, _dir);
        return info;
    }

    private void Activate(InstanceInfo info)
    {
        info.LastActiveUtc = DateTime.UtcNow.AddSeconds(30);
        InstanceRegistry.Write(info, _dir);
    }

    private RevitTargetResolver Resolver(Func<int, bool>? alive = null)
        => new RevitTargetResolver(_dir, alive ?? (_ => true));

    [Fact]
    public void Resolve_NoInstance_ReturnsHelpfulError()
    {
        var resolution = Resolver().ResolveForCommand();
        Assert.Null(resolution.Target);
        Assert.Equal("NoRevitDocument", resolution.ErrorCode);
        Assert.Contains("No Revit file", resolution.Error);
    }

    [Fact]
    public void FirstCommand_BindsToTheFileActiveInRevit()
    {
        Add(100, 8100, "A", DateTime.UtcNow.AddMinutes(-5));
        Add(100, 8101, "B", DateTime.UtcNow);
        Add(200, 8102, "C", DateTime.UtcNow.AddMinutes(-1));

        var resolution = Resolver().ResolveForCommand();
        Assert.Equal(8101, resolution.Target!.Port);
        Assert.Equal(TargetMode.Bound, resolution.Mode);
        // Several files open: the AI is told once which one it got.
        Assert.Contains("now bound to 'B'", resolution.Note);
        Assert.Contains("port 8100", resolution.Note);
    }

    [Fact]
    public void FirstCommand_SingleFile_BindsWithoutANote()
    {
        Add(100, 8100, "A", DateTime.UtcNow);
        var resolution = Resolver().ResolveForCommand();
        Assert.Equal(8100, resolution.Target!.Port);
        Assert.Null(resolution.Note);
    }

    [Fact]
    public void BoundSession_DoesNotFollowTheUserToAnotherFile()
    {
        // The 2026-11-17 incident: batch on the Revit 2022 file, user opens Revit 2027.
        var file2022 = Add(13620, 8100, "Basement-ARCH", DateTime.UtcNow.AddMinutes(-10), version: "2022");
        var resolver = Resolver();
        Assert.Equal(8100, resolver.ResolveForCommand().Target!.Port);

        var file2027 = Add(22288, 8101, "Sample-2027", DateTime.UtcNow, version: "2027");
        Activate(file2027);

        for (int i = 0; i < 3; i++)
        {
            var resolution = resolver.ResolveForCommand();
            Assert.Equal(8100, resolution.Target!.Port);
            Assert.Equal("2022", resolution.Target.RevitVersion);
            Assert.Null(resolution.Note);
        }
        Assert.Equal(8100, resolver.Peek().Target!.Port);
        _ = file2022;
    }

    [Fact]
    public void Peek_DoesNotBindTheSession()
    {
        var a = Add(100, 8100, "A", DateTime.UtcNow.AddMinutes(-5));
        Add(100, 8101, "B", DateTime.UtcNow);
        var resolver = Resolver();

        var peek = resolver.Peek();
        Assert.Equal(8101, peek.Target!.Port);
        Assert.Equal(TargetMode.Unbound, peek.Mode);

        Activate(a); // user moves to A before the first command
        Assert.Equal(8100, resolver.ResolveForCommand().Target!.Port);
    }

    [Fact]
    public void BoundFileClosed_FailsInsteadOfMovingToAnotherFile()
    {
        Add(100, 8100, "A", DateTime.UtcNow);
        Add(100, 8101, "B", DateTime.UtcNow.AddMinutes(-1));
        var resolver = Resolver();
        Assert.Equal(8100, resolver.ResolveForCommand().Target!.Port);

        InstanceRegistry.Delete(100, 8100, _dir); // file A closed in Revit

        var resolution = resolver.ResolveForCommand();
        Assert.Null(resolution.Target);
        Assert.Equal("RevitDocumentClosed", resolution.ErrorCode);
        Assert.Contains("'A', port 8100", resolution.Error);
        Assert.Contains("'B' (Revit 2026, port 8101)", resolution.Error);
        Assert.Contains("nothing was sent", resolution.Error);

        // Still failing until the AI chooses explicitly.
        Assert.Null(resolver.ResolveForCommand().Target);
        resolver.Select("8101");
        Assert.Equal(8101, resolver.ResolveForCommand().Target!.Port);
    }

    [Fact]
    public void SelectedFileClosed_FailsToo()
    {
        Add(100, 8100, "A", DateTime.UtcNow);
        Add(100, 8101, "B", DateTime.UtcNow.AddMinutes(-1));
        var resolver = Resolver();
        resolver.Select("8101");

        InstanceRegistry.Delete(100, 8101, _dir); // file B closed in Revit

        var resolution = resolver.ResolveForCommand();
        Assert.Null(resolution.Target);
        Assert.Equal("RevitDocumentClosed", resolution.ErrorCode);
        Assert.Equal(TargetMode.Selected, resolution.Mode);
    }

    [Fact]
    public void AnotherFileOnTheSamePortOfTheSameRevit_IsNotMistakenForTheBoundFile()
    {
        Add(100, 8100, "A", DateTime.UtcNow);
        var resolver = Resolver();
        Assert.Equal(8100, resolver.ResolveForCommand().Target!.Port);

        // A is closed, then another file is opened in the same Revit and gets the freed port.
        InstanceRegistry.Delete(100, 8100, _dir);
        System.Threading.Thread.Sleep(5);
        Add(100, 8100, "OtherFile", DateTime.UtcNow.AddSeconds(1));

        var resolution = resolver.ResolveForCommand();
        Assert.Null(resolution.Target);
        Assert.Equal("RevitDocumentClosed", resolution.ErrorCode);
    }

    [Fact]
    public void SameSavedFileReopened_SessionContinuesOnIt()
    {
        Add(100, 8100, "A", DateTime.UtcNow, path: @"D:\Projects\A.rvt");
        Add(100, 8101, "B", DateTime.UtcNow.AddMinutes(-1));
        var resolver = Resolver();
        Assert.Equal(8100, resolver.ResolveForCommand().Target!.Port);

        // Revit restarted: same file, new process, another port.
        InstanceRegistry.Delete(100, 8100, _dir);
        System.Threading.Thread.Sleep(5);
        Add(300, 8105, "A", DateTime.UtcNow.AddMinutes(-2), path: @"D:\Projects\A.rvt");

        var resolution = resolver.ResolveForCommand();
        Assert.Equal(8105, resolution.Target!.Port);
        Assert.Contains("was reopened", resolution.Note);
        Assert.Null(resolver.ResolveForCommand().Note); // told once
    }

    [Fact]
    public void UnsavedFile_IsNeverReboundByPath()
    {
        Add(100, 8100, "Project1", DateTime.UtcNow, path: "");
        var resolver = Resolver();
        Assert.Equal(8100, resolver.ResolveForCommand().Target!.Port);

        InstanceRegistry.Delete(100, 8100, _dir);
        System.Threading.Thread.Sleep(5);
        Add(100, 8101, "Project1", DateTime.UtcNow, path: "");

        Assert.Equal("RevitDocumentClosed", resolver.ResolveForCommand().ErrorCode);
    }

    [Fact]
    public void Select_ByTitle_StaysOnIt_AndAutoRebindsToTheActiveFile()
    {
        var arch = Add(100, 8100, "Tower-ARCH", DateTime.UtcNow.AddMinutes(-5));
        Add(100, 8101, "Tower-STR", DateTime.UtcNow);
        var resolver = Resolver();

        var (selected, message) = resolver.Select("arch");
        Assert.Equal(8100, selected!.Port);
        Assert.Contains("stays on this file", message);
        Assert.True(resolver.HasExplicitSelection);
        Assert.Equal(8100, resolver.ResolveForCommand().Target!.Port);

        resolver.Select("auto");
        Assert.False(resolver.HasExplicitSelection);
        Assert.Equal(TargetMode.Unbound, resolver.Peek().Mode);
        Assert.Equal(8101, resolver.ResolveForCommand().Target!.Port); // active at that moment

        Activate(arch);
        Assert.Equal(8101, resolver.ResolveForCommand().Target!.Port); // and it sticks again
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
    public void ReadAll_DeadProcess_EntryPruned()
    {
        Add(100, 8100, "A", DateTime.UtcNow);
        Add(999, 8101, "Crashed", DateTime.UtcNow.AddHours(1));

        var list = Resolver(pid => pid == 100).ListInstances();
        Assert.Single(list);
        Assert.False(File.Exists(InstanceRegistry.GetFilePath(999, 8101, _dir)));
    }
}
