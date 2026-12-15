using System.Text;

namespace ARCMCP.Tools.CodeExecution;

/// <summary>
/// Builds the C# source that send_code_to_revit compiles: the user's code as the
/// body of ScriptRunner.Run, followed by the failure-handling helper types the
/// script can use (<c>failureHandling</c> / <c>FailureAction</c>).
///
/// The helper is generated INTO the script assembly on purpose. It only uses
/// Revit API and BCL types, so the script never needs a reference to ARCMCP.Tools
/// (which lives in the add-in's own load context on Revit 2025+ and cannot be
/// resolved from the script's context). The host talks to it through
/// <see cref="ScriptFailureBridge"/> (the Revit IFailuresPreprocessor interface
/// plus reflection on BCL-typed members).
///
/// The generated text must stay C# 5: Revit 2022-2024 compile scripts with the
/// .NET Framework CodeDom compiler (no ?., no string interpolation, no nameof,
/// no expression-bodied members).
/// </summary>
public static class ScriptSource
{
    /// <summary>Lines emitted before the user's first line (compile errors are reported relative to user code).</summary>
    public const int PrefixLines = 13;

    public const string RunnerTypeName = "ARCMCP.DynamicScript.ScriptRunner";
    public const string FailuresTypeName = "ARCMCP.DynamicScript.ScriptFailures";

    /// <summary>Name of the transaction ARC opens around a script in "auto" mode.</summary>
    public const string TransactionName = "ARC MCP Revit: Script";

    /// <summary>
    /// True when the script source subscribes to the FailuresProcessing event itself. Such a
    /// script gets failureHandling.DeferToEvents = true, so its handler runs before ARC decides.
    /// </summary>
    public static bool SourceUsesFailureEvents(string? userCode)
        => userCode != null && userCode.IndexOf("FailuresProcessing", System.StringComparison.Ordinal) >= 0;

    public static string Wrap(string userCode)
    {
        var sb = new StringBuilder();
        sb.AppendLine("using System;");
        sb.AppendLine("using System.Linq;");
        sb.AppendLine("using System.Collections.Generic;");
        sb.AppendLine("using Autodesk.Revit.DB;");
        sb.AppendLine("using Autodesk.Revit.UI;");
        sb.AppendLine("using Newtonsoft.Json.Linq;");
        sb.AppendLine("namespace ARCMCP.DynamicScript {");
        sb.AppendLine("  public static class ScriptRunner {");
        sb.AppendLine("    public static object Run(");
        sb.AppendLine("      Autodesk.Revit.DB.Document document,");
        sb.AppendLine("      Autodesk.Revit.UI.UIDocument uiDocument,");
        sb.AppendLine("      Autodesk.Revit.ApplicationServices.Application app,");
        sb.AppendLine("      ARCMCP.DynamicScript.ScriptFailures failureHandling) {");
        sb.AppendLine(userCode);
        sb.AppendLine("      return null;");
        sb.AppendLine("    }");
        sb.AppendLine("  }");
        sb.Append(FailureHelperSource);
        sb.AppendLine("}");
        return sb.ToString();
    }

    /// <summary>
    /// C# 5 source of FailureAction + ScriptFailures, emitted after the user's code.
    /// Failure processing order in Revit: this preprocessor, then the
    /// Application.FailuresProcessing event, then Revit's own dialog.
    /// </summary>
    public const string FailureHelperSource = @"
  /// <summary>What to do with one failure (returned by failureHandling.Handler).</summary>
  public enum FailureAction {
    /// <summary>ARC default: delete warnings; errors are resolved when ResolveErrors is set, otherwise roll back.</summary>
    Default = 0,
    /// <summary>Delete the warning.</summary>
    Delete = 1,
    /// <summary>Resolve with the first usable resolution in AllowedResolutions (never deletes elements unless AllowDeleteElements).</summary>
    Resolve = 2,
    /// <summary>Roll the whole transaction back.</summary>
    Rollback = 3,
    /// <summary>Leave the failure untouched (a kept warning is shown by Revit; a kept error is treated as unresolved).</summary>
    Keep = 4,
    /// <summary>The handler already resolved it itself (SetCurrentResolutionType + ResolveFailure): commit again.</summary>
    Handled = 5
  }

  /// <summary>
  /// Failure policy of a script, available as the global 'failureHandling'.
  /// ARC attaches it to the transaction it opens in auto mode; for a transaction
  /// the script opens itself call failureHandling.Attach(tx).
  /// </summary>
  public sealed class ScriptFailures : Autodesk.Revit.DB.IFailuresPreprocessor {
    /// <summary>Per-failure decision. Null = FailureAction.Default for every failure.</summary>
    public Func<FailuresAccessor, FailureMessageAccessor, FailureAction> Handler;
    /// <summary>Resolve errors (default action) instead of rolling back. Uses AllowedResolutions.</summary>
    public bool ResolveErrors;
    /// <summary>Allow the DeleteElements resolution. Off by default: resolving never deletes elements.</summary>
    public bool AllowDeleteElements;
    /// <summary>
    /// Let Application.FailuresProcessing handlers (subscribed by the script) deal with errors this
    /// policy did not resolve. Errors nobody resolves are still rolled back silently.
    /// </summary>
    public bool DeferToEvents;
    /// <summary>Set by ARC: false when the FailuresProcessing safety net could not be installed.</summary>
    public bool EventsAvailable;
    /// <summary>Upper bound on commit attempts for one transaction.</summary>
    public int MaxPasses;
    /// <summary>Resolution types tried, in order.</summary>
    public FailureResolutionType[] AllowedResolutions;

