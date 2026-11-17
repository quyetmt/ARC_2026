ARC MCP - Revit 2022-2027 <-> AI (Claude, ChatGPT, Grok, ...)
==============================================================

Install
  Run ARC-MCP-Setup-<version>.exe, tick the Revit versions, click "Cai dat".
  Windows asks for Administrator permission (files go to ProgramData /
  Program Files). A Revit version that is running is skipped, never closed.
  Silent install (mass deployment):   ARC-MCP-Setup-<version>.exe /silent
  Only some versions:                 ARC-MCP-Setup-<version>.exe /silent /versions:2024,2025
  Uninstall:                          ARC-MCP-Setup-<version>.exe /uninstall /silent
                                      (or Windows Settings > Apps > "ARC MCP")
  Log: %TEMP%\ARC-MCP-Setup.log

Where files go
  Revit 2022-2026  C:\ProgramData\Autodesk\Revit\Addins\<year>\ARCMCP.addin + ARCMCP\
  Revit 2027       C:\Program Files\Autodesk\Revit\Addins\2027\ARCMCP.addin + ARCMCP\
                   (isolated add-in context "ARCMCP_Isolated")
  MCP server       C:\Program Files\ARC\ARC MCP\Server\<version>\ARCMCP.Server.exe

AI apps (configured automatically for the user who installs, and for every
other Windows user the first time they start Revit). Only the "arc-mcp" entry
is added; other MCP servers are left untouched; each file is backed up first
(*.bak-arcmcp-<time>):
  Claude Desktop   %APPDATA%\Claude\claude_desktop_config.json
  Claude Code      claude mcp add --scope user arc-mcp
  ChatGPT (Codex)  %USERPROFILE%\.codex\config.toml
  Grok Build       %USERPROFILE%\.grok\config.toml
  Cursor / VS Code / Windsurf / Gemini CLI when present
  Restart the AI app after installing.
  Re-run by hand:  "C:\Program Files\ARC\ARC MCP\Server\<version>\ARCMCP.Server.exe" register

  ChatGPT web and Grok web only accept MCP servers on a public HTTPS URL;
  ARC MCP does not expose Revit to the internet.

Using it
  Every Revit file gets its own server port (first free port in 8100-8199)
  automatically when it opens. Revit ribbon: Add-Ins > ARC MCP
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
