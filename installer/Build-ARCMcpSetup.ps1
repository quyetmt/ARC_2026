#Requires -Version 5.1
<#
  Builds the single-file ARC MCP installer:
    artifacts\ARC-MCP-Setup-<version>.exe
  1. publish the plugin + tools for Revit 2022..2027
  2. publish the self-contained MCP server (win-x64)
  3. zip everything as payload.zip and embed it into ARC-MCP-Setup.exe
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
    Invoke-Dotnet @('publish', (Join-Path $src 'ArcMcp.Plugin\ArcMcp.Plugin.csproj'), '-c', "Revit$v", '-o', $out, '--no-self-contained', '-nologo', '-v', 'q')
    Invoke-Dotnet @('publish', (Join-Path $src 'ArcMcp.Tools\ArcMcp.Tools.csproj'), '-c', "Revit$v", '-o', $out, '--no-self-contained', '-nologo', '-v', 'q')
    # Revit provides its own API assemblies; never ship them.
    Get-ChildItem $out -Include 'RevitAPI.dll', 'RevitAPIUI.dll', 'AdWindows.dll', 'UIFramework.dll' -Recurse | Remove-Item -Force
    foreach ($required in 'ArcMcp.Plugin.dll', 'ArcMcp.Tools.dll', 'ArcMcp.Core.dll') {
        if (-not (Test-Path (Join-Path $out $required))) { throw "Revit ${v}: $required missing after publish" }
    }
}

Write-Host '== MCP server' -ForegroundColor Cyan
$serverOut = Join-Path $payload 'server'
Invoke-Dotnet @('publish', (Join-Path $src 'ArcMcp.Server\ArcMcp.Server.csproj'), '-c', 'Revit2026', '-r', 'win-x64', '--self-contained', 'true', '-o', $serverOut, '-nologo', '-v', 'q')
if (-not (Test-Path (Join-Path $serverOut 'ArcMcp.Server.exe'))) { throw 'ArcMcp.Server.exe missing after publish' }

New-Item -ItemType Directory -Force -Path (Join-Path $payload 'manifests'), (Join-Path $payload 'docs'), (Join-Path $payload 'uninstall') | Out-Null
Copy-Item (Join-Path $src 'ArcMcp.Plugin\ArcMcp.addin') (Join-Path $payload 'manifests')
Copy-Item (Join-Path $src 'ArcMcp.Plugin\ArcMcp.R27.addin') (Join-Path $payload 'manifests')
Copy-Item (Join-Path $PSScriptRoot 'README.txt') (Join-Path $payload 'docs')
Copy-Item (Join-Path $src 'LICENSE-RevitCortex.txt') (Join-Path $payload 'docs')
Copy-Item (Join-Path $PSScriptRoot 'Uninstall-ArcMcp.ps1') (Join-Path $payload 'uninstall')

Write-Host '== payload.zip' -ForegroundColor Cyan
if (Test-Path $payloadZip) { Remove-Item $payloadZip -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($payload, $payloadZip, [IO.Compression.CompressionLevel]::Optimal, $false)

Write-Host '== ARC-MCP-Setup.exe' -ForegroundColor Cyan
$setupProj = Join-Path $src 'ArcMcp.Setup\ArcMcp.Setup.csproj'
$setupOut = Join-Path $artifacts 'setup-build'
Invoke-Dotnet @('build', $setupProj, '-c', 'Revit2026', '-o', $setupOut, "-p:PayloadZip=$payloadZip", '-nologo', '-v', 'q')
$version = (Get-Item (Join-Path $setupOut 'ARC-MCP-Setup.exe')).VersionInfo.ProductVersion
$final = Join-Path $artifacts "ARC-MCP-Setup-$version.exe"
Copy-Item (Join-Path $setupOut 'ARC-MCP-Setup.exe') $final -Force
$hash = (Get-FileHash $final -Algorithm SHA256).Hash
Write-Host ''
Write-Host "Installer: $final" -ForegroundColor Green
Write-Host ("Size: {0:N1} MB  SHA256: {1}" -f ((Get-Item $final).Length / 1MB), $hash)
