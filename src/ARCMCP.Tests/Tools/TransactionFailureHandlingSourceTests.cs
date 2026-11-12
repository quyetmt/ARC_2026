using System.IO;
using Xunit;

namespace ARCMCP.Tests.Tools;

/// <summary>
/// Source-text assertions for the centralized transaction failure preprocessor.
/// Without a preprocessor, any Revit warning raised during Commit() opens a modal
/// TaskDialog on the UI thread, freezing the MCP bridge until a human clicks it
/// (audit 2026-06-11, repo-wide grep: zero IFailuresPreprocessor). The helper and
/// its adoption in the batch write tools touch Revit types, so the contract is
/// locked at source level; behavior is verified live on Revit separately.
/// </summary>
public class TransactionFailureHandlingSourceTests
{
    private static string ReadTool(params string[] relativeParts)
    {
        var parts = new System.Collections.Generic.List<string> { "..", "..", "..", "..", "ARCMCP.Tools" };
        parts.AddRange(relativeParts);
        return File.ReadAllText(Path.GetFullPath(Path.Combine(parts.ToArray())));
    }

    [Fact]
    public void Helper_ExistsAndImplementsThePreprocessorContract()
    {
        var src = ReadTool("Utilities", "TransactionFailureHandling.cs");
        // Must be a real IFailuresPreprocessor wired via SetFailuresPreprocessor.
        Assert.Contains("IFailuresPreprocessor", src);
        Assert.Contains("SetFailuresPreprocessor", src);
        // Warnings are deleted (no modal); errors roll the transaction back (no modal).
        Assert.Contains("DeleteWarning", src);
        Assert.Contains("ProceedWithRollBack", src);
        // Errors must be captured for the structured Fail message, not lost.
        Assert.Contains("GetDescriptionText", src);
        // Public entry point used by tools right after tx creation/Start.
        Assert.Contains("public static FailureCapture SuppressWarnings(Transaction tx)", src);
    }

    [Theory]
    [InlineData("Elements", "SetElementParametersTool.cs")]
    [InlineData("Elements", "RenumberElementsTool.cs")]
    [InlineData("Elements", "DeleteElementTool.cs")]
    [InlineData("Parameters", "BulkModifyParameterValuesTool.cs")]
    [InlineData("Parameters", "AddPrefixSuffixTool.cs")]
    [InlineData("Parameters", "SyncCsvParametersTool.cs")]
    [InlineData("Elements", "BatchRenameTool.cs")]
    [InlineData("Workflows", "WorkflowSheetSetTool.cs")]
    [InlineData("Workflows", "WorkflowRoomDocumentationTool.cs")]
    // 2026-06-19 transaction-safety sweep: tools hardened from the static audit.
    [InlineData("Elements", "CopyElementsTool.cs")]
    [InlineData("Elements", "ChangeElementTypeTool.cs")]
    [InlineData("Elements", "ColorElementsTool.cs")]
    [InlineData("Elements", "SetElementWorksetTool.cs")]
    [InlineData("Elements", "SetElementPhaseTool.cs")]
    [InlineData("Elements", "CreateLevelTool.cs")]
    [InlineData("Elements", "CreateArrayTool.cs")]
    [InlineData("Elements", "CreateFloorTool.cs")]
    [InlineData("Elements", "CreateGridTool.cs")]
    [InlineData("Elements", "CreateLineBasedElementTool.cs")]
    [InlineData("Elements", "ImportFromExcelTool.cs")]
    [InlineData("Elements", "DuplicateFamilyTypeTool.cs")]
    [InlineData("Elements", "RenameFamiliesTool.cs")]
    [InlineData("Parameters", "ClearParameterValuesTool.cs")]
    [InlineData("Parameters", "TransferParametersTool.cs")]
    [InlineData("Parameters", "AddSharedParameterTool.cs")]
    [InlineData("Parameters", "ManageGlobalParametersTool.cs")]
    [InlineData("Parameters", "ManageProjectParametersTool.cs")]
    [InlineData("Annotations", "TagRoomsTool.cs")]
    [InlineData("Annotations", "TagWallsTool.cs")]
    [InlineData("Annotations", "CreateTextNoteTool.cs")]
    [InlineData("Annotations", "CreateColorLegendTool.cs")]
    [InlineData("Annotations", "CreateDimensionsTool.cs")]
    [InlineData("Annotations", "ImportTableTool.cs")]
    [InlineData("Annotations", "WipeEmptyTagsTool.cs")]
    [InlineData("Sheets", "BatchCreateSheetsTool.cs")]
    [InlineData("Sheets", "CreatePlaceholderSheetsTool.cs")]
    [InlineData("Sheets", "DuplicateSheetWithViewsTool.cs")]
    [InlineData("Sheets", "DuplicateSheetWithContentTool.cs")]
    [InlineData("Sheets", "AlignViewportsTool.cs")]
    [InlineData("Views", "CreateViewTool.cs")]
    [InlineData("Views", "RenameViewsTool.cs")]
    [InlineData("Views", "DuplicateViewTool.cs")]
    [InlineData("Views", "ApplyViewTemplateTool.cs")]
    [InlineData("Views", "ManageViewTemplatesTool.cs")]
    [InlineData("Views", "CreateViewFilterTool.cs")]
    [InlineData("Views", "CreateViewsFromRoomsTool.cs")]
    [InlineData("Views", "BatchModifyViewRangeTool.cs")]
    [InlineData("Views", "ManageUnplacedViewsTool.cs")]
    [InlineData("Views", "OverrideGraphicsTool.cs")]
    [InlineData("Views", "PlaceViewportTool.cs")]
    [InlineData("Views", "SectionBoxFromSelectionTool.cs")]
    [InlineData("LinkedFiles", "AlignLinkToHostTool.cs")]
    [InlineData("LinkedFiles", "PinUnpinLinkInstanceTool.cs")]
    [InlineData("LinkedFiles", "MoveLinkInstanceTool.cs")]
    [InlineData("LinkedFiles", "HighlightLinkedElementTool.cs")]
    [InlineData("LinkedFiles", "ShowCrossModelElementsTool.cs")]
    [InlineData("Workflows", "WorkflowClashReviewTool.cs")]
    [InlineData("Project", "SetCompoundStructureTool.cs")]
    [InlineData("IFC", "IfcTagUnreconstructableElementsTool.cs")]
    [InlineData("IFC", "IfcReloadLinkTool.cs")]
    [InlineData("IFC", "IfcExportWithConfigurationTool.cs")]
    [InlineData("IFC", "IfcExportBasicTool.cs")]
    [InlineData("StructuralSteel", "StructuralSteelConnectionTools.cs")]
    [InlineData("StructuralSteel", "StructuralSteelCutTools.cs")]
    [InlineData("StructuralSteel", "StructuralSteelFabricationTools.cs")]
    [InlineData("Rebar", "RebarCreationTools.cs")]
    [InlineData("Rebar", "RebarSystemTools.cs")]
    [InlineData("Rebar", "FabricReinforcementTools.cs")]
    public void BatchWriteTools_AdoptTheFailurePreprocessor(string folder, string file)
    {
        var src = ReadTool(folder, file);
        Assert.Contains("TransactionFailureHandling.SuppressWarnings(", src);
        // A rolled-back commit must surface as a structured failure, not silent success:
        // the tool must inspect the commit status after adopting the preprocessor.
        Assert.Contains("TransactionStatus.Committed", src);
    }

