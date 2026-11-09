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
  Revit 2022-2026  C:\ProgramData\Autodesk\Revit\Addins\<year>\ArcMcp.addin + ArcMcp\
  Revit 2027       C:\Program Files\Autodesk\Revit\Addins\2027\ArcMcp.addin + ArcMcp\
                   (isolated add-in context "ARCMCP_Isolated")
  MCP server       C:\Program Files\ARC\ARC MCP\Server\<version>\ArcMcp.Server.exe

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
  Re-run by hand:  "C:\Program Files\ARC\ARC MCP\Server\<version>\ArcMcp.Server.exe" register

  ChatGPT web and Grok web only accept MCP servers on a public HTTPS URL;
  ARC MCP does not expose Revit to the internet.

Using it
  Every Revit file gets its own server port (first free port in 8100-8199)
  automatically when it opens. Revit ribbon: Add-Ins > ARC MCP
    MCP Switch  start/stop the server of the active file
    Settings    port range, auto start, family files, tools
  The AI works on the file that is active in Revit. Ask it to run
  list_revit_documents / select_revit_document to work on another open file.
  send_code_to_revit runs without any dialog; every run is logged in
  %USERPROFILE%\.arc-mcp\audit.jsonl and the script saved in .arc-mcp\scripts.

Based on RevitCortex (MIT, Luigi Dattilo), see LICENSE-RevitCortex.txt.
