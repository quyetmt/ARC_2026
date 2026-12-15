using System.Reflection;
using System.Runtime.Loader;
using ARCMCP.Tools.CodeExecution;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace ARCMCP.Tests.CodeExecution;

/// <summary>
/// Behaviour of the failure policy that send_code_to_revit compiles into every
/// script (the <c>failureHandling</c> global). The generated C# is compiled as
/// C# 5 (what Revit 2022-2024 use) against a stand-in for the Revit failure API
/// (<see cref="FakeRevitFailureApi"/>) whose Transaction.Commit follows the
/// documented pipeline, so the decisions can be exercised without Revit.
///
/// Bug this covers (ARC MCP Revit 1.0.2, Revit 2022, "circular chain of references"):
/// ARC's preprocessor rolled back on any error before the script could choose a
/// resolution, and the script's own FailuresProcessing handler never ran.
/// </summary>
public class ScriptFailureHandlingSimulationTests
{
    private const string CircularError = "There is a circular chain of references among the highlighted elements.";

    private sealed class Sim
    {
        public Assembly Api = null!;
        public dynamic Doc = null!;
        public dynamic App = null!;
        public dynamic Failures = null!;
        public object UiDoc = null!;
        public MethodInfo Run = null!;
        public object? ScriptResult;
    }

    // ---------------------------------------------------------------- default: silent rollback

    [Fact]
    public void Default_ErrorRollsBackSilently_AndReportsTheResolutionsOnOffer()
    {
        var sim = Build("return null;");
        sim.Doc.PostError(CircularError, "DeleteElements,DetachElements", "DetachElements", new[] { 3639526, 3543022 });

        Assert.Equal("RolledBack", RunAuto(sim));
        Assert.False((bool)sim.Doc.ModalDialogShown);
        Assert.Equal(1, (int)sim.Doc.CommitAttempts);
        var error = Assert.Single((List<string>)sim.Failures.Errors);
        Assert.Contains("circular chain", error);
        Assert.Contains("elements 3639526, 3543022", error);
        Assert.Contains("DetachElements", error); // tells the caller a non-deleting resolution exists
    }

    [Fact]
    public void Default_WarningsAreDeletedAndTheTransactionCommits()
    {
        var sim = Build("return null;");
        sim.Doc.PostWarning("Highlighted walls overlap.");
        sim.Doc.PostWarning("Elements have duplicate Mark values.");

        Assert.Equal("Committed", RunAuto(sim));
        Assert.Equal(2, (int)sim.Failures.WarningsDeleted);
        Assert.Equal(0, (int)sim.Doc.WarningsShown);
        Assert.False((bool)sim.Doc.ModalDialogShown);
    }

    // ---------------------------------------------------------------- script decides: resolve

    [Fact]
    public void ResolveErrors_UsesANonDeletingResolution_EvenWhenDeleteIsTheDefault()
    {
        var sim = Build("failureHandling.ResolveErrors = true; return null;");
        sim.Doc.PostError(CircularError, "DeleteElements,DetachElements", "DeleteElements,DetachElements", new[] { 3639526, 3543022 });

        Assert.Equal("Committed", RunAuto(sim));
        Assert.Equal(new[] { "DetachElements" }, ((List<string>)sim.Doc.AppliedResolutions).ToArray());
        Assert.Equal(1, (int)sim.Failures.ErrorsResolved);
        Assert.Contains((List<string>)sim.Failures.Log, l => l.StartsWith("resolved with DetachElements"));
        Assert.False((bool)sim.Doc.ModalDialogShown);
    }

    [Fact]
    public void ResolveErrors_NeverDeletesElements_UnlessTheScriptAllowsIt()
    {
        var sim = Build("failureHandling.ResolveErrors = true; return null;");
        sim.Doc.PostError("Can't keep elements joined.", "DeleteElements", "DeleteElements", new[] { 1 });

        Assert.Equal("RolledBack", RunAuto(sim));
        Assert.Empty((List<string>)sim.Doc.AppliedResolutions);
        Assert.False((bool)sim.Doc.ModalDialogShown);

        var allowed = Build("failureHandling.ResolveErrors = true; failureHandling.AllowDeleteElements = true; return null;");
        allowed.Doc.PostError("Can't keep elements joined.", "DeleteElements", "DeleteElements", new[] { 1 });

        Assert.Equal("Committed", RunAuto(allowed));
        Assert.Equal(new[] { "DeleteElements" }, ((List<string>)allowed.Doc.AppliedResolutions).ToArray());
    }

