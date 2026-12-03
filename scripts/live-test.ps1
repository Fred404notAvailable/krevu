# Krevu: the optional live tests against the real model (Phase 3 Step 8, Phase 4 Step 9).
#
#   $env:KREVU_DEEPSEEK_API_KEY = '<your key>'   # only in this shell; never in a file
#   powershell -ExecutionPolicy Bypass -File scripts\live-test.ps1
#
# 1. tests/test_live.py: three fixed prompts (a to-do API, a landing page, a
#    command-line tool) through the real Prompt Optimizer and Architect, up to
#    Gate 1; each plan must validate. Prints tokens and cost per run.
# 2. tests/test_live_e2e.py: one whole run per stack (Node, Python, .NET)
#    through the real API, the worker's graph and the Docker sandbox, both gates
#    approved. Prints tokens, cost, heal attempts and the final diff size per
#    run. Needs Docker Desktop running as well; takes several minutes.
#
# Together they cost a few cents at DeepSeek's prices (config/model.json).
# Without the key every test skips. Never part of scripts\test-all.ps1.

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$venv = Join-Path $root 'worker\.venv\Scripts\python.exe'

if (-not $env:KREVU_DEEPSEEK_API_KEY) {
    Write-Host 'KREVU_DEEPSEEK_API_KEY is not set: the live tests will skip.' -ForegroundColor Yellow
}
Push-Location (Join-Path $root 'worker')
try {
    & $venv -m pytest tests/test_live.py tests/test_live_e2e.py -m live -v -rs
    exit $LASTEXITCODE
} finally {
    Pop-Location
}
