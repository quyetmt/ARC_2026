#Requires -Version 5.1
<#
  Builds another EDITION of the add-in from the same source as ARC MCP Revit.

  The repository holds ONE source tree (src\, installer\). An edition is defined by
  brands\<Edition>\brand.json (names, ids, port range) plus a few override files
  (brands\<Edition>\overrides\...). This script:
    1. copies the source into a work folder OUTSIDE the repository, renaming files
       and replacing names by the rules in brand.json,
    2. copies the edition's override files over it (e.g. its own ribbon icons),
    3. fails if any forbidden name is still present in the generated source,
    4. builds the plugins, the MCP server and the installer, runs the tests,
    5. fails if any forbidden name is found in the built files of the edition,
    6. copies <Setup>-<version>.exe to the repository's artifacts\ folder.

  So a fix made once in src\ reaches every edition: run installer\Build-AllEditions.ps1.
  Nothing is installed by this script.

  The work folder is outside the repository on purpose: built files then carry no
  repository path or source-control data (PathMap also hides the work folder).
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Edition,
    [string]$WorkRoot,
    [int[]]$RevitVersion = @(2022, 2023, 2024, 2025, 2026, 2027),
    [switch]$SkipTests,
    [switch]$GenerateOnly
)
$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent $PSScriptRoot
$brandDir = Join-Path $repo "brands\$Edition"
$defPath = Join-Path $brandDir 'brand.json'
if (-not (Test-Path $defPath)) { throw "Edition definition not found: $defPath" }
$def = [IO.File]::ReadAllText($defPath, [Text.Encoding]::UTF8) | ConvertFrom-Json
if (-not $WorkRoot) { $WorkRoot = Join-Path ([IO.Path]::GetTempPath()) 'mcp-editions' }
$out = Join-Path $WorkRoot $def.id

$textExtensions = @('.cs', '.xaml', '.csproj', '.props', '.targets', '.addin', '.json', '.ps1', '.txt', '.md',
    '.manifest', '.resx', '.config', '.xml', '.cmd', '.bat', '.sln')
# Tooling that only makes sense in the repository itself.
$notCopied = @('installer/New-Edition.ps1', 'installer/Build-AllEditions.ps1')

function Convert-EditionText([string]$text) {
    foreach ($r in $def.replace) { $text = $text.Replace([string]$r.from, [string]$r.to) }
    foreach ($r in $def.replaceRegex) { $text = [regex]::Replace($text, [string]$r.pattern, [string]$r.to) }
    return $text
}

function Find-Forbidden([string]$text) {
    $hits = @()
    foreach ($f in $def.forbidden) { if ($text.Contains([string]$f)) { $hits += [string]$f } }
    foreach ($p in $def.forbiddenRegex) { if ([regex]::IsMatch($text, [string]$p)) { $hits += "/$p/" } }
    return $hits
}

Write-Host "== Edition $($def.displayName) ($($def.id)) -> $out" -ForegroundColor Cyan

# ---------------------------------------------------------------- 1. generate the source
if (Test-Path $out) { Remove-Item -LiteralPath $out -Recurse -Force }
New-Item -ItemType Directory -Force -Path $out | Out-Null

$files = & git -C $repo -c core.quotepath=off ls-files -co --exclude-standard -- src installer docs/revitcortex NuGet.Config
if ($LASTEXITCODE -ne 0 -or -not $files) { throw 'Could not list the source files (git ls-files).' }

$copied = 0
foreach ($rel in $files) {
    if ($notCopied -contains $rel) { continue }
    $source = Join-Path $repo ($rel -replace '/', '\')
    if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { continue }
    $target = Join-Path $out ((Convert-EditionText $rel) -replace '/', '\')
    New-Item -ItemType Directory -Force -Path (Split-Path $target -Parent) | Out-Null

    if ($textExtensions -contains [IO.Path]::GetExtension($source).ToLowerInvariant()) {
        $bytes = [IO.File]::ReadAllBytes($source)
        $hasBom = $bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF
        $text = (New-Object Text.UTF8Encoding($false)).GetString($bytes, $(if ($hasBom) { 3 } else { 0 }), $bytes.Length - $(if ($hasBom) { 3 } else { 0 }))
        [IO.File]::WriteAllText($target, (Convert-EditionText $text), (New-Object Text.UTF8Encoding($hasBom)))
    }
    else {
        Copy-Item -LiteralPath $source -Destination $target -Force
    }
    $copied++
}

# ---------------------------------------------------------------- 2. edition overrides
$overrides = Join-Path $brandDir 'overrides'
$overridden = 0
if (Test-Path $overrides) {
    foreach ($f in Get-ChildItem $overrides -Recurse -File) {
        $rel = $f.FullName.Substring($overrides.Length + 1)
        $target = Join-Path $out $rel
        if (-not (Test-Path -LiteralPath $target)) { throw "Override has nothing to replace in the generated source: $rel" }
        Copy-Item -LiteralPath $f.FullName -Destination $target -Force
        $overridden++
    }
}

# Built files must not carry the work folder or any source-control data.
$props = Join-Path $out 'src\Directory.Build.props'
$propsText = [IO.File]::ReadAllText($props)
$extra = @"
  <!-- Edition build: no machine paths and no source-control data in the binaries. -->
  <PropertyGroup>
    <PathMap>`$(MSBuildThisFileDirectory)=$($def.id)/src/</PathMap>
    <EnableSourceLink>false</EnableSourceLink>
    <EnableSourceControlManagerQueries>false</EnableSourceControlManagerQueries>
    <IncludeSourceRevisionInInformationalVersion>false</IncludeSourceRevisionInInformationalVersion>
  </PropertyGroup>
</Project>
"@
[IO.File]::WriteAllText($props, $propsText.Replace('</Project>', $extra))
Write-Host "generated $copied files, $overridden override(s)"

# ---------------------------------------------------------------- 3. forbidden names in the source
$problems = @()
foreach ($f in Get-ChildItem $out -Recurse -File) {
    $rel = $f.FullName.Substring($out.Length + 1)
    foreach ($h in (Find-Forbidden $rel)) { $problems += "path  $rel  [$h]" }
    if ($textExtensions -notcontains $f.Extension.ToLowerInvariant()) { continue }
    $n = 0
    foreach ($line in [IO.File]::ReadAllLines($f.FullName)) {
        $n++
        foreach ($h in (Find-Forbidden $line)) { $problems += "$rel`:$n  [$h]  $($line.Trim().Substring(0, [Math]::Min(110, $line.Trim().Length)))" }
    }
}
if ($problems.Count -gt 0) {
    $problems | Select-Object -First 40 | ForEach-Object { Write-Host "  $_" -ForegroundColor Yellow }
    throw "$($problems.Count) forbidden name(s) left in the generated source of $($def.displayName). Add a rule to brands\$Edition\brand.json or an override file."
}
Write-Host 'source scan: no forbidden name' -ForegroundColor Green
if ($GenerateOnly) { Write-Host "Generated only: $out"; return }