    [Fact]
    public void ResolveErrors_AllowedResolutionsRestrictsTheTypes()
    {
        var sim = Build(@"
failureHandling.ResolveErrors = true;
failureHandling.AllowedResolutions = new[] { FailureResolutionType.UnlockConstraints };
return null;");
        sim.Doc.PostError(CircularError, "DetachElements,UnlockConstraints", "DetachElements,UnlockConstraints", new[] { 1 });

        Assert.Equal("Committed", RunAuto(sim));
        Assert.Equal(new[] { "UnlockConstraints" }, ((List<string>)sim.Doc.AppliedResolutions).ToArray());
    }

    [Fact]
    public void ResolveErrors_AResolutionThatDoesNotHelp_IsNotRetried_NextTypeThenRollback()
    {
        // DetachElements is offered but does not fix it; UnlockConstraints does.
        var sim = Build("failureHandling.ResolveErrors = true; return null;");
        sim.Doc.PostError(CircularError, "DetachElements,UnlockConstraints", "UnlockConstraints", new[] { 1 });

        Assert.Equal("Committed", RunAuto(sim));
        Assert.Equal(new[] { "UnlockConstraints" }, ((List<string>)sim.Doc.AppliedResolutions).ToArray());
        Assert.Equal(3, (int)sim.Doc.CommitAttempts);

        // Nothing on offer helps: every type is tried once, then a silent rollback.
        var stuck = Build("failureHandling.ResolveErrors = true; return null;");
        stuck.Doc.PostError(CircularError, "DetachElements,UnlockConstraints", "", new[] { 1 });

        Assert.Equal("RolledBack", RunAuto(stuck));
        Assert.Equal(3, (int)stuck.Doc.CommitAttempts);
        Assert.False((bool)stuck.Doc.ModalDialogShown);
    }

    [Fact]
    public void ResolveErrors_AFollowUpErrorIsHandledInTheNextPass()
    {
        var sim = Build("failureHandling.ResolveErrors = true; return null;");
        var first = sim.Doc.PostError(CircularError, "DetachElements", "DetachElements", new[] { 1 });
        first.FollowUp = sim.Doc.MakeError("Can't make extrusion.", "SkipElements", "SkipElements", new[] { 2 });

        Assert.Equal("Committed", RunAuto(sim));
        Assert.Equal(new[] { "DetachElements", "SkipElements" }, ((List<string>)sim.Doc.AppliedResolutions).ToArray());
        Assert.Equal(2, (int)sim.Failures.ErrorsResolved);
    }

    // ---------------------------------------------------------------- script decides: per failure

    [Fact]
    public void Handler_DecidesPerFailure_ResolveOneRollbackOnAnother()
    {
        const string script = @"
failureHandling.Handler = (accessor, failure) => {
  if (failure.GetSeverity() == FailureSeverity.Warning) return FailureAction.Delete;
  return failure.GetDescriptionText().Contains(""circular"") ? FailureAction.Resolve : FailureAction.Rollback;
};
return null;";

        var resolved = Build(script);
        resolved.Doc.PostWarning("Highlighted walls overlap.");
        resolved.Doc.PostError(CircularError, "DeleteElements,DetachElements", "DetachElements", new[] { 1, 2 });
        Assert.Equal("Committed", RunAuto(resolved));
        Assert.Equal(new[] { "DetachElements" }, ((List<string>)resolved.Doc.AppliedResolutions).ToArray());

        var rolledBack = Build(script);
        rolledBack.Doc.PostError(CircularError, "DetachElements", "DetachElements", new[] { 1, 2 });
        rolledBack.Doc.PostError("Can't make extrusion.", "DeleteElements", "DeleteElements", new[] { 3 });
        Assert.Equal("RolledBack", RunAuto(rolledBack));
        Assert.Empty((List<string>)rolledBack.Doc.AppliedResolutions);
        Assert.False((bool)rolledBack.Doc.ModalDialogShown);
    }

    [Fact]
    public void Handler_CanResolveItselfAndReportHandled()
    {
        var sim = Build(@"
failureHandling.Handler = (accessor, failure) => {
  if (failure.GetSeverity() != FailureSeverity.Error) return FailureAction.Default;
  failure.SetCurrentResolutionType(FailureResolutionType.DetachElements);
  accessor.ResolveFailure(failure);
  return FailureAction.Handled;
};
return null;");
        sim.Doc.PostError(CircularError, "DeleteElements,DetachElements", "DetachElements", new[] { 1 });

        Assert.Equal("Committed", RunAuto(sim));
        Assert.Equal(new[] { "DetachElements" }, ((List<string>)sim.Doc.AppliedResolutions).ToArray());
    }

    [Fact]
    public void Handler_ThatThrows_RollsBackInsteadOfBreakingTheCommit()
    {
        var sim = Build(@"
failureHandling.Handler = (accessor, failure) => { throw new InvalidOperationException(""boom""); };
return null;");
        sim.Doc.PostError(CircularError, "DetachElements", "DetachElements", new[] { 1 });

        Assert.Equal("RolledBack", RunAuto(sim));
        Assert.Contains((List<string>)sim.Failures.Log, l => l.Contains("Handler threw InvalidOperationException: boom"));
        Assert.False((bool)sim.Doc.ModalDialogShown);
    }

    [Fact]
    public void Handler_ThatClaimsHandledWithoutResolving_CannotLoopForever()
    {
        var sim = Build("failureHandling.Handler = (accessor, failure) => FailureAction.Handled; return null;");
        sim.Doc.PostError(CircularError, "DetachElements", "DetachElements", new[] { 1 });

        Assert.Equal("RolledBack", RunAuto(sim)); // the engine throws on an endless loop
        Assert.Equal((int)sim.Failures.MaxPasses + 1, (int)sim.Doc.CommitAttempts);
        Assert.False((bool)sim.Doc.ModalDialogShown);
    }

    // ---------------------------------------------------------------- script's own FailuresProcessing handler

    private const string OwnEventHandler = @"
EventHandler<Autodesk.Revit.DB.Events.FailuresProcessingEventArgs> handler = (s, e) => {
  FailuresAccessor fa = e.GetFailuresAccessor();
  bool any = false;
  foreach (FailureMessageAccessor f in fa.GetFailureMessages(FailureSeverity.Error)) {
    if (!f.HasResolutionOfType(FailureResolutionType.DetachElements)) continue;
    f.SetCurrentResolutionType(FailureResolutionType.DetachElements);
    fa.ResolveFailure(f);
    any = true;
  }
  if (any) e.SetProcessingResult(FailureProcessingResult.ProceedWithCommit);
};
app.FailuresProcessing += handler;
";

    [Fact]
    public void OwnEventHandler_RunsBeforeTheAddInDecides_AndItsResolutionIsCommitted()
    {
        // The reported bug: this handler never ran because ARC rolled back first.
        var sim = Build(OwnEventHandler + "return null;");
        Assert.True((bool)sim.Failures.DeferToEvents); // detected from the script source
        sim.Doc.PostError(CircularError, "DeleteElements,DetachElements", "DetachElements", new[] { 3639526, 3543022 });

        Assert.Equal("Committed", RunAuto(sim));
        Assert.Equal(new[] { "DetachElements" }, ((List<string>)sim.Doc.AppliedResolutions).ToArray());
        Assert.False((bool)sim.Doc.ModalDialogShown);
    }

    [Fact]
    public void OwnEventHandler_ThatResolvesNothing_StillEndsInASilentRollback()
    {
        // Handler only knows DetachElements; this error does not offer it.
        var sim = Build(OwnEventHandler + "return null;");
        sim.Doc.PostError("Can't make extrusion.", "DeleteElements", "DeleteElements", new[] { 7 });

        Assert.Equal("RolledBack", RunAuto(sim));
        Assert.False((bool)sim.Doc.ModalDialogShown); // no modal dialog, the bridge is not frozen
        Assert.Equal(2, (int)sim.Doc.CommitAttempts);  // one extra pass so ARC gets the final say
        Assert.Empty((List<string>)sim.Doc.AppliedResolutions);
    }

    [Fact]
    public void OwnEventHandler_AskingForRollback_Wins()
    {
        var sim = Build(@"
app.FailuresProcessing += (s, e) => e.SetProcessingResult(FailureProcessingResult.ProceedWithRollBack);
return null;");
        sim.Doc.PostError(CircularError, "DetachElements", "DetachElements", new[] { 1 });

        Assert.Equal("RolledBack", RunAuto(sim));
        Assert.Equal(1, (int)sim.Doc.CommitAttempts);
        Assert.False((bool)sim.Doc.ModalDialogShown);
    }

    [Fact]
    public void OwnEventHandler_WithoutTheSafetyNet_TheAddInRollsBackInsteadOfDeferring()
    {
        // If ARC could not subscribe its safety net, deferring could end in Revit's modal dialog.
        var sim = Build(OwnEventHandler + "return null;");
        sim.Doc.PostError("Can't make extrusion.", "DeleteElements", "DeleteElements", new[] { 7 });

        Assert.Equal("RolledBack", RunAuto(sim, installSafetyNet: false));
        Assert.Equal(0, (int)sim.App.EventsRaised);
        Assert.False((bool)sim.Doc.ModalDialogShown);
    }

    [Fact]
    public void ManualMode_AttachUsesThePolicyOnTheScriptsOwnTransaction()
    {
        var sim = Build(@"
failureHandling.ResolveErrors = true;
using (Transaction tx = new Transaction(document, ""own"")) {
  failureHandling.Attach(tx);
  tx.Start();
  document.PostWarning(""Highlighted walls overlap."");
  document.PostError(""There is a circular chain of references among the highlighted elements."", ""DeleteElements,DetachElements"", ""DetachElements"", 3639526, 3543022);
  return tx.Commit().ToString();
}");

        RunManual(sim);

        Assert.Equal("Committed", (string)sim.ScriptResult!);
        Assert.Equal(new[] { "DetachElements" }, ((List<string>)sim.Doc.AppliedResolutions).ToArray());
        Assert.Equal(1, (int)sim.Failures.WarningsDeleted);
        Assert.False((bool)sim.Doc.ModalDialogShown);
    }

    // ---------------------------------------------------------------- source contract

    [Fact]
    public void Wrap_KeepsUserLineNumbers_AndOldScriptsStillCompile()
    {
        var wrapped = ScriptSource.Wrap("return 42;");
        var lines = wrapped.Replace("\r\n", "\n").Split('\n');
        Assert.Equal("return 42;", lines[ScriptSource.PrefixLines]);

        var sim = Build("var walls = new List<int> { 1, 2, 3 };\nreturn walls.Count;");
        Assert.Equal("Committed", RunAuto(sim));
        Assert.Equal(3, (int)sim.ScriptResult!);
    }

    [Theory]
    [InlineData("app.FailuresProcessing += handler;", true)]
    [InlineData("failureHandling.ResolveErrors = true;", false)]
    [InlineData("", false)]
    public void SourceUsesFailureEvents_DetectsAnOwnSubscription(string code, bool expected)
        => Assert.Equal(expected, ScriptSource.SourceUsesFailureEvents(code));

    // ---------------------------------------------------------------- harness

    private static readonly Lazy<byte[]> ApiImage = new(() =>
        Compile("FakeRevitApi", FakeRevitFailureApi.Source, LanguageVersion.Latest, Array.Empty<MetadataReference>()));

    private static readonly Lazy<List<MetadataReference>> FrameworkReferences = new(() =>
    {
        var refs = new List<MetadataReference>();
        var tpa = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? string.Empty;
        foreach (var path in tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if (name == "netstandard" || name == "mscorlib" || name.StartsWith("System.", StringComparison.Ordinal))
                refs.Add(MetadataReference.CreateFromFile(path));
        }
        refs.Add(MetadataReference.CreateFromFile(typeof(Newtonsoft.Json.Linq.JObject).Assembly.Location));
        return refs;
    });

    private static byte[] Compile(string name, string source, LanguageVersion version, IEnumerable<MetadataReference> extra)
    {
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(version));
        var compilation = CSharpCompilation.Create(
            name + "_" + Guid.NewGuid().ToString("N"),
            new[] { tree },
            FrameworkReferences.Value.Concat(extra),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var ms = new MemoryStream();
        var result = compilation.Emit(ms);
        if (!result.Success)
        {
            var errors = result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString());
            throw new InvalidOperationException($"{name} ({version}) did not compile:\n" + string.Join("\n", errors));
        }
        return ms.ToArray();
    }

    /// <summary>Compiles the wrapped script as C# 5 and prepares document, app and the policy object.</summary>
    private static Sim Build(string userCode)
    {
        var scriptImage = Compile("Script", ScriptSource.Wrap(userCode), LanguageVersion.CSharp5,
            new[] { MetadataReference.CreateFromImage(ApiImage.Value) });

        var alc = new AssemblyLoadContext("failure-sim-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        var api = alc.LoadFromStream(new MemoryStream(ApiImage.Value));
        var script = alc.LoadFromStream(new MemoryStream(scriptImage));

        var sim = new Sim { Api = api };
        sim.App = Activator.CreateInstance(api.GetType("Autodesk.Revit.ApplicationServices.Application", true)!)!;
        sim.Doc = Activator.CreateInstance(api.GetType("Autodesk.Revit.DB.Document", true)!)!;
        sim.Doc.App = sim.App;
        sim.UiDoc = Activator.CreateInstance(api.GetType("Autodesk.Revit.UI.UIDocument", true)!)!;
        sim.Failures = Activator.CreateInstance(script.GetType(ScriptSource.FailuresTypeName, true)!)!;
        sim.Failures.DeferToEvents = ScriptSource.SourceUsesFailureEvents(userCode);
        sim.Run = script.GetType(ScriptSource.RunnerTypeName, true)!.GetMethod("Run")!;
        return sim;
    }

    private static Delegate? Watch(Sim sim, bool install)
    {
        if (!install)
        {
            sim.Failures.EventsAvailable = false;
            return null;
        }
        var argsType = sim.Api.GetType("Autodesk.Revit.DB.Events.FailuresProcessingEventArgs", true)!;
        var handler = Delegate.CreateDelegate(
            typeof(EventHandler<>).MakeGenericType(argsType), (object)sim.Failures, "OnFailuresProcessing");
        ((object)sim.App).GetType().GetEvent("FailuresProcessing")!.AddEventHandler((object)sim.App, handler);
        sim.Failures.EventsAvailable = true;
        return handler;
    }

    private static void Unwatch(Sim sim, Delegate? handler)
    {
        if (handler != null)
            ((object)sim.App).GetType().GetEvent("FailuresProcessing")!.RemoveEventHandler((object)sim.App, handler);
    }

    /// <summary>Mirrors ScriptExecution.Run in auto mode: ARC's transaction, policy attached, commit after the script.</summary>
    private static string RunAuto(Sim sim, bool installSafetyNet = true)
    {
        dynamic tx = Activator.CreateInstance(
            sim.Api.GetType("Autodesk.Revit.DB.Transaction", true)!, (object)sim.Doc, ScriptSource.TransactionName)!;
        dynamic options = tx.GetFailureHandlingOptions();
        options.SetFailuresPreprocessor(sim.Failures);
        options.SetClearAfterRollback(true);
        tx.SetFailureHandlingOptions(options);

        var handler = Watch(sim, installSafetyNet);
        try
        {
            tx.Start();
            sim.ScriptResult = sim.Run.Invoke(null, new object[] { (object)sim.Doc, sim.UiDoc, (object)sim.App, (object)sim.Failures });
            return tx.Commit().ToString();
        }
        finally
        {
            Unwatch(sim, handler);
        }
    }

    /// <summary>Mirrors ScriptExecution.Run in manual mode: the script owns its transactions.</summary>
    private static void RunManual(Sim sim)
    {
        var handler = Watch(sim, install: true);
        try
        {
            sim.ScriptResult = sim.Run.Invoke(null, new object[] { (object)sim.Doc, sim.UiDoc, (object)sim.App, (object)sim.Failures });
        }
        finally
        {
            Unwatch(sim, handler);
        }
    }
}
