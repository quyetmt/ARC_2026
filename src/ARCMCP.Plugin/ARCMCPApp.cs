using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using ARCMCP.Core.Session;
using ARCMCP.Plugin.Caching;
using ARCMCP.Plugin.Communication;
using ARCMCP.Plugin.Discovery;
using ARCMCP.Plugin.PowerBiLive;
using ARCMCP.Plugin.Threading;
using ARCMCP.Plugin.UI;
using System;
using System.Reflection;
#if REVIT2025_OR_GREATER
using System.Runtime.Loader;
#endif

namespace ARCMCP.Plugin;

public class ARCMCPApp : IExternalApplication
{
    private DocumentServerManager? _servers;
    private CortexRouter? _router;
    private CortexSession? _session;
    private DocumentChangeWatcher? _cacheWatcher;
    private UIApplication? _uiApplication;
    private Autodesk.Revit.UI.PushButton? _connectButton;
    private UI.AutoModeWindow? _autoModeWindow;
    private PbiSelectHttpListener? _pbiSelectListener;
    private PbiActionEventHandler? _pbiActionHandler;
    private ExternalEvent? _pbiActionEvent;

    public static ARCMCPApp? Instance { get; private set; }

    /// <summary>
    /// Fired on the calling thread whenever the server starts, stops, or crashes.
    /// Subscribers must marshal to the UI thread themselves if needed.
    /// </summary>
    public event Action? ServiceStateChanged;

    /// <summary>ARC MCP Revit: true when the active document has a running server.</summary>
    public bool IsServiceRunning => ActiveServer?.Socket.IsRunning == true;

    /// <summary>ARC MCP Revit: port of the active document's server (0 when none).</summary>
    public int Port => ActiveServer?.Port ?? 0;

    /// <summary>ARC MCP Revit: every per-document server of this Revit session.</summary>
    public DocumentServerManager? Servers => _servers;

    /// <summary>Port of the server that serves <paramref name="document"/> (0 when none).</summary>
    public int GetPortFor(Document? document) => _servers?.Find(document)?.Port ?? 0;

    private DocumentServerManager.DocumentServer? ActiveServer
        => _servers?.Find(_uiApplication?.ActiveUIDocument?.Document);
    public UIApplication? UiApplication => _uiApplication;
    public CortexRouter? Router => _router;
    public CortexSession? Session => _session;