# ---------------------------------------------------------------- 4. build + tests
$buildScript = Join-Path $out "installer\Build-$($def.id)Setup.ps1"
if (-not (Test-Path $buildScript)) { throw "Build script missing in the generated tree: $buildScript" }
& $buildScript -RevitVersion $RevitVersion
if (-not $?) { throw 'Edition build failed.' }

if (-not $SkipTests) {
    Write-Host '== tests' -ForegroundColor Cyan
    $tests = Join-Path $out "src\$($def.id).Tests\$($def.id).Tests.csproj"
    & dotnet test $tests -c Revit2026 -nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'Edition tests failed.' }
}

# ---------------------------------------------------------------- 5. forbidden names in the built files
Write-Host '== scan of the built files' -ForegroundColor Cyan
$latin1 = [Text.Encoding]::GetEncoding(28591)
$built = @()
$built += Get-ChildItem (Join-Path $out 'artifacts\payload') -Recurse -File |
    Where-Object { $_.Name -like "$($def.id)*" -or $_.DirectoryName -match '\\(manifests|docs|uninstall)$' }
$built += Get-ChildItem (Join-Path $out 'artifacts') -File -Filter '*.exe'
$built += Get-ChildItem (Join-Path $out 'artifacts') -File -Filter 'payload.zip'
$binaryProblems = @()
foreach ($f in $built) {
    $bytes = [IO.File]::ReadAllBytes($f.FullName)
    $ascii = $latin1.GetString($bytes)
    $wide = [Text.Encoding]::Unicode.GetString($bytes, 0, $bytes.Length - ($bytes.Length % 2))
    $wideOdd = if ($bytes.Length -gt 2) { [Text.Encoding]::Unicode.GetString($bytes, 1, ($bytes.Length - 1) - (($bytes.Length - 1) % 2)) } else { '' }
    foreach ($token in $def.forbidden) {
        $t = [string]$token
        if ($ascii.Contains($t) -or $wide.Contains($t) -or $wideOdd.Contains($t)) {
            $binaryProblems += "$($f.FullName.Substring($out.Length + 1))  [$t]"
        }
    }
}
if ($binaryProblems.Count -gt 0) {
    $binaryProblems | Select-Object -First 40 | ForEach-Object { Write-Host "  $_" -ForegroundColor Yellow }
    throw "$($binaryProblems.Count) forbidden name(s) found in the built files of $($def.displayName)."
}
Write-Host "built-file scan: $($built.Count) files, no forbidden name" -ForegroundColor Green

# ---------------------------------------------------------------- 6. deliver
# The edition's setup name is the AssemblyName of its generated Setup project (the source name, renamed by the rules).
$setupProj = Join-Path $out "src\$($def.id).Setup\$($def.id).Setup.csproj"
$setupName = @(([xml](Get-Content -LiteralPath $setupProj -Raw)).Project.PropertyGroup.AssemblyName | Where-Object { $_ })[0]
if (-not $setupName) { throw "No AssemblyName in $setupProj" }
$setup = Get-ChildItem (Join-Path $out 'artifacts') -File -Filter "$setupName-*.exe" | Sort-Object LastWriteTime | Select-Object -Last 1
if (-not $setup) { throw "Installer not found in $out\artifacts" }
$deliver = Join-Path $repo 'artifacts'
New-Item -ItemType Directory -Force -Path $deliver | Out-Null
$final = Join-Path $deliver $setup.Name
Copy-Item -LiteralPath $setup.FullName -Destination $final -Force
Write-Host ''
Write-Host "Installer ($($def.displayName)): $final" -ForegroundColor Green
Write-Host ("Size: {0:N1} MB  SHA256: {1}" -f ((Get-Item $final).Length / 1MB), (Get-FileHash $final -Algorithm SHA256).Hash)
