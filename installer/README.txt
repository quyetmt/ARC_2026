ARC MCP Revit - Revit 2022-2027 <-> AI (Claude, ChatGPT, Grok, ...)
==============================================================

Install
  Run arc-mcp-revit-setup-<version>.exe, tick the Revit versions, click "Cai dat".
  Windows asks for Administrator permission (files go to ProgramData /
  Program Files). A Revit version that is running is skipped, never closed.
  Silent install (mass deployment):   arc-mcp-revit-setup-<version>.exe /silent
  Only some versions:                 arc-mcp-revit-setup-<version>.exe /silent /versions:2024,2025
  Uninstall:                          arc-mcp-revit-setup-<version>.exe /uninstall /silent
                                      (or Windows Settings > Apps > "ARC MCP Revit")
  Log: %TEMP%\arc-mcp-revit-setup.log (written by the setup window too, from 1.0.12)

Where files go
  Revit 2022-2026  C:\ProgramData\Autodesk\Revit\Addins\<year>\ARCMCP.addin + ARCMCP\
  Revit 2027       C:\Program Files\Autodesk\Revit\Addins\2027\ARCMCP.addin + ARCMCP\
                   (isolated add-in context "ARCMCP_Isolated")
  MCP server       C:\Program Files\ARC\ARC MCP\Server\<version>\ARCMCP.Server.exe

AI apps (configured automatically for the user who installs, and at Revit
start for every other Windows user and for an AI app installed later). Only
the "arc-mcp-revit" entry is added; other MCP servers are left untouched; each
file is backed up first (*.bak-arcmcp-<time>, the 10 newest are kept).
Up to 1.0.6 the entry was called "arc-mcp": it is replaced by "arc-mcp-revit"
in the same step, but only when it starts ARCMCP.Server.exe. The tools are
then called mcp__arc-mcp-revit__...; a permission rule or a prompt that names
the old tools needs the new name. A launcher of your own in front of the
server (command = the launcher, the server path among its arguments, as used
to hide the console window in Cursor) is kept in the JSON configs; only the
server path is updated.
  Claude Desktop   claude_desktop_config.json in the app's data folder, which is
                   one of (every one that exists is written):
                     %APPDATA%\Claude
                     %LOCALAPPDATA%\Claude-Data  or a folder inside it
                     %LOCALAPPDATA%\Packages\Claude_...\LocalCache\Roaming\Claude
                   Quit Claude Desktop first (tray icon > Quit): while it runs
                   it writes its old settings back. The setup asks for it.
  Claude Code      %USERPROFILE%\.claude.json (user scope), through the claude
                   CLI when it is installed, else written directly. Also read
                   by the Code tab of the Claude desktop app.
  ChatGPT (Codex)  %USERPROFILE%\.codex\config.toml
  Grok Build       %USERPROFILE%\.grok\config.toml
  Cursor / VS Code / Windsurf / Gemini CLI when present
  An AI app must have been started once (it then has its settings folder).
  Restart the AI app after installing.

  In C:\Program Files\ARC\ARC MCP:
    Dang-ky-lai-app-AI.cmd   register again for this Windows user (waits until
                             Claude Desktop is closed), then shows the status
    Kiem-tra-ket-noi.cmd     read-only report: which AI apps point to the server,
                             add-in per Revit version, Revit files served
  By hand:  "C:\Program Files\ARC\ARC MCP\Server\<version>\ARCMCP.Server.exe" register --wait
            "C:\Program Files\ARC\ARC MCP\Server\<version>\ARCMCP.Server.exe" status
  Log of every registration: %USERPROFILE%\.arc-mcp\client-registration.log

  ChatGPT web and Grok web only accept MCP servers on a public HTTPS URL;
  ARC MCP Revit does not expose Revit to the internet.

Using it
  Every Revit file gets its own server port (first free port in 8100-8199)
  automatically when it opens. Revit ribbon: Add-Ins > ARC MCP Revit
    MCP Switch  start/stop the server of the active file
    Settings    port range, auto start, family files, tools
  An AI session works on ONE file: the file that was active in Revit when the
  session sent its first command (or the one picked with select_revit_document).
  It stays on that file when you click another Revit window or open another
  file; if that file is closed the AI gets an error instead of being moved to
  another file. Ask it to run list_revit_documents / select_revit_document to
  see or change the file (select "auto" = bind to the file active right now).
  send_code_to_revit runs without any dialog; every run is logged in
  %USERPROFILE%\.arc-mcp\audit.jsonl and the script saved in .arc-mcp\scripts.

  Failures raised when a script's transaction commits (send_code_to_revit):
  by default warnings are deleted and an error rolls the transaction back,
  silently. A script can decide per failure with the global "failureHandling":
    failureHandling.ResolveErrors = true;      resolve, never deletes elements
    failureHandling.AllowDeleteElements = true; also allow the delete resolution
    failureHandling.Handler = (accessor, failure) => FailureAction.Resolve;
        (Resolve, Rollback, Delete, Keep, Handled, Default)
    failureHandling.Attach(tx);                for a transaction the script opens
  transactionMode: auto | manual (the script commits its own transactions) |
  group | readonly. An unknown value is refused.

Based on RevitCortex (MIT, Luigi Dattilo), see LICENSE-RevitCortex.txt.