    public Result OnStartup(UIControlledApplication application)
    {
        Instance = this;

        // Roslyn (send_code_to_revit, net8+) needs Microsoft.CodeAnalysis 4.12 plus its
        // System.Collections.Immutable / System.Reflection.Metadata 8.0 dependencies.
        // Revit loads every add-in into ONE shared AssemblyLoadContext and does not probe
        // our plugin folder for these, so a sibling add-in's older copy (or the missing
        // 8.0 deps) breaks the bind with "Could not load Microsoft.CodeAnalysis 4.12.0.0".
        // Serve our own bundled copies from the plugin folder so they always win.
        RegisterDependencyResolver();

        try
        {
            // Create ribbon panel
            CreateRibbonPanel(application);

            // Initialize session, router, and tools
            var store = new SessionStore();
            _session = new CortexSession(store);
            _session.ConfirmAction = (action, count, desc) =>
                ConfirmationHelper.ConfirmWithSession(action, count, desc, _session);
            _session.CriticalConfirmAction = ConfirmationHelper.ConfirmCritical;
            _session.AutoModeActivity += OnAutoModeActivity;
            ConfirmationHelper.AutoModeChanged += OnAutoModeChanged;
            var analyzer = new DocumentAnalyzer();

            _router = new CortexRouter(_session, analyzer);

            var toolsAssembly = LoadToolsAssembly();
            if (toolsAssembly != null)
            {
                _router.RegisterToolsFromAssembly(toolsAssembly);
            }

            // Also scan the Plugin assembly itself: a few tools (Power BI Live
            // auth/REST) live here because they depend on MSAL.NET which is
            // referenced by the Plugin, not the Tools project.
            _router.RegisterToolsFromAssembly(Assembly.GetExecutingAssembly());

            // Create thread dispatcher for Revit main thread execution
            var executionHandler = new ToolExecutionHandler();
            executionHandler.EnsureDocument = EnsureSessionDocument;
            var externalEvent = ExternalEvent.Create(executionHandler);
            var dispatcher = new RevitThreadDispatcher(executionHandler, externalEvent);
            _router.SetDispatcher(dispatcher);

            // Load disabled tools and read-only mode from settings
            LoadDisabledTools();
            LoadReadOnlyMode();

            // ARC MCP Revit: no upstream update check / update popup (this is a fork).
            // Register ARC MCP Revit in this Windows user's AI clients (hidden; a no-op when nothing is new).
            ClientRegistrationBootstrap.RunInBackground();

            // Create the PBI action ExternalEvent (registered once at startup,
            // used whenever the Power BI Desktop visual sends a pbi-* request)
            _pbiActionHandler = new PbiActionEventHandler();
            _pbiActionEvent = ExternalEvent.Create(_pbiActionHandler);

            // ARC MCP Revit: one server per document, started automatically when the
            // document opens (see OnDocumentOpened) on the first free port.
            _servers = new DocumentServerManager(_router,
                application.ControlledApplication.VersionNumber);
            _servers.Changed += OnServersChanged;

            // Listen for document events
            application.ControlledApplication.DocumentOpened += OnDocumentOpened;
            application.ControlledApplication.DocumentCreated += OnDocumentCreated;
            application.ControlledApplication.DocumentClosing += OnDocumentClosing;
            application.ControlledApplication.DocumentSavedAs += OnDocumentSavedAs;

            // Subscribe the tool-result cache to model-change events. The watcher
            // bumps DocumentVersion and drops Document/Transaction entries so
            // cached reads can never outlive the model state they describe.
            _cacheWatcher = new DocumentChangeWatcher(_session);
            _cacheWatcher.Attach(application.ControlledApplication);

            // Capture UIApplication when Revit is idle (needed for ViewActivated hook)
            application.Idling += OnIdling;

            System.Diagnostics.Trace.WriteLine(
                $"[ARCMCP] Started. {_router.TotalToolCount} tools registered.");

            return Result.Succeeded;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine($"[ARCMCP] Startup failed: {ex}");
            return Result.Failed;
        }
    }

    public Result OnShutdown(UIControlledApplication application)
    {
        try
        {
            UnregisterDependencyResolver();
            ConfirmationHelper.AutoModeChanged -= OnAutoModeChanged;
            _pbiSelectListener?.Dispose();
            _pbiSelectListener = null;
            _servers?.StopAll();
            application.ControlledApplication.DocumentOpened -= OnDocumentOpened;
            application.ControlledApplication.DocumentCreated -= OnDocumentCreated;
            application.ControlledApplication.DocumentClosing -= OnDocumentClosing;
            application.ControlledApplication.DocumentSavedAs -= OnDocumentSavedAs;
            application.Idling -= OnIdling;
            if (_uiApplication != null)
                _uiApplication.ViewActivated -= OnViewActivated;

            _cacheWatcher?.Dispose();
            _cacheWatcher = null;

            // Delete all TEMP scripts generated during this session
            CleanupTempScripts();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine($"[ARCMCP] Shutdown error: {ex.Message}");
        }
        return Result.Succeeded;
    }

    /// <summary>
    /// ARC MCP Revit: starts the server of <paramref name="document"/> (the active
    /// document when null) on the first free port. Silent.
    /// </summary>
    public void StartService(Document? document = null)
    {
        document ??= _uiApplication?.ActiveUIDocument?.Document;
        if (_servers == null || document == null) return;

        var isActive = CortexRouter.IsSameDocument(
            _uiApplication?.ActiveUIDocument?.Document, document);
        if (_servers.Start(document, markActive: isActive || _servers.Servers.Count == 0) != null)
            StartPbiListenerIfNeeded();
    }

    /// <summary>ARC MCP Revit: stops the server of <paramref name="document"/> (active document when null).</summary>
    public void StopService(Document? document = null)
    {
        document ??= _uiApplication?.ActiveUIDocument?.Document;
        _servers?.Stop(document);
    }

    /// <summary>
    /// Runs on the Revit main thread inside the tool's external event: points the
    /// session at the document the request's port belongs to.
    /// </summary>
    private void EnsureSessionDocument(object document, UIApplication app)
    {
        if (_uiApplication == null) _uiApplication = app;
        if (_router == null || _session == null) return;
        if (CortexRouter.IsSameDocument(_session.Store.Get<object>("activeDocument"), document))
            return;

        var locale = document is Document doc ? LocaleDetector.Detect(doc) : "en";
        _router.OnDocumentChanged(document, locale);
        _session.Store.Set("uiApplication", app);
    }