    /// <summary>Unresolved errors of the last pass.</summary>
    public readonly List<string> Errors = new List<string>();
    /// <summary>What was done (resolutions used, handler problems).</summary>
    public readonly List<string> Log = new List<string>();
    public int WarningsDeleted;
    public int ErrorsResolved;
    public int Passes;

    private HashSet<string> _deferred = new HashSet<string>();
    private bool _waitingForEvents;

    public ScriptFailures() {
      MaxPasses = 12;
      AllowedResolutions = new FailureResolutionType[] {
        FailureResolutionType.DetachElements,
        FailureResolutionType.UnlockConstraints,
        FailureResolutionType.SkipElements,
        FailureResolutionType.FixElements,
        FailureResolutionType.MoveElements,
        FailureResolutionType.SetValue,
        FailureResolutionType.QuitEditMode,
        FailureResolutionType.CreateElements,
        FailureResolutionType.Others
      };
    }

    /// <summary>Use this policy for a transaction the script opens itself (call before Commit).</summary>
    public void Attach(Transaction transaction) {
      FailureHandlingOptions options = transaction.GetFailureHandlingOptions();
      options.SetFailuresPreprocessor(this);
      options.SetClearAfterRollback(true);
      transaction.SetFailureHandlingOptions(options);
      Passes = 0;
      _deferred = new HashSet<string>();
      _waitingForEvents = false;
    }

    /// <summary>
    /// Resolves one failure with the first usable type (AllowedResolutions when none is given).
    /// DeleteElements is only used when AllowDeleteElements is true. A type already attempted
    /// for this failure in the current transaction is skipped, so a failure that keeps coming
    /// back cannot loop forever.
    /// </summary>
    public bool TryResolve(FailuresAccessor accessor, FailureMessageAccessor failure, params FailureResolutionType[] types) {
      try {
        if (!failure.HasResolutions()) {
          Log.Add(""no resolution available: "" + Describe(failure));
          return false;
        }
        List<FailureResolutionType> candidates = new List<FailureResolutionType>(
          (types == null || types.Length == 0) ? AllowedResolutions : types);
        if (AllowDeleteElements && !candidates.Contains(FailureResolutionType.DeleteElements))
          candidates.Add(FailureResolutionType.DeleteElements);
        IList<FailureResolutionType> attempted = accessor.GetAttemptedResolutionTypes(failure);
        foreach (FailureResolutionType type in candidates) {
          if (type == FailureResolutionType.Invalid || type == FailureResolutionType.Default) continue;
          if (type == FailureResolutionType.DeleteElements && !AllowDeleteElements) continue;
          if (!failure.HasResolutionOfType(type)) continue;
          if (attempted != null && attempted.Contains(type)) continue;
          if (!accessor.IsFailureResolutionPermitted(failure, type)) continue;
          failure.SetCurrentResolutionType(type);
          accessor.ResolveFailure(failure);
          Log.Add(""resolved with "" + type + "": "" + Describe(failure));
          return true;
        }
        Log.Add(""no usable resolution ("" + ResolutionInfo(failure) + ""): "" + Describe(failure));
      } catch (Exception ex) {
        Log.Add(""resolve failed ("" + ex.Message + ""): "" + Describe(failure));
      }
      return false;
    }

