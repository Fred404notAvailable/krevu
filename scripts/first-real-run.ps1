# Krevu: the first run against the real model, guarded (Phase 6 Step 4).
#
#   1. Start Krevu with the real model, in another window:
#        $env:KREVU_MODEL = 'deepseek'
#        powershell -ExecutionPolicy Bypass -File scripts\dev.ps1
#      and store your DeepSeek key in Krevu's Settings (it goes to Windows
#      Credential Manager; never into a file).
#   2. Then, in this window:
#        powershell -ExecutionPolicy Bypass -File scripts\first-real-run.ps1 -Confirm
#
# It spends real money, so without -Confirm it only prints what it would do.
# With -Confirm it:
#   - checks that the API is up, runs the real model, and has a DeepSeek key
#     stored (the key itself never leaves the API: this script never reads it,
#     so it can never print it);
#   - makes the one-token "Test key" call; on 401, 402 or 429 it stops and asks
#     you to check the key and the account balance in the DeepSeek console;
#   - runs ONE small task (the to-do API, eval\tasks\todo-api) in a new folder
#     under %USERPROFILE%\krevu-first-run, with a cost cap of $0.25;
#   - opens the web app at that run and leaves both gates for you to answer;
#   - waits for the run to end, then prints its tokens, cost and heal attempts
#     and writes its trace (krevu-trace-<runId>.json) next to the project.
# Ctrl+C stops the waiting only; the run goes on in the app.
# It never runs under scripts\test-all.ps1.