    private void StartPbiListenerIfNeeded()
    {
        // Start PBI Desktop -> Revit HTTP listener on port 27016 (skipped silently
        // when another add-in already owns the port).
        if (_pbiSelectListener == null && _pbiActionHandler != null && _pbiActionEvent != null)
        {
            var handler = _pbiActionHandler;
            handler.BindExternalEvent(_pbiActionEvent);

            _pbiSelectListener = new PbiSelectHttpListener(
                new PbiSelectHttpListener.Callbacks(
                    selection:       (ids, action) => _uiApplication == null ? null : handler.DispatchSelection(ids, action),
                    color:           items         => _uiApplication == null ? null : handler.DispatchColor(items),
                    resetOverrides:  ()            => _uiApplication == null ? null : handler.DispatchReset(),
                    createView:      (ids, name)   => _uiApplication == null ? null : handler.DispatchCreateView(ids, name),
                    selectionRich:   input => RichDispatch(handler, input, isCreateView: false),
                    createViewRich:  input => RichDispatch(handler, input, isCreateView: true)),
                port: 27016);
            _pbiSelectListener.Start();
        }
    }

    private void OnServersChanged()
    {
        UpdateConnectionButtonIcon();
        ServiceStateChanged?.Invoke();
    }

    /// <summary>
    /// Shared rich-dispatch shim: forwards both Select and CreateView to the
    /// handler's *Rich overload, then unpacks Request.Error into the
    /// structured listener response.
    /// </summary>
    private PbiSelectHttpListener.RichRequestResult RichDispatch(
        PbiActionEventHandler handler,
        PbiSelectHttpListener.RichRequestInput input,
        bool isCreateView)
    {
        if (_uiApplication == null)
            return PbiSelectHttpListener.RichRequestResult.Fail("no_application", "ARC MCP Revit not bound to a UIApplication.");

        var req = isCreateView
            ? handler.DispatchCreateViewRich(input.ElementIds, input.UniqueIds, input.ViewName, input.DocumentTitle)
            : handler.DispatchSelectionRich(input.ElementIds, input.UniqueIds, input.Action, input.DocumentTitle);

        // Request.Error is "code:message"; parse and forward.
        if (!string.IsNullOrEmpty(req.Error))
        {
            var sep = req.Error!.IndexOf(':');
            return sep > 0
                ? PbiSelectHttpListener.RichRequestResult.Fail(req.Error.Substring(0, sep), req.Error.Substring(sep + 1))
                : PbiSelectHttpListener.RichRequestResult.Fail(req.Error, req.Error);
        }
        return PbiSelectHttpListener.RichRequestResult.Ok(req.Result);
    }

    private void UpdateConnectionButtonIcon()
    {
        if (_connectButton == null) return;
        var server = ActiveServer;
        bool active = server?.Socket.IsRunning == true;
        _connectButton.Image = IconFactory.CreateConnectionIcon(16, active);
        _connectButton.LargeImage = IconFactory.CreateConnectionIcon(32, active);
        _connectButton.ToolTip = active
            ? $"ARC MCP Revit: '{server!.Info.DocumentTitle}' on port {server.Port}. Click to stop the server of this file."
            : "ARC MCP Revit: start the server of the active file.";
    }

