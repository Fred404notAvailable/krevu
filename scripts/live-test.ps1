# Krevu: the optional live tests against the real model (Phase 3 Step 8, Phase 4 Step 9).
#
#   $env:KREVU_DEEPSEEK_API_KEY = '<your key>'   # only in this shell; never in a file
#   powershell -ExecutionPolicy Bypass -File scripts\live-test.ps1 -Confirm
#
# It spends real money, so it refuses to run without -Confirm. With -Confirm it first
# prints the key's last 4 characters (never more) and the worst case it can cost, then
# runs:
# 1. tests/test_live.py: three fixed prompts (a to-do API, a landing page, a
#    command-line tool) through the real Prompt Optimizer and Architect, up to
#    Gate 1; each plan must validate. Prints tokens and cost per run.
# 2. tests/test_live_e2e.py: one whole run per stack (Node, Python, .NET)
#    through the real API, the worker's graph and the Docker sandbox: Developer,
#    QA, Security (the real scanners), Review and DevOps, both gates approved, in
#    a git repository made for the test; each run must end with one commit on
#    krevu/run-<id> and main unchanged (Phase 5). Prints tokens, cost, heal
#    attempts, the diff size, the security findings, the review verdict, the
#    loop counters and the commit per run. Needs Docker Desktop and git as well;
#    takes several minutes.
#
# -DryRun prints the same preamble and stops: nothing is run, nothing is called.
# Never part of scripts\test-all.ps1.

param(
    [switch]$Confirm,
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$venv = Join-Path $root 'worker\.venv\Scripts\python.exe'

# The worst case: every run stops at its cost cap. test_live.py caps each of its 3 runs at
# $1.00; test_live_e2e.py's 3 runs use the API's default cap of $2.00 each.
$worstCase = 3 * 1.00 + 3 * 2.00

if (-not $Confirm -and -not $DryRun) {
    Write-Host 'The live tests call the real model and cost money. Nothing was run.' -ForegroundColor Yellow
    Write-Host 'Run again with -Confirm to go ahead (-DryRun shows what it would spend).'
    exit 2
}

$key = $env:KREVU_DEEPSEEK_API_KEY
if (-not $key) {
    Write-Host 'KREVU_DEEPSEEK_API_KEY is not set: the live tests would skip. Nothing was run.' -ForegroundColor Yellow
    exit 0
}
$last4 = if ($key.Length -ge 4) { $key.Substring($key.Length - 4) } else { '????' }
Write-Host ("Key: ...{0} (the last 4 characters only)" -f $last4)
Write-Host ("Worst case: `${0:N2} (3 planning runs capped at `$1.00, 3 whole runs at the default cap of `$2.00)" -f $worstCase)

if ($DryRun) {
    Write-Host 'Dry run: nothing was run.'
    exit 0
}

Push-Location (Join-Path $root 'worker')
try {
    & $venv -m pytest tests/test_live.py tests/test_live_e2e.py -m live -v -rs
    exit $LASTEXITCODE
} finally {
    Pop-Location
}
