using System;
using System.Collections.Generic;
using System.Reflection;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Newtonsoft.Json.Linq;

namespace ARCMCP.Tools.CodeExecution;

/// <summary>
/// Host-side handle on the <c>ScriptFailures</c> object that is compiled into every
/// script assembly (see <see cref="ScriptSource"/>). The script type is unknown to
/// this assembly at compile time, so it is used through the Revit
/// <see cref="IFailuresPreprocessor"/> interface and reflection on BCL-typed members.
/// </summary>
public sealed class ScriptFailureBridge
{
    private readonly object _instance;
    private readonly Type _type;
    private EventHandler<FailuresProcessingEventArgs>? _eventHandler;
    private Application? _watchedApp;

    private ScriptFailureBridge(object instance)
    {
        _instance = instance;
        _type = instance.GetType();
    }

    /// <summary>The object passed to the script as the <c>failureHandling</c> global.</summary>
    public object Instance => _instance;

    /// <summary>
    /// Creates the policy object of a compiled script. <paramref name="deferToEvents"/> is the
    /// initial value of ScriptFailures.DeferToEvents (true when the script source subscribes
    /// to FailuresProcessing itself); the script can change it.
    /// </summary>
    public static ScriptFailureBridge Create(Assembly scriptAssembly, bool deferToEvents)
    {
        var type = scriptAssembly.GetType(ScriptSource.FailuresTypeName, throwOnError: true)!;
        var instance = Activator.CreateInstance(type)
            ?? throw new InvalidOperationException("Could not create the script failure policy.");
        var bridge = new ScriptFailureBridge(instance);
        bridge.SetField("DeferToEvents", deferToEvents);
        return bridge;
    }

    /// <summary>Installs the policy on a transaction ARC owns: silent on warnings, silent rollback on unresolved errors.</summary>
    public void AttachTo(Transaction transaction)
    {
        var options = transaction.GetFailureHandlingOptions();
        options.SetFailuresPreprocessor((IFailuresPreprocessor)_instance);
        options.SetClearAfterRollback(true);
        transaction.SetFailureHandlingOptions(options);
    }

    /// <summary>
    /// Subscribes the policy's safety net to Application.FailuresProcessing for the duration of
    /// the script. Without it, errors handed to event handlers that nobody resolves would open
    /// Revit's modal dialog and freeze the bridge; the policy only defers when this succeeded.
    /// </summary>
    public void Watch(Application app)
    {
        try
        {
            _eventHandler = (EventHandler<FailuresProcessingEventArgs>)Delegate.CreateDelegate(
                typeof(EventHandler<FailuresProcessingEventArgs>), _instance, "OnFailuresProcessing");
            app.FailuresProcessing += _eventHandler;
            _watchedApp = app;
            SetField("EventsAvailable", true);
        }
        catch (Exception ex)
        {
            _eventHandler = null;
            _watchedApp = null;
            SetField("EventsAvailable", false);
            System.Diagnostics.Trace.WriteLine($"[ARCMCP] FailuresProcessing safety net not installed: {ex.Message}");
        }
    }

    public void Unwatch()
    {
        if (_watchedApp == null || _eventHandler == null) return;
        try { _watchedApp.FailuresProcessing -= _eventHandler; }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine($"[ARCMCP] FailuresProcessing safety net not removed: {ex.Message}");
        }
        _watchedApp = null;
        _eventHandler = null;
    }

    public List<string> Errors => GetField<List<string>>("Errors") ?? new List<string>();
    public List<string> Log => GetField<List<string>>("Log") ?? new List<string>();
    public int WarningsDeleted => GetField<int>("WarningsDeleted");
    public int ErrorsResolved => GetField<int>("ErrorsResolved");
    public int Passes => GetField<int>("Passes");

    /// <summary>"; "-joined unresolved errors for the Fail message.</summary>
    public string DescribeErrors()
    {
        var errors = Errors;
        if (errors.Count == 0)
            return "Revit rolled back the transaction (no error description available)";
        var take = Math.Min(errors.Count, 3);
        var head = string.Join("; ", errors.GetRange(0, take));
        return errors.Count > take ? head + $"; (+{errors.Count - take} more)" : head;
    }

    /// <summary>What the policy did, for the tool result. Null when no failure was raised.</summary>
    public JObject? Summary()
    {
        var log = Log;
        if (Passes == 0 && log.Count == 0) return null;
        var summary = new JObject
        {
            ["warningsDeleted"] = WarningsDeleted,
            ["errorsResolved"] = ErrorsResolved,
            ["commitAttempts"] = Passes,
        };
        if (log.Count > 0) summary["log"] = new JArray(log.ToArray());
        return summary;
    }

    private T? GetField<T>(string name)
    {
        var field = _type.GetField(name, BindingFlags.Public | BindingFlags.Instance);
        return field?.GetValue(_instance) is T value ? value : default;
    }

    private void SetField(string name, object value)
        => _type.GetField(name, BindingFlags.Public | BindingFlags.Instance)?.SetValue(_instance, value);
}