    /// <summary>
    /// Called when Auto mode is activated or deactivated. Shows a non-modal
    /// floating window while Auto is active and closes it when Auto stops.
    /// Marshals to the UI thread since the activating "Auto" click and the
    /// deactivation paths can originate off the UI thread.
    /// </summary>
    private void OnAutoModeChanged(bool active)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke((System.Action)(() => OnAutoModeChanged(active)));
            return;
        }

        if (active)
        {
            if (_autoModeWindow != null) return; // already showing
            try
            {
                var revitHandle = System.Diagnostics.Process.GetCurrentProcess().MainWindowHandle;
                _autoModeWindow = new UI.AutoModeWindow(revitHandle);
                _autoModeWindow.StopRequested += OnAutoModeWindowStopRequested;
                _autoModeWindow.Closed += (_, _) => _autoModeWindow = null;
                _autoModeWindow.Show();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine(
                    $"[ARCMCP] Could not show Auto mode window: {ex.Message}");
                _autoModeWindow = null;
            }
        }
        else
        {
            // Auto turned off from somewhere other than the window (e.g. document
            // close). Close without re-triggering the stop callback.
            _autoModeWindow?.CloseFromHost();
            _autoModeWindow = null;
        }
    }

    /// <summary>
    /// Forwards an Auto-mode auto-approval to the floating window. Marshals to
    /// the UI thread because the signal originates on the tool-execution thread.
    /// </summary>
    private void OnAutoModeActivity()
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null) return;
        dispatcher.BeginInvoke((System.Action)(() => _autoModeWindow?.RegisterActivity()));
    }

    /// <summary>
    /// The floating window asked to stop Auto mode (button or X). Turn Auto off
    /// on the session; the resulting AutoModeChanged(false) is a no-op for the
    /// window since it is already closing.
    /// </summary>
    private void OnAutoModeWindowStopRequested()
    {
        if (_session != null)
            _session.AutoMode = false;
        ConfirmationHelper.NotifyAutoModeChanged(false);
    }

    private void CreateRibbonPanel(UIControlledApplication application)
    {
        RibbonPanel panel = application.CreateRibbonPanel("ARC MCP Revit");
        string assemblyLocation = Assembly.GetExecutingAssembly().Location;

        // Per-document server toggle (servers also start automatically on open)
        var connectBtnData = new PushButtonData(
            "ID_ARCMCP_TOGGLE", "MCP\r\nSwitch",
            assemblyLocation, "ARCMCP.Plugin.Commands.ToggleConnection");
        connectBtnData.ToolTip = "ARC MCP Revit: start the server of the active file.";
        connectBtnData.Image = IconFactory.CreateConnectionIcon(16, false);
        connectBtnData.LargeImage = IconFactory.CreateConnectionIcon(32, false);
        _connectButton = panel.AddItem(connectBtnData) as Autodesk.Revit.UI.PushButton;

        // Settings button (port range, auto start, tools)
        var settingsBtn = new PushButtonData(
            "ID_ARCMCP_SETTINGS", "Settings",
            assemblyLocation, "ARCMCP.Plugin.Commands.OpenSettings");
        settingsBtn.ToolTip = "ARC MCP Revit settings: port range per file, auto start, tools.";
        settingsBtn.Image = IconFactory.CreateSettingsIcon(16);
        settingsBtn.LargeImage = IconFactory.CreateSettingsIcon(32);
        panel.AddItem(settingsBtn);

        // Power BI export button
        var powerBiBtn = new PushButtonData(
            "ID_ARCMCP_POWERBI", "Power BI\r\nExport",
            assemblyLocation, "ARCMCP.Plugin.Commands.OpenPowerBiExport");
        powerBiBtn.ToolTip = "Export data and parameters to CSV for Power BI";
        powerBiBtn.Image = IconFactory.CreatePowerBiIcon(16);
        powerBiBtn.LargeImage = IconFactory.CreatePowerBiIcon(32);
        panel.AddItem(powerBiBtn);

        // Note: the upstream "Send log to support" button is not shipped in ARC MCP Revit.
        // Auto mode is stopped via a floating AutoModeWindow shown while active.
    }

    private void OnDocumentOpened(object? sender, DocumentOpenedEventArgs args)
    {
        var doc = args.Document;
        if (doc == null) return;

        var locale = LocaleDetector.Detect(doc);
        _router!.OnDocumentChanged(doc, locale);

        // Re-store UIApplication after session reinitialize (needed by send_code_to_revit)
        if (_uiApplication != null)
            _session?.Store.Set("uiApplication", _uiApplication);

        System.Diagnostics.Trace.WriteLine(
            $"[ARCMCP] Document opened. Locale: {locale}, " +
            $"Capabilities: {_router!.GetAvailableToolNames().Count} tools available");

        AutoStartServer(doc);
    }

    private void OnDocumentCreated(object? sender, DocumentCreatedEventArgs args)
    {
        AutoStartServer(args.Document);
    }

    private void OnDocumentSavedAs(object? sender, DocumentSavedAsEventArgs args)
    {
        _servers?.Refresh(args.Document);
    }

    /// <summary>ARC MCP Revit: silently start a server for every eligible document that opens.</summary>
    private void AutoStartServer(Document? doc)
    {
        try
        {
            var settings = Core.Security.CortexSettings.Load();
            if (!settings.AutoStart || !DocumentServerManager.IsEligible(doc, settings)) return;
            if (_servers?.Start(doc!, markActive: true) != null)
                StartPbiListenerIfNeeded();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine($"[ARCMCP] Auto start failed: {ex.Message}");
        }
    }

    private void OnDocumentClosing(object? sender, DocumentClosingEventArgs args)
    {
        try
        {
            // ARC MCP Revit: stop only this document's server (other files keep theirs).
            _servers?.Stop(args.Document);

            // Only reset the session when it currently points at the closing document.
            if (!CortexRouter.IsSameDocument(_session?.Store.Get<object>("activeDocument"), args.Document))
                return;

            // Clear session state (store, capabilities, locale). Reinitialize
            // sets AutoMode=false on the session; notify the UI so the floating
            // Auto mode window closes with the document.
            _session?.Reinitialize(new Core.Discovery.DocumentCapabilities(), "en");
            ConfirmationHelper.NotifyAutoModeChanged(false);

            System.Diagnostics.Trace.WriteLine(
                "[ARCMCP] Session reset: document closing");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine(
                $"[ARCMCP] Error on document closing: {ex.Message}");
        }
    }

    private void OnIdling(object? sender, Autodesk.Revit.UI.Events.IdlingEventArgs e)
    {
        if (_uiApplication != null) return;
        _uiApplication = sender as UIApplication;

        // Hook ViewActivated to detect document switches
        if (_uiApplication != null)
        {
            _uiApplication.ViewActivated += OnViewActivated;

            // Store UIApplication in session for send_code_to_revit
            _session?.Store.Set("uiApplication", _uiApplication);

            // If a document is already open, initialize the session now
            var doc = _uiApplication.ActiveUIDocument?.Document;
            if (doc != null && _router != null &&
                _session?.Store.Get<object>("activeDocument") == null)
            {
                var locale = LocaleDetector.Detect(doc);
                _router.OnDocumentChanged(doc, locale);
                System.Diagnostics.Trace.WriteLine(
                    $"[ARCMCP] Session initialized from Idling: {doc.Title}, locale: {locale}");
            }

            UpdateConnectionButtonIcon();
        }
    }

    private void OnViewActivated(object? sender, ViewActivatedEventArgs e)
    {
        var doc = e.CurrentActiveView?.Document;
        if (doc == null || _router == null) return;

        _servers?.MarkActive(doc);
        UpdateConnectionButtonIcon();

        // Only update if document changed
        var currentDoc = _session?.Store.Get<object>("activeDocument");
        if (currentDoc != doc)
        {
            var locale = LocaleDetector.Detect(doc);
            _router.OnDocumentChanged(doc, locale);
            // Re-store UIApplication after session reinitialize (needed by send_code_to_revit)
            if (_uiApplication != null)
                _session?.Store.Set("uiApplication", _uiApplication);
            System.Diagnostics.Trace.WriteLine(
                $"[ARCMCP] Document switched: {doc.Title}, locale: {locale}");
        }
    }

    private void LoadReadOnlyMode()
    {
        try
        {
            string settingsPath = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".arc-mcp", "settings.json");
            if (System.IO.File.Exists(settingsPath))
            {
                var json = System.IO.File.ReadAllText(settingsPath);
                var settings = Newtonsoft.Json.JsonConvert.DeserializeObject<
                    Newtonsoft.Json.Linq.JObject>(json);
                var readOnly = settings?["ReadOnlyMode"]?.ToObject<bool>() ?? false;
                _router!.ReadOnlyMode = readOnly;
                if (readOnly)
                    System.Diagnostics.Trace.WriteLine("[ARCMCP] Read-only mode is ON");
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine(
                $"[ARCMCP] Could not load read-only setting: {ex.Message}");
        }
    }

    private void LoadDisabledTools()
    {
        try
        {
            string settingsPath = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".arc-mcp", "settings.json");
            if (System.IO.File.Exists(settingsPath))
            {
                var json = System.IO.File.ReadAllText(settingsPath);
                var settings = Newtonsoft.Json.JsonConvert.DeserializeObject<
                    Newtonsoft.Json.Linq.JObject>(json);
                var disabled = settings?["DisabledTools"]?
                    .ToObject<string[]>() ?? Array.Empty<string>();
                _router!.SetDisabledTools(disabled);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine(
                $"[ARCMCP] Could not load disabled tools: {ex.Message}");
        }
    }

    private static void CleanupTempScripts()
    {
        var scriptsFolder = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".arc-mcp", "scripts");
        if (!System.IO.Directory.Exists(scriptsFolder)) return;
        foreach (var file in System.IO.Directory.GetFiles(scriptsFolder, "*.cs"))
        {
            try
            {
                using var reader = new System.IO.StreamReader(file);
                var firstLine = reader.ReadLine() ?? "";
                if (firstLine.TrimStart().StartsWith("// TEMP", StringComparison.OrdinalIgnoreCase))
                    System.IO.File.Delete(file);
            }
            catch { }
        }
    }

    private Assembly? LoadToolsAssembly()
    {
        try
        {
            var pluginDir = System.IO.Path.GetDirectoryName(
                Assembly.GetExecutingAssembly().Location)!;
            var toolsPath = System.IO.Path.Combine(pluginDir, "ARCMCP.Tools.dll");
#if REVIT2025_OR_GREATER
            // Keep Tools and every private dependency in the same Autodesk
            // add-in context as the entry assembly. Assembly.LoadFrom can put
            // the assembly in the Default context and defeat manifest isolation.
            var context = AssemblyLoadContext.GetLoadContext(Assembly.GetExecutingAssembly());
            if (context != null)
                return context.LoadFromAssemblyPath(System.IO.Path.GetFullPath(toolsPath));
#endif
            return Assembly.LoadFrom(toolsPath);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine(
                $"[ARCMCP] Could not load Tools assembly: {ex.Message}");
            return null;
        }
    }

    private static void RegisterDependencyResolver()
    {
#if REVIT2025_OR_GREATER
        var context = AssemblyLoadContext.GetLoadContext(Assembly.GetExecutingAssembly());
        if (context != null)
            context.Resolving += ResolveBundledDependency;
#else
        AppDomain.CurrentDomain.AssemblyResolve += ResolveBundledDependency;
#endif
    }

    private static void UnregisterDependencyResolver()
    {
#if REVIT2025_OR_GREATER
        var context = AssemblyLoadContext.GetLoadContext(Assembly.GetExecutingAssembly());
        if (context != null)
            context.Resolving -= ResolveBundledDependency;
#else
        AppDomain.CurrentDomain.AssemblyResolve -= ResolveBundledDependency;
#endif
    }

    /// <summary>
    /// Resolves Roslyn (Microsoft.CodeAnalysis*) and its System.Collections.Immutable /
    /// System.Reflection.Metadata 8.0 dependencies from the plugin's own folder. Revit's
    /// shared AssemblyLoadContext does not probe our folder for these, so without this a
    /// sibling add-in's older copy can win the bind (or the 8.0 deps go unfound), which
    /// breaks send_code_to_revit's Roslyn compiler on Revit 2025+.
    /// Scoped to the Roslyn dependency graph so it never hijacks Revit or other add-ins.
    /// </summary>
