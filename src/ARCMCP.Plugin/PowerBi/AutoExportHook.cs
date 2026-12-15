using System;
using System.Threading.Tasks;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Newtonsoft.Json.Linq;
using ARCMCP.Plugin.Communication;

namespace ARCMCP.Plugin.PowerBi;

/// <summary>
/// Optional integration: when enabled, re-runs the Power BI export every time
/// the user saves the model. The export goes through the same socket call
/// as the wizard, so it respects all server-side settings (read-only mode,
/// audit log, etc.).
/// </summary>
public static class AutoExportHook
{
    private static PowerBiExportProfile? _profile;
    private static string? _targetDocumentPath;
    private static bool _attached;
    private static EventHandler<DocumentSavedEventArgs>? _handler;

    /// <summary>
    /// Attiva l'auto-export per il documento specificato.
    /// Se già attivato, aggiorna solo profilo e documento target senza
    /// ri-sottoscrivere l'evento (evita doppia registrazione del delegate).
    /// </summary>
    public static void Enable(PowerBiExportProfile profile, Document targetDocument)
    {
        _profile = profile;
        _targetDocumentPath = targetDocument?.PathName;

        if (_attached) return; // aggiorna solo i campi, non ri-registrare

        var ui = ARCMCPApp.Instance?.UiApplication;
        if (ui == null) return;

        _handler = OnDocumentSaved;
        ui.Application.DocumentSaved += _handler;
        _attached = true;
    }

    public static void Disable()
    {
        var ui = ARCMCPApp.Instance?.UiApplication;
        if (ui != null && _attached && _handler != null)
        {
            ui.Application.DocumentSaved -= _handler;
        }
        _attached = false;
        _profile = null;
        _targetDocumentPath = null;
    }

    private static async void OnDocumentSaved(object? sender, DocumentSavedEventArgs e)
    {
        if (_profile == null) return;

        // Filtra per documento: esporta solo se il documento salvato corrisponde
        // a quello per cui è stato attivato l'auto-export.
        if (_targetDocumentPath != null &&
            !string.Equals(e.Document?.PathName, _targetDocumentPath,
                StringComparison.OrdinalIgnoreCase))
            return;

        try
        {
            // ARC MCP Revit: talk to the server of the document that was just saved.
            var port = ARCMCPApp.Instance?.GetPortFor(e.Document) ?? 0;
            if (port <= 0) return;

            var input = new JObject
            {
                ["categories"] = new JArray(_profile.Categories),
                ["includeTypeParameters"] = _profile.IncludeTypeParameters,
                ["maxElements"] = _profile.MaxElements
            };
            if (_profile.InstanceParameters.Count > 0 || _profile.TypeParameters.Count > 0)
            {
                var allParams = new System.Collections.Generic.List<string>(_profile.InstanceParameters);
                allParams.AddRange(_profile.TypeParameters);
                input["parameterNames"] = new JArray(allParams);
            }
            if (!string.IsNullOrEmpty(_profile.OutputFolder)) input["outputFolder"] = _profile.OutputFolder;
            if (!string.IsNullOrEmpty(_profile.FileName))
                input["fileName"] = _profile.OverwriteFile
                    ? _profile.FileName
                    : InsertTimestamp(_profile.FileName!);

            await ARCMCPJsonRpcClient.InvokeAsync(port, "push_to_powerbi", input);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine($"[ARCMCP] Auto-export failed: {ex.Message}");
        }
    }

    private static string InsertTimestamp(string fileName)
    {
        var ext = System.IO.Path.GetExtension(fileName);
        var stem = System.IO.Path.GetFileNameWithoutExtension(fileName);
        return $"{stem}_{DateTime.Now:yyyyMMdd_HHmmss}{ext}";
    }
}