    public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor) {
      Passes++;
      Errors.Clear();
      _waitingForEvents = false;

      bool rollback = false;
      bool resolvedAny = false;
      bool unresolved = false;
      bool eventsHadTheirChance = false;
      bool tooManyPasses = Passes > MaxPasses;
      HashSet<string> deferredNow = new HashSet<string>();

      foreach (FailureMessageAccessor failure in accessor.GetFailureMessages()) {
        FailureSeverity severity = failure.GetSeverity();
        if (tooManyPasses) {
          if (severity != FailureSeverity.Warning) Errors.Add(Describe(failure));
          continue;
        }

        FailureAction action = FailureAction.Default;
        if (Handler != null) {
          try {
            action = Handler(accessor, failure);
          } catch (Exception ex) {
            Log.Add(""Handler threw "" + ex.GetType().Name + "": "" + ex.Message + "" ("" + Describe(failure) + "")"");
            action = severity == FailureSeverity.Warning ? FailureAction.Default : FailureAction.Rollback;
          }
        }

        if (action == FailureAction.Rollback) {
          rollback = true;
          Errors.Add(Describe(failure));
          continue;
        }
        if (action == FailureAction.Handled) {
          if (severity != FailureSeverity.Warning) {
            resolvedAny = true;
            ErrorsResolved++;
            Log.Add(""handled by script: "" + Describe(failure));
          }
          continue;
        }

        if (severity == FailureSeverity.Warning) {
          if (action == FailureAction.Keep) continue;
          if (action == FailureAction.Resolve && TryResolve(accessor, failure)) {
            resolvedAny = true;
            continue;
          }
          accessor.DeleteWarning(failure);
          WarningsDeleted++;
          continue;
        }

        if (severity == FailureSeverity.DocumentCorruption) {
          rollback = true;
          Errors.Add(Describe(failure));
          continue;
        }

        bool wantResolve = action == FailureAction.Resolve
          || (action == FailureAction.Default && ResolveErrors);
        if (wantResolve && TryResolve(accessor, failure)) {
          resolvedAny = true;
          ErrorsResolved++;
          continue;
        }

        unresolved = true;
        Errors.Add(Describe(failure) + "" ["" + ResolutionInfo(failure) + ""]"");
        if (DeferToEvents && EventsAvailable) {
          string key = Key(failure);
          IList<FailureResolutionType> attempted = accessor.GetAttemptedResolutionTypes(failure);
          bool anyAttempt = attempted != null && attempted.Count > 0;
          // Deferred in the previous pass and still nobody tried to resolve it.
          if (_deferred.Contains(key) && !anyAttempt) eventsHadTheirChance = true;
          deferredNow.Add(key);
        }
      }

      if (tooManyPasses) {
        Log.Add(""stopped after "" + MaxPasses + "" commit attempts: rolled back"");
        return FailureProcessingResult.ProceedWithRollBack;
      }
      if (rollback) return FailureProcessingResult.ProceedWithRollBack;
      if (unresolved && !(DeferToEvents && EventsAvailable)) return FailureProcessingResult.ProceedWithRollBack;
      if (unresolved && eventsHadTheirChance) {
        Log.Add(""no FailuresProcessing handler resolved the error(s): rolled back"");
        return FailureProcessingResult.ProceedWithRollBack;
      }
      // Something was resolved: commit again, whatever is left comes back in the next pass.
      if (resolvedAny) return FailureProcessingResult.ProceedWithCommit;
      if (unresolved) {
        // Hand the errors to the FailuresProcessing handlers of the script.
        _deferred = deferredNow;
        _waitingForEvents = true;
        return FailureProcessingResult.Continue;
      }
      return FailureProcessingResult.Continue;
    }

    /// <summary>
    /// ARC's FailuresProcessing safety net (subscribed by ARC while the script runs). When this
    /// policy handed errors to the event, it requests another commit attempt so the preprocessor
    /// gets the final say: errors a script handler resolved are gone, errors nobody touched are
    /// rolled back silently instead of opening Revit's modal dialog. Revit uses the most
    /// prohibitive result of all handlers, so a script handler asking for rollback still wins.
    /// </summary>
    public void OnFailuresProcessing(object sender, Autodesk.Revit.DB.Events.FailuresProcessingEventArgs e) {
      if (!_waitingForEvents) return;
      _waitingForEvents = false;
      try {
        if (e.GetProcessingResult() == FailureProcessingResult.Continue)
          e.SetProcessingResult(FailureProcessingResult.ProceedWithCommit);
      } catch (Exception ex) {
        Log.Add(""FailuresProcessing safety net failed: "" + ex.Message);
      }
    }

    public static string Describe(FailureMessageAccessor failure) {
      string text;
      try { text = failure.GetDescriptionText(); } catch (Exception) { text = ""(no description)""; }
      try {
        List<string> ids = new List<string>();
        foreach (ElementId id in failure.GetFailingElementIds()) {
          if (ids.Count == 8) { ids.Add(""...""); break; }
          ids.Add(id.ToString());
        }
        if (ids.Count > 0) text = text + "" [elements "" + string.Join("", "", ids.ToArray()) + ""]"";
      } catch (Exception) { }
      return text;
    }

    private static string ResolutionInfo(FailureMessageAccessor failure) {
      try {
        if (!failure.HasResolutions()) return ""no resolution"";
        List<string> types = new List<string>();
        foreach (FailureResolutionType type in (FailureResolutionType[])Enum.GetValues(typeof(FailureResolutionType))) {
          if (type == FailureResolutionType.Invalid || type == FailureResolutionType.Default) continue;
          if (failure.HasResolutionOfType(type)) types.Add(type.ToString());
        }
        return ""resolutions: "" + string.Join("", "", types.ToArray())
          + ""; default '"" + failure.GetDefaultResolutionCaption() + ""'"";
      } catch (Exception) {
        return ""resolutions unknown"";
      }
    }

    private static string Key(FailureMessageAccessor failure) {
      List<string> ids = new List<string>();
      foreach (ElementId id in failure.GetFailingElementIds()) ids.Add(id.ToString());
      ids.Sort(StringComparer.Ordinal);
      return failure.GetFailureDefinitionId().Guid.ToString() + ""|"" + string.Join("","", ids.ToArray());
    }
  }
";
}