#if REVIT2025_OR_GREATER
    private static Assembly? ResolveBundledDependency(AssemblyLoadContext context, AssemblyName requestedName)
    {
        return ResolveBundledDependencyCore(requestedName, path =>
            context.LoadFromAssemblyPath(System.IO.Path.GetFullPath(path)));
    }
#else
    private static Assembly? ResolveBundledDependency(object? sender, ResolveEventArgs args)
    {
        return ResolveBundledDependencyCore(new AssemblyName(args.Name), Assembly.LoadFrom);
    }
#endif

    private static Assembly? ResolveBundledDependencyCore(
        AssemblyName requestedName, Func<string, Assembly> loadAssembly)
    {
        var requested = requestedName.Name;
        if (string.IsNullOrEmpty(requested))
            return null;

        bool wanted = requested.StartsWith("Microsoft.CodeAnalysis", StringComparison.Ordinal)
            || requested == "System.Collections.Immutable"
            || requested == "System.Reflection.Metadata";
        if (!wanted)
            return null;

        try
        {
            var dir = System.IO.Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            if (dir == null)
                return null;
            var candidate = System.IO.Path.Combine(dir, requested + ".dll");
            return System.IO.File.Exists(candidate) ? loadAssembly(candidate) : null;
        }
        catch
        {
            return null;
        }
    }
}
