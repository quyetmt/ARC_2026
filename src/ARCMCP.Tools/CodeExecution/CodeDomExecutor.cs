// CodeDom executor for .NET Framework 4.8 (Revit 2022/2023/2024)
// On net8+ builds, Roslyn is used instead — this file is excluded via #if.
#if !REVIT2025_OR_GREATER
using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using Autodesk.Revit.DB;
using Microsoft.CSharp;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ARCMCP.Core.Results;

namespace ARCMCP.Tools.CodeExecution;

/// <summary>
/// Compiles and executes C# code using CSharpCodeProvider (CodeDom).
/// Fallback for Revit 2023/2024 where Roslyn Scripting is not available.
/// </summary>
public static class CodeDomExecutor
{
    public static CortexResult<object> Execute(
        string code,
        ScriptGlobals globals,
        string transactionMode = "auto")
    {
        try
        {
            // Wrap user code in a class with a static method
            var wrappedCode = ScriptSource.Wrap(code);

            // Compile
            var provider = new CSharpCodeProvider();
            var parameters = new CompilerParameters
            {
                GenerateInMemory = true,
                GenerateExecutable = false,
                IncludeDebugInformation = false,
            };

            // Add references from loaded assemblies, deduplicated by simple
            // assembly name to avoid conflicts from other Revit add-ins.
            var seenReferences = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    if (!asm.IsDynamic && !string.IsNullOrEmpty(asm.Location))
                    {
                        var name = asm.GetName().Name ?? string.Empty;
                        if (seenReferences.Add(name))
                            parameters.ReferencedAssemblies.Add(asm.Location);
                    }
                }
                catch { }
            }

            var compileResult = provider.CompileAssemblyFromSource(parameters, wrappedCode);

            if (compileResult.Errors.HasErrors)
            {
                var errors = new List<string>();
                foreach (CompilerError err in compileResult.Errors)
                {
                    if (!err.IsWarning)
                        errors.Add($"Line {err.Line - ScriptSource.PrefixLines}: {err.ErrorText}");
                }
                return CortexResult<object>.Fail(
                    CortexErrorCode.InvalidInput,
                    $"Compilation error:\n{string.Join("\n", errors)}",
                    suggestion: "Check C# syntax (Revit 2022-2024 scripts are compiled as C# 5). Globals: document (Document), uiDocument (UIDocument), app (Application), failureHandling.");
            }

            // Execute (transaction mode + failure policy shared with the Roslyn executor)
            return ScriptExecution.Run(
                compileResult.CompiledAssembly, globals, transactionMode, code, SerializeResult);
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        {
            return CortexResult<object>.Fail(
                CortexErrorCode.Unknown,
                $"Runtime error: {ex.InnerException}",
                suggestion: "Check variable names, null references, and Revit API usage. Full stack trace above.");
        }
        catch (Exception ex)
        {
            return CortexResult<object>.Fail(
                CortexErrorCode.Unknown,
                $"Execution error: {ex.Message}");
        }
    }

    private static object SerializeResult(object? result)
    {
        if (result == null)
            return new { result = (object?)null };

        if (result is string || result is int || result is long || result is double || result is float || result is bool)
            return new { result };

        if (result is Element elem)
            // H10: elem.Id.IntegerValue truncates 64-bit IDs on R2024 (net48). Use the
            // version-guarded helper (Value on R2024+, IntegerValue cast on R2023).
            return new { elementId = Utilities.ToolHelpers.GetElementIdValue(elem.Id), name = elem.Name, category = elem.Category?.Name };

        try
        {
            var json = JsonConvert.SerializeObject(result, new JsonSerializerSettings
            {
                ReferenceLoopHandling = ReferenceLoopHandling.Ignore,
                MaxDepth = 5,
                Error = (sender, args) => args.ErrorContext.Handled = true
            });
            var token = JToken.Parse(json);
            // The result envelope expects a JObject. A script that returns a collection
            // (List/array) parses to a JArray — wrap it so it doesn't fail downstream with
            // "Object serialized to Array. JObject instance expected."
            return token is JObject ? token : new JObject { ["result"] = token };
        }
        catch
        {
            return new { result = result.ToString() };
        }
    }
}
#endif
