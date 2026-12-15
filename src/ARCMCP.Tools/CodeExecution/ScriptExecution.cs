using System;
using System.Reflection;
using Autodesk.Revit.DB;
using Newtonsoft.Json.Linq;
using ARCMCP.Core.Results;

namespace ARCMCP.Tools.CodeExecution;

/// <summary>
/// Runs a compiled script (ScriptRunner.Run) under one of the transaction modes.
/// Shared by the Roslyn (Revit 2025+) and CodeDom (Revit 2022-2024) executors so
/// both behave the same.
///
/// Failure handling: the script's own policy object (<c>failureHandling</c>, see
/// <see cref="ScriptSource"/>) is the transaction's failures preprocessor. By
/// default it deletes warnings and rolls back on errors without any dialog; the
/// script can make it resolve errors, decide per failure, or hand errors to its
/// own FailuresProcessing handlers.
/// </summary>
public static class ScriptExecution
{
    public const string ModeAuto = "auto";
    public const string ModeNone = "none";
    public const string ModeGroup = "group";

    public const string ValidModes =
        "auto (ARC wraps the script in one transaction), " +
        "manual (the script opens and commits its own transactions; alias: none), " +
        "group (ARC opens a TransactionGroup, the script opens transactions inside it), " +
        "readonly (no transaction)";

    /// <summary>Canonical mode for a requested value, or null when it is not a known mode.</summary>
    public static string? NormalizeMode(string? requested)
    {
        switch ((requested ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "":
            case "auto":
                return ModeAuto;
            case "none":
            case "manual":
            case "readonly":
            case "read-only":
                return ModeNone;
            case "group":
                return ModeGroup;
            default:
                return null;
        }
    }

    public static CortexResult<object> Run(
        Assembly scriptAssembly,
        ScriptGlobals globals,
        string? transactionMode,
        string userCode,
        Func<object?, object> serializeResult)
    {
        var mode = NormalizeMode(transactionMode);
        if (mode == null)
        {
            return CortexResult<object>.Fail(
                CortexErrorCode.InvalidInput,
                $"Unknown transactionMode '{transactionMode}'.",
                suggestion: "Valid values: " + ValidModes + ".");
        }

        var type = scriptAssembly.GetType(ScriptSource.RunnerTypeName, throwOnError: true)!;
        var method = type.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException("ScriptRunner.Run not found in the compiled script.");

        var failures = ScriptFailureBridge.Create(
            scriptAssembly, ScriptSource.SourceUsesFailureEvents(userCode));
        var args = new object[] { globals.document, globals.uiDocument, globals.app, failures.Instance };

        object? result;
        failures.Watch(globals.app);
        try
        {
            if (mode == ModeNone)
            {
                // The script manages its own transactions (failureHandling.Attach(tx) to use the policy).
                result = method.Invoke(null, args);
            }
            else if (mode == ModeGroup)
            {
                using var txGroup = new TransactionGroup(globals.document, "ARC MCP Revit: Script Group");
                txGroup.Start();
                try
                {
                    result = method.Invoke(null, args);
                    if (txGroup.GetStatus() == TransactionStatus.Started
                        && txGroup.Assimilate() != TransactionStatus.Committed)
                    {
                        return CortexResult<object>.Fail(
                            CortexErrorCode.TransactionFailed,
                            "Revit rolled back the script transaction group on commit.",
                            suggestion: "The script triggered a Revit error during commit. Fix the reported model errors and retry.");
                    }
                }
                catch
                {
                    if (txGroup.GetStatus() == TransactionStatus.Started)
                        txGroup.RollBack();
                    throw;
                }
            }
            else
            {
                using var tx = new Transaction(globals.document, ScriptSource.TransactionName);
                failures.AttachTo(tx);
                tx.Start();
                try
                {
                    result = method.Invoke(null, args);
                    if (tx.GetStatus() == TransactionStatus.Started
                        && tx.Commit() != TransactionStatus.Committed)
                    {
                        return CortexResult<object>.Fail(
                            CortexErrorCode.TransactionFailed,
                            "Revit rolled back the script transaction: " + failures.DescribeErrors() + LogSuffix(failures),
                            suggestion: "Nothing was changed. To decide per failure instead of rolling back, use the script global " +
                                        "failureHandling before the failing change: failureHandling.ResolveErrors = true; (resolve without " +
                                        "deleting elements; add failureHandling.AllowDeleteElements = true; to allow deletion) or " +
                                        "failureHandling.Handler = (accessor, failure) => FailureAction.Resolve; (also Rollback, Delete, Keep, Handled, Default).");
                    }
                }
                catch
                {
                    if (tx.GetStatus() == TransactionStatus.Started)
                        tx.RollBack();
                    throw;
                }
            }
        }
        finally
        {
            failures.Unwatch();
        }

        return CortexResult<object>.Ok(WithFailureSummary(serializeResult(result), failures));
    }

    private static string LogSuffix(ScriptFailureBridge failures)
    {
        var log = failures.Log;
        if (log.Count == 0) return string.Empty;
        var take = Math.Min(log.Count, 3);
        return " | failureHandling log: " + string.Join("; ", log.GetRange(0, take));
    }

    /// <summary>Adds what the failure policy did (warnings deleted, errors resolved) to the result.</summary>
    private static object WithFailureSummary(object data, ScriptFailureBridge failures)
    {
        var summary = failures.Summary();
        if (summary == null) return data;
        try
        {
            var json = data as JObject ?? JObject.FromObject(data);
            json["failureHandling"] = summary;
            return json;
        }
        catch
        {
            return data;
        }
    }
}