    /// <summary>
    /// The send_code_to_revit executors run user-provided C# inside a Revit
    /// transaction; without a preprocessor a warning at Commit() freezes the bridge,
    /// and an unchecked Commit()/Assimilate() reports a Revit rollback as success.
    /// Both executors (Roslyn net8+, CodeDom net48) delegate to ScriptExecution, which
    /// attaches the script's own failure policy (failureHandling) as the preprocessor.
    /// The policy's behaviour is covered by ScriptFailureHandlingSimulationTests.
    /// </summary>
    [Theory]
    [InlineData("CodeExecution", "RoslynExecutor.cs")]
    [InlineData("CodeExecution", "CodeDomExecutor.cs")]
    public void CodeExecutors_RunThroughTheSharedScriptExecution(string folder, string file)
    {
        var src = ReadTool(folder, file);
        Assert.Contains("ScriptSource.Wrap(", src);
        Assert.Contains("ScriptExecution.Run(", src);
        // No second, diverging copy of the transaction handling in an executor.
        Assert.DoesNotContain("new Transaction(", src);
        Assert.DoesNotContain("TransactionFailureHandling.SuppressWarnings(", src);
    }

    [Fact]
    public void ScriptExecution_AttachesTheFailurePolicyAndChecksCommit()
    {
        var src = ReadTool("CodeExecution", "ScriptExecution.cs");
        // The policy is the transaction's preprocessor and its event safety net is installed.
        Assert.Contains("failures.AttachTo(tx)", src);
        Assert.Contains("failures.Watch(", src);
        Assert.Contains("failures.Unwatch()", src);
        // A rolled-back commit must surface as a structured failure, not silent success.
        Assert.Contains("tx.Commit() != TransactionStatus.Committed", src);
        Assert.Contains("txGroup.Assimilate() != TransactionStatus.Committed", src);
        // An unknown mode must be refused, never silently treated as auto ("manual" used to be).
        Assert.Contains("Unknown transactionMode", src);
    }

    [Theory]
    [InlineData(null, "auto")]
    [InlineData("", "auto")]
    [InlineData("auto", "auto")]
    [InlineData("AUTO", "auto")]
    [InlineData("manual", "none")]
    [InlineData("none", "none")]
    [InlineData("readonly", "none")]
    [InlineData("group", "group")]
    [InlineData("bogus", null)]
    public void NormalizeMode_MapsDocumentedModes_AndRejectsUnknownOnes(string? requested, string? expected)
    {
        // Source-level: ScriptExecution references Revit types, so it cannot be loaded here.
        var src = ReadTool("CodeExecution", "ScriptExecution.cs");
        var key = (requested ?? string.Empty).Trim().ToLowerInvariant();
        var caseLabel = "case \"" + key + "\":";
        if (expected == null)
        {
            Assert.DoesNotContain(caseLabel, src);
            return;
        }
        Assert.Contains(caseLabel, src);
        var start = src.IndexOf(caseLabel, System.StringComparison.Ordinal);
        var returnAt = src.IndexOf("return Mode", start, System.StringComparison.Ordinal);
        var returned = src.Substring(returnAt, src.IndexOf(';', returnAt) - returnAt);
        var constant = expected == "auto" ? "ModeAuto" : expected == "none" ? "ModeNone" : "ModeGroup";
        Assert.Equal("return " + constant, returned);
    }
}
