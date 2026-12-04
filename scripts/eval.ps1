# Krevu: the evaluation batch (Phase 6, docs/eval-plan.md).
#
#   powershell -ExecutionPolicy Bypass -File scripts\eval.ps1                 # scripted (the default)
#   powershell -ExecutionPolicy Bypass -File scripts\eval.ps1 -Tasks todo-api,impossible
#   powershell -ExecutionPolicy Bypass -File scripts\eval.ps1 -Live -Confirm [-TotalCap 2.00]
#
# Runs the ten tasks in eval\tasks through the real API and the real worker, one
# API per task, each with its own evaluation data folder (<data>\eval\...) and a
# temporary project. Results: eval\results\<date>-<mode>\<task>.json and
# summary.json.
#
# Scripted mode answers every model call from the task's scripted.json. It proves
# the harness, the checks and the recording, and needs no key: the key is removed
# from this process. It needs Docker Desktop (the sandbox runs the tests).
#
# -Live uses the real model and spends real money. Without -Confirm it prints the
# worst case and exits. With -Confirm it reads the key from KREVU_DEEPSEEK_API_KEY
# in this shell (never from a file), prints only its last 4 characters, enforces
# each task's cap and the total cap (default $2.00), and records the tasks it
# could not afford as skipped. It refuses to run under scripts\test-all.ps1.

param(
    [switch]$Live,
    [switch]$Confirm,
    [double]$TotalCap = 2.00,
    [string]$Tasks = '',
    [string]$Out = '',
    [switch]$NoBuild
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$python = Join-Path $root 'worker\.venv\Scripts\python.exe'
if (-not (Test-Path $python)) { throw 'The worker venv is missing: python -m venv worker\.venv, then install worker\requirements-dev.txt' }

if ($Live -and $env:KREVU_TEST_ALL -eq '1') {
    Write-Host 'eval.ps1 -Live never runs under test-all: it would spend real money. Nothing was run.' -ForegroundColor Yellow
    exit 2
}
if (-not $Live) {
    # Scripted: no test may reach the real model, whatever this machine's environment holds.
    Remove-Item Env:\KREVU_DEEPSEEK_API_KEY -ErrorAction SilentlyContinue
}

$argsList = @('-m', 'krevu_eval', 'run', '--total-cap', [string]$TotalCap)
if ($Live) { $argsList += '--live' }
if ($Confirm) { $argsList += '--confirm' }
if ($Tasks) { $argsList += @('--tasks', $Tasks) }
if ($Out) { $argsList += @('--out', $Out) }

# The preamble (and the refusal without -Confirm) comes before any build.
$env:PYTHONPATH = (Join-Path $root 'eval') + ';' + (Join-Path $root 'worker')
if ($Live -and -not $Confirm) {
    & $python @argsList
    exit $LASTEXITCODE
}

if (-not $NoBuild) {
    Write-Host 'Building the API...'
    & dotnet build (Join-Path $root 'api\Krevu.Api') -nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "The API did not build (exit code $LASTEXITCODE)." }
}

& $python @argsList
exit $LASTEXITCODE
