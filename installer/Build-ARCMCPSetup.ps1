#Requires -Version 5.1
<#
  Builds the single-file ARC MCP Revit installer:
    artifacts\<setup name>-<version>.exe
  The setup name is the AssemblyName of src\ARCMCP.Setup\ARCMCP.Setup.csproj: change it there, nowhere else.
  1. publish the plugin + tools for Revit 2022..2027
  2. publish the self-contained MCP server (win-x64)
  3. zip everything as payload.zip and embed it into the setup exe
  Revit 2027 is compiled against the local Revit 2027 install (API 27.2 identity),
  so build on a machine that has Revit 2027. Nothing is installed by this script.
#>
[CmdletBinding()]
param(
    [int[]]$RevitVersion = @(2022, 2023, 2024, 2025, 2026, 2027)
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$src = Join-Path $repo 'src'
$artifacts = Join-Path $repo 'artifacts'
$payload = Join-Path $artifacts 'payload'
$payloadZip = Join-Path $artifacts 'payload.zip'

function Invoke-Dotnet([string[]]$Arguments) {
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($Arguments -join ' ') failed ($LASTEXITCODE)" }
}

if (Test-Path $payload) { Remove-Item $payload -Recurse -Force }
New-Item -ItemType Directory -Force -Path $payload | Out-Null

foreach ($v in $RevitVersion) {
    $out = Join-Path $payload "plugins\$v"
    Write-Host "== Revit $v" -ForegroundColor Cyan
    Invoke-Dotnet @('publish', (Join-Path $src 'ARCMCP.Plugin\ARCMCP.Plugin.csproj'), '-c', "Revit$v", '-o', $out, '--no-self-contained', '-nologo', '-v', 'q')
    Invoke-Dotnet @('publish', (Join-Path $src 'ARCMCP.Tools\ARCMCP.Tools.csproj'), '-c', "Revit$v", '-o', $out, '--no-self-contained', '-nologo', '-v', 'q')
    # Revit provides its own API assemblies; never ship them.
    Get-ChildItem $out -Include 'RevitAPI.dll', 'RevitAPIUI.dll', 'AdWindows.dll', 'UIFramework.dll' -Recurse | Remove-Item -Force
    foreach ($required in 'ARCMCP.Plugin.dll', 'ARCMCP.Tools.dll', 'ARCMCP.Core.dll') {
        if (-not (Test-Path (Join-Path $out $required))) { throw "Revit ${v}: $required missing after publish" }
    }
}

Write-Host '== MCP server' -ForegroundColor Cyan
$serverOut = Join-Path $payload 'server'
Invoke-Dotnet @('publish', (Join-Path $src 'ARCMCP.Server\ARCMCP.Server.csproj'), '-c', 'Revit2026', '-r', 'win-x64', '--self-contained', 'true', '-o', $serverOut, '-nologo', '-v', 'q')
if (-not (Test-Path (Join-Path $serverOut 'ARCMCP.Server.exe'))) { throw 'ARCMCP.Server.exe missing after publish' }

New-Item -ItemType Directory -Force -Path (Join-Path $payload 'manifests'), (Join-Path $payload 'docs'), (Join-Path $payload 'uninstall') | Out-Null
Copy-Item (Join-Path $src 'ARCMCP.Plugin\ARCMCP.addin') (Join-Path $payload 'manifests')
Copy-Item (Join-Path $src 'ARCMCP.Plugin\ARCMCP.R27.addin') (Join-Path $payload 'manifests')
Copy-Item (Join-Path $PSScriptRoot 'README.txt') (Join-Path $payload 'docs')
Copy-Item (Join-Path $src 'LICENSE-RevitCortex.txt') (Join-Path $payload 'docs')
Copy-Item (Join-Path $PSScriptRoot 'Dang-ky-lai-app-AI.cmd') (Join-Path $payload 'docs')
Copy-Item (Join-Path $PSScriptRoot 'Kiem-tra-ket-noi.cmd') (Join-Path $payload 'docs')
Copy-Item (Join-Path $PSScriptRoot 'Uninstall-ARCMCP.ps1') (Join-Path $payload 'uninstall')

Write-Host '== payload.zip' -ForegroundColor Cyan
if (Test-Path $payloadZip) { Remove-Item $payloadZip -Force }
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
# Do NOT use ZipFile.CreateFromDirectory here: under Windows PowerShell 5.1 it writes
# entry names with '\' (plugins\2022\...), which the installer cannot match.
# Build every entry name explicitly with '/'.
$payloadFull = (Resolve-Path $payload).Path.TrimEnd('\')
$zip = [IO.Compression.ZipFile]::Open($payloadZip, [IO.Compression.ZipArchiveMode]::Create)
try {
    Get-ChildItem $payloadFull -Recurse -File | ForEach-Object {
        $rel = $_.FullName.Substring($payloadFull.Length + 1).Replace('\', '/')
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $_.FullName, $rel, [IO.Compression.CompressionLevel]::Optimal)
    }
}
finally { $zip.Dispose() }

# Self-check: a broken payload must stop the build, never produce a setup file.
$zip = [IO.Compression.ZipFile]::OpenRead($payloadZip)
try {
    $names = @{}
    foreach ($e in $zip.Entries) { $names[$e.FullName] = $true }
    $bad = @($zip.Entries | Where-Object { $_.FullName.Contains('\') } | Select-Object -First 3 | ForEach-Object FullName)
    if ($bad.Count -gt 0) { throw "payload.zip has '\' in entry names: $($bad -join ', ')" }
    $required = @('server/ARCMCP.Server.exe', 'manifests/ARCMCP.addin', 'manifests/ARCMCP.R27.addin', 'uninstall/Uninstall-ARCMCP.ps1',
        'docs/Dang-ky-lai-app-AI.cmd', 'docs/Kiem-tra-ket-noi.cmd')
    foreach ($v in $RevitVersion) {
        $required += "plugins/$v/ARCMCP.Plugin.dll"
        $required += "plugins/$v/ARCMCP.Tools.dll"
        $required += "plugins/$v/ARCMCP.Core.dll"
    }
    $missing = @($required | Where-Object { -not $names.ContainsKey($_) })
    if ($missing.Count -gt 0) { throw "payload.zip is missing: $($missing -join ', ')" }
    Write-Host "payload.zip OK: $($zip.Entries.Count) entries, all required files present."
}
finally { $zip.Dispose() }

$setupProj = Join-Path $src 'ARCMCP.Setup\ARCMCP.Setup.csproj'
$setupName = @(([xml](Get-Content -LiteralPath $setupProj -Raw)).Project.PropertyGroup.AssemblyName | Where-Object { $_ })[0]
if (-not $setupName) { throw "No AssemblyName in $setupProj" }
Write-Host "== $setupName.exe" -ForegroundColor Cyan
$setupOut = Join-Path $artifacts 'setup-build'
if (Test-Path $setupOut) { Remove-Item $setupOut -Recurse -Force }
Invoke-Dotnet @('build', $setupProj, '-c', 'Revit2026', '-o', $setupOut, "-p:PayloadZip=$payloadZip", '-nologo', '-v', 'q')
$info = (Get-Item (Join-Path $setupOut "$setupName.exe")).VersionInfo
$version = '{0}.{1}.{2}' -f $info.FileMajorPart, $info.FileMinorPart, $info.FileBuildPart
$final = Join-Path $artifacts "$setupName-$version.exe"
Copy-Item (Join-Path $setupOut "$setupName.exe") $final -Force

# Smoke check of the final exe: /check only reads the embedded payload and writes a log.
$checkLog = Join-Path ([IO.Path]::GetTempPath()) "$setupName.log"
if (Test-Path $checkLog) { Remove-Item $checkLog -Force }
$p = Start-Process -FilePath $final -ArgumentList '/check' -Wait -PassThru
$checkText = if (Test-Path $checkLog) { Get-Content $checkLog -Raw } else { '' }
Write-Host $checkText
if ($p.ExitCode -ne 0 -or $checkText -match 'payload 0 files|MISSING') { throw "Setup /check failed (exit $($p.ExitCode))." }
$hash = (Get-FileHash $final -Algorithm SHA256).Hash
Write-Host ''
Write-Host "Installer: $final" -ForegroundColor Green
Write-Host ("Size: {0:N1} MB  SHA256: {1}" -f ((Get-Item $final).Length / 1MB), $hash)
