# Krevu: a run's trace, as a table, and its JSON (Phase 6 Step 2, docs/tracing.md).
#
#   powershell -ExecutionPolicy Bypass -File scripts\trace.ps1 <runId> [-Api http://127.0.0.1:5317] [-Out trace.json] [-Audit]
#
# Reads GET /api/runs/<runId>/trace from the running API, prints where the run's
# time, model calls, tokens, money and tool calls went (per agent and per step),
# and writes the JSON to -Out (default: krevu-trace-<runId>.json in the current
# folder). With -Audit it also writes the run's audit export
# (krevu-audit-<runId>.json). The trace holds names, sizes, counts, durations
# and costs only: no prompt, no model answer, no file contents, no secret.

param(
    [Parameter(Mandatory = $true, Position = 0)][string]$RunId,
    [string]$Api = '',
    [string]$Out = '',
    [switch]$Audit
)

$ErrorActionPreference = 'Stop'
if ($RunId -notmatch '^[A-Za-z0-9_\-]+$') { throw "Not a run ID: $RunId" }
if (-not $Api) {
    $port = if ($env:KREVU_API_PORT) { $env:KREVU_API_PORT } else { '5317' }
    $Api = "http://127.0.0.1:$port"
}
if (-not $Out) { $Out = Join-Path (Get-Location) "krevu-trace-$RunId.json" }

try {
    $raw = Invoke-WebRequest -UseBasicParsing -Uri "$Api/api/runs/$RunId/trace" -TimeoutSec 30
} catch {
    throw "Could not read the trace from $Api (is the API running, and is $RunId one of its runs?): $($_.Exception.Message)"
}
$utf8 = New-Object Text.UTF8Encoding($false)
[IO.File]::WriteAllText($Out, $raw.Content, $utf8)
$t = $raw.Content | ConvertFrom-Json

function Format-Money([double]$v) { return '$' + $v.ToString('0.0000', [Globalization.CultureInfo]::InvariantCulture) }
function Format-Secs([double]$ms) { return ($ms / 1000).ToString('0.0', [Globalization.CultureInfo]::InvariantCulture) + ' s' }

Write-Host ""
Write-Host "Run $($t.runId): $($t.phase), $(Format-Secs $t.durationMs)" -ForegroundColor Cyan
Write-Host ("Totals: {0} model calls, {1:N0} tokens, {2}, {3} tool calls ({4} refused)" -f $t.totals.modelCalls, $t.totals.tokens, (Format-Money $t.totals.cost), $t.totals.toolCalls, $t.totals.denied)
if ($null -ne $t.totals.inputTokens) {
    Write-Host ("Tokens: {0:N0} in ({1:N0} cached), {2:N0} out" -f $t.totals.inputTokens, $t.totals.cachedTokens, $t.totals.outputTokens)
}
if ($t.counters) {
    Write-Host ("Counters: heal {0}, security {1}, review {2}, changes {3}, Developer rounds {4} of {5}" -f $t.counters.heal, $t.counters.security, $t.counters.review, $t.counters.changes, $t.counters.developer, $t.counters.developerCap)
}

Write-Host ""
Write-Host "By agent"
$t.agents | ForEach-Object {
    [pscustomobject]@{
        Agent  = $_.agent
        Time   = Format-Secs $_.durationMs
        Calls  = $_.modelCalls
        Tokens = if ($null -ne $_.inputTokens) { '{0:N0} in ({1:N0} cached) / {2:N0} out' -f $_.inputTokens, $_.cachedTokens, $_.outputTokens } else { '{0:N0}' -f $_.tokens }
        Cost   = Format-Money $_.cost
        Tools  = $_.toolCalls
        Subs   = (($_.subagents | ForEach-Object { "$($_.subagent) ($($_.toolCalls) tools)" }) -join ', ')
    }
} | Format-Table -AutoSize | Out-String -Width 200 | Write-Host

Write-Host "By step"
$t.spans | ForEach-Object {
    [pscustomobject]@{
        Step    = $_.step
        Node    = $_.node
        Attempt = if ($_.attempts -gt 1) { "$($_.attempt) of $($_.attempts)" } else { "$($_.attempt)" }
        Agents  = ($_.agents -join ', ')
        Time    = Format-Secs $_.durationMs
        Calls   = $_.modelCalls
        Cost    = Format-Money $_.cost
        Tools   = (($_.tools | ForEach-Object { "$($_.tool) $($_.decision) x$($_.count)" }) -join '; ')
    }
} | Format-Table -AutoSize | Out-String -Width 220 | Write-Host

Write-Host "Trace written to $Out"
if ($Audit) {
    $auditOut = Join-Path (Split-Path -Parent $Out) "krevu-audit-$RunId.json"
    $a = Invoke-WebRequest -UseBasicParsing -Uri "$Api/api/runs/$RunId/audit" -TimeoutSec 30
    [IO.File]::WriteAllText($auditOut, $a.Content, $utf8)
    Write-Host "Audit export written to $auditOut"
}
