# Krevu: compare two evaluation batches (Phase 6, docs/eval-plan.md).
#
#   powershell -ExecutionPolicy Bypass -File scripts\eval-compare.ps1 eval\results\2026-12-04-scripted eval\results\2026-12-11-live
#
# Each argument is a batch folder (or its summary.json). Lists the tasks that got
# better, worse, more expensive or cheaper (by more than 10%), and the tasks that
# are in only one of the two batches. Reads files only; runs nothing.

param(
    [Parameter(Mandatory = $true, Position = 0)][string]$First,
    [Parameter(Mandatory = $true, Position = 1)][string]$Second
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$python = Join-Path $root 'worker\.venv\Scripts\python.exe'
$env:PYTHONPATH = (Join-Path $root 'eval') + ';' + (Join-Path $root 'worker')
& $python -m krevu_eval compare $First $Second
exit $LASTEXITCODE
