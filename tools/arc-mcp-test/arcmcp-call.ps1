param(
    [string]$Tool = '',
    [string]$ArgsJson = '{}',
    [string]$Filter = '',
    [int]$MaxChars = 8000,
    [switch]$Schema
)
# Minimal MCP stdio client for ARC MCP: initialize -> tools/list or tools/call.
$exe = 'C:\Program Files\ARC\ARC MCP\Server\1.0.1\ARCMCP.Server.exe'
$psi = New-Object System.Diagnostics.ProcessStartInfo $exe
$psi.UseShellExecute = $false
$psi.RedirectStandardInput = $true
$psi.RedirectStandardOutput = $true
$psi.RedirectStandardError = $true
$psi.CreateNoWindow = $true
$psi.StandardOutputEncoding = [Text.Encoding]::UTF8
$p = [Diagnostics.Process]::Start($psi)
$errTask = $p.StandardError.ReadToEndAsync()
$utf8 = New-Object System.Text.UTF8Encoding($false)
$stdin = New-Object System.IO.StreamWriter($p.StandardInput.BaseStream, $utf8)
$stdin.AutoFlush = $true
$script:pending = $null

function Send([string]$json) { $stdin.Write($json + "`n") }
function Recv([int]$id, [int]$timeoutSec = 90) {
    $deadline = (Get-Date).AddSeconds($timeoutSec)
    while ((Get-Date) -lt $deadline) {
        if ($null -eq $script:pending) { $script:pending = $p.StandardOutput.ReadLineAsync() }
        $ms = [int][Math]::Max(1, ($deadline - (Get-Date)).TotalMilliseconds)
        if (-not $script:pending.Wait($ms)) { return $null }
        $line = $script:pending.Result; $script:pending = $null
        if ($null -eq $line) { return $null }
        try { $m = $line | ConvertFrom-Json } catch { continue }
        if ($m.id -eq $id) { return $m }
    }
    return $null
}

try {
    Send '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"arc-support-test","version":"1.0"}}}'
    $init = Recv 1 30
    if ($null -eq $init) { "initialize: NO RESPONSE"; return }
    "server: $($init.result.serverInfo.name) $($init.result.serverInfo.version)"
    Send '{"jsonrpc":"2.0","method":"notifications/initialized"}'

    if ($Tool -eq '') {
        Send '{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}'
        $list = Recv 2 60
        $tools = @($list.result.tools)
        "tool count: $($tools.Count)"
        if ($Schema) {
            $tools | Where-Object { $_.name -match $Filter } | ForEach-Object { "##### $($_.name)"; $_.description; ($_.inputSchema | ConvertTo-Json -Depth 12) }
        } else {
            $tools | Where-Object { $Filter -eq '' -or $_.name -match $Filter } | ForEach-Object { "- $($_.name): $(($_.description -replace '\s+',' ').Substring(0, [Math]::Min(110, ($_.description -replace '\s+',' ').Length)))" }
        }
    } else {
        $call = '{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"' + $Tool + '","arguments":' + $ArgsJson + '}}'
        Send $call
        $res = Recv 3 120
        if ($null -eq $res) { "tools/call: NO RESPONSE (timeout)"; return }
        if ($res.error) { "ERROR: $($res.error.message)"; return }
        "isError: $($res.result.isError)"
        $text = (@($res.result.content) | Where-Object { $_.type -eq 'text' } | ForEach-Object { $_.text }) -join "`n"
        if ($text.Length -gt $MaxChars) { $text.Substring(0, $MaxChars) + "`n... (truncated, total $($text.Length) chars)" } else { $text }
    }
}
finally {
    try { $stdin.Close() } catch {}
    if (-not $p.WaitForExit(5000)) { try { $p.Kill() } catch {} }
    $err = $errTask.Result
    if ($err) { "--- stderr (tail) ---"; ($err -split "`n" | Select-Object -Last 8) -join "`n" }
}
