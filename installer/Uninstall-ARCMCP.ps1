# ARC MCP Revit uninstaller (Apps & features entry). Removes only ARC MCP Revit:
#  1. the arc-mcp-revit entry (and an old arc-mcp one) from this user's AI-client configs (backup kept),
#  2. the add-in of Revit 2022-2027 (skips a Revit version that is running),
#  3. the MCP server and the registry entries.
# Never stops Revit.
param([switch]$Elevated)
$ErrorActionPreference = 'Continue'
$root = Join-Path $env:ProgramFiles 'ARC\ARC MCP'
$key = 'HKLM:\SOFTWARE\ARC\ARC MCP'

function Test-Admin {
    $p = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    return $p.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

if (-not $Elevated) {
    $server = (Get-ItemProperty -Path $key -ErrorAction SilentlyContinue).ServerPath
    if ($server -and (Test-Path -LiteralPath $server)) { & $server unregister }
    if (-not (Test-Admin)) {
        Start-Process powershell.exe -Verb RunAs -Wait -ArgumentList @(
            '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"", '-Elevated')
        return
    }
}

$running = @{}
Get-Process -Name Revit -ErrorAction SilentlyContinue | ForEach-Object {
    if ($_.Path -match 'Revit (20\d\d)') { $running[[int]$Matches[1]] = $true }
}

# Removes a folder whole or not at all: Windows refuses to rename a folder while a
# file inside it is open (running server, DLL loaded by Revit), so it is renamed
# first; if that fails the folder is in use and stays untouched.
function Remove-Whole([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return $true }
    $trashName = (Split-Path $Path -Leaf) + '.delete-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
    try { Rename-Item -LiteralPath $Path -NewName $trashName -ErrorAction Stop }
    catch { return $false }
    Remove-Item -LiteralPath (Join-Path (Split-Path $Path -Parent) $trashName) -Recurse -Force -ErrorAction SilentlyContinue
    return $true
}

foreach ($v in 2022..2027) {
    $dir = if ($v -ge 2027) { Join-Path $env:ProgramFiles "Autodesk\Revit\Addins\$v" } else { "$env:ProgramData\Autodesk\Revit\Addins\$v" }
    $manifest = Join-Path $dir 'ARCMCP.addin'
    $folder = Join-Path $dir 'ARCMCP'
    if (-not (Test-Path $manifest) -and -not (Test-Path $folder)) { continue }
    if ($running[$v]) { Write-Host "Revit $v is running: not removed. Close it and uninstall again."; continue }
    if (-not (Remove-Whole $folder)) { Write-Host "Revit ${v}: ARCMCP folder in use, not removed. Close Revit $v and uninstall again."; continue }
    Remove-Item -LiteralPath $manifest -Force -ErrorAction SilentlyContinue
    Write-Host "Revit ${v}: removed."
}

$serverOk = $true
$serverRoot = Join-Path $root 'Server'
if (Test-Path -LiteralPath $serverRoot) {
    foreach ($d in Get-ChildItem -LiteralPath $serverRoot -Directory) {
        if (-not (Remove-Whole $d.FullName)) {
            Write-Host "MCP server in use by an AI app, kept: $($d.FullName)"
            $serverOk = $false
        }
    }
}

if (-not $serverOk) {
    # Keep the Apps & features entry so the uninstall can be run again.
    Write-Host 'Close the AI apps (Claude, ChatGPT/Codex, Grok, Cursor...) and run the uninstall again to finish.'
    return
}

Remove-Item -Path $key -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\ARC MCP' -Recurse -Force -ErrorAction SilentlyContinue
# Only README/LICENSE and this script are left in $root: delete it after this process exits.
Start-Process cmd.exe -WindowStyle Hidden -ArgumentList "/c timeout /t 3 >nul & rmdir /s /q `"$root`""
Write-Host 'ARC MCP Revit uninstalled.'