param(
    [switch]$Confirm,
    [string]$Api = 'http://127.0.0.1:5317',
    [string]$Web = 'http://127.0.0.1:5173',
    [string]$Folder = ''
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$cap = 0.25
$seed = Join-Path $root 'eval\tasks\todo-api\seed'
$task = Get-Content -Raw -Encoding utf8 (Join-Path $root 'eval\tasks\todo-api\task.json') | ConvertFrom-Json
if (-not $Folder) {
    $Folder = Join-Path $env:USERPROFILE ('krevu-first-run\todo-api-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
}
function Format-Money([double]$v) { return '$' + $v.ToString('0.0000', [Globalization.CultureInfo]::InvariantCulture) }

Write-Host 'Krevu: the first run against the real model.'
Write-Host "  API:        $Api (it must run with KREVU_MODEL=deepseek and have a DeepSeek key stored)"
Write-Host "  Task:       $($task.id): $($task.title)"
Write-Host "  Project:    $Folder (a new folder, from eval\tasks\todo-api\seed)"
Write-Host ('  Cost cap:   ' + (Format-Money $cap) + ' for this run; the worst case is ' + (Format-Money $cap) + '.')
Write-Host '  The gates:  left for you to answer in the web app.'

if ($env:KREVU_TEST_ALL -eq '1') {
    Write-Host 'first-real-run.ps1 never runs under test-all: it would spend real money. Nothing was run.' -ForegroundColor Yellow
    exit 2
}
if (-not $Confirm) {
    Write-Host 'This spends real money. Run again with -Confirm to start. Nothing was run.' -ForegroundColor Yellow
    exit 2
}

function Invoke-Api([string]$Method, [string]$Path, $Body = $null) {
    $p = @{ Method = $Method; Uri = "$Api$Path"; TimeoutSec = 60; ContentType = 'application/json' }
    if ($null -ne $Body) { $p.Body = ($Body | ConvertTo-Json -Depth 10 -Compress) }
    return Invoke-RestMethod @p
}
function Stop-Here([string]$Why, [int]$Code = 3) {
    Write-Host $Why -ForegroundColor Red
    exit $Code
}

# 1. The API is up, and a DeepSeek key is stored (only its provider and date are read, never the key).
try { $health = Invoke-Api 'GET' '/health' } catch { Stop-Here "Krevu's API is not answering at $Api. Start it with scripts\dev.ps1 (and `$env:KREVU_MODEL = 'deepseek'), then try again." }
if ($health.worker -ne 'running') { Stop-Here "The API is up but its worker is $($health.worker). Wait a moment and try again." }
$settings = Invoke-Api 'GET' '/api/settings'
$keys = @($settings.modelKeys | Where-Object { $_.provider -match '^deepseek$' })
if ($keys.Count -eq 0) { Stop-Here 'No DeepSeek key is stored in Krevu. Add it in Settings, then try again.' }
Write-Host "A DeepSeek key is stored (added $($keys[0].addedAt)); this script never sees it."

# 2. The one-token "Test key" call, made by the API with the stored key.
$test = Invoke-Api 'POST' '/api/secrets/model-key/test'
if ($test.ok -and -not $test.called) {
    Stop-Here "The API runs the scripted model, so nothing real would happen. Start it with `$env:KREVU_MODEL = 'deepseek' and try again."
}
if (-not $test.ok) {
    $status = if ($test.message -match '\((\d{3})\)') { [int]$Matches[1] } else { 0 }
    if ($status -in 401, 402, 403, 429) {
        Stop-Here ("DeepSeek refused the test call (HTTP $status). Check the key and the account balance in the DeepSeek console " +
                   '(https://platform.deepseek.com). Nothing was run.')
    }
    Stop-Here "The test call did not work: $($test.message) Nothing was run."
}
Write-Host 'The test call worked.' -ForegroundColor Green

# 3. One small task, with a cost cap of $0.25 for this run only.
New-Item -ItemType Directory -Force -Path $Folder | Out-Null
Copy-Item -Recurse -Force (Join-Path $seed '*') $Folder
$project = Invoke-Api 'POST' '/api/projects' @{ folder = $Folder }
$before = [double]$settings.costCap
Invoke-Api 'PATCH' '/api/settings' @{ costCap = $cap } | Out-Null
try {
    $chat = Invoke-Api 'POST' '/api/chats' @{ projectId = $project.id; prompt = $task.prompt }
    $start = Invoke-Api 'POST' '/api/runs' @{ chatId = $chat.id; prompt = $task.prompt }
} finally {
    # The run keeps the cap it started with; the next runs get your own setting back.
    Invoke-Api 'PATCH' '/api/settings' @{ costCap = $before } | Out-Null
}
if (-not $start.ok) { Stop-Here "The run did not start: $($start.reason)." }
$runId = $start.runId
Write-Host "Run $runId started with a cap of $(Format-Money $cap)."

# 4. The web app at that run; the gates are yours.
Start-Process "$Web/?chat=$($chat.id)"
Write-Host "Opened $Web at the run. Answer the plan gate and the review gate there; this window waits for the run to end."

# 5. Wait for the end, then the numbers and the trace.
$ends = @('run.finished', 'run.stopped')
$told = $false
while ($true) {
    Start-Sleep -Seconds 3
    $events = @((Invoke-Api 'GET' "/api/runs/$runId/events").events | ForEach-Object { $_.event })
    if ($events.Count -eq 0) { continue }
    $last = $events[-1]
    if ($ends -contains $last.type) { break }
    if ($last.type -eq 'run.failed' -and $last.payload.reason -ne 'interrupted') { break }
    if (-not $told -and $last.type -in 'heal.exhausted', 'rounds.exhausted') {
        Write-Host 'The run handed back to you: retry with a hint or stop it in the web app.' -ForegroundColor Yellow
        $told = $true
    }
}
$cost = @($events | Where-Object { $_.type -eq 'cost.updated' })
$tokens = if ($cost.Count) { $cost[-1].payload.tokens } else { 0 }
$spent = if ($cost.Count) { [double]$cost[-1].payload.cost } else { 0 }
$heals = @($events | Where-Object { $_.type -eq 'heal.attempt' }).Count
$tracePath = Join-Path (Split-Path -Parent $Folder) "krevu-trace-$runId.json"
$traceJson = (Invoke-WebRequest -UseBasicParsing -Uri "$Api/api/runs/$runId/trace" -TimeoutSec 60).Content
[IO.File]::WriteAllText($tracePath, $traceJson, (New-Object Text.UTF8Encoding($false)))

Write-Host ''
Write-Host "Run $runId ended: $($last.type)."
Write-Host ('  Tokens:         {0:N0}' -f $tokens)
Write-Host ('  Cost:           ' + (Format-Money $spent) + ' (cap ' + (Format-Money $cap) + ')')
Write-Host "  Heal attempts:  $heals"
Write-Host "  Trace:          $tracePath (also: scripts\trace.ps1 $runId)"
