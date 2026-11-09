# ARC MCP uninstaller (Apps & features entry). Removes only ARC MCP:
#  1. the arc-mcp entry from this user's AI-client configs (backup kept),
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

foreach ($v in 2022..2027) {
    $dir = if ($v -ge 2027) { Join-Path $env:ProgramFiles "Autodesk\Revit\Addins\$v" } else { "$env:ProgramData\Autodesk\Revit\Addins\$v" }
    $manifest = Join-Path $dir 'ARCMCP.addin'
    $folder = Join-Path $dir 'ARCMCP'
    if (-not (Test-Path $manifest) -and -not (Test-Path $folder)) { continue }
    if ($running[$v]) { Write-Host "Revit $v is running: not removed. Close it and uninstall again."; continue }
    Remove-Item -LiteralPath $manifest -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $folder -Recurse -Force -ErrorAction SilentlyContinue
    Write-Host "Revit ${v}: removed."
}

Remove-Item -Path $key -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\ARC MCP' -Recurse -Force -ErrorAction SilentlyContinue
# The script lives in $root: delete the folder after this process exits.
Start-Process cmd.exe -WindowStyle Hidden -ArgumentList "/c timeout /t 3 >nul & rmdir /s /q `"$root`""
Write-Host 'ARC MCP uninstalled.'
