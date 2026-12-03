# Krevu: the optional live test against the real model (Phase 3, Step 8).
#
#   $env:KREVU_DEEPSEEK_API_KEY = '<your key>'   # only in this shell; never in a file
#   powershell -ExecutionPolicy Bypass -File scripts\live-test.ps1
#
# Runs three fixed prompts (a to-do API, a landing page, a command-line tool)
# through the real Prompt Optimizer and Architect, up to Gate 1, checks that
# each plan validates, and prints tokens and cost per run. It costs a few
# cents at DeepSeek's prices (config/model.json). Without the key every test
# skips. It is never part of scripts\test-all.ps1.

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$venv = Join-Path $root 'worker\.venv\Scripts\python.exe'

if (-not $env:KREVU_DEEPSEEK_API_KEY) {
    Write-Host 'KREVU_DEEPSEEK_API_KEY is not set: the live tests will skip.' -ForegroundColor Yellow
}
Push-Location (Join-Path $root 'worker')
try {
    & $venv -m pytest tests/test_live.py -m live -v -rs
    exit $LASTEXITCODE
} finally {
    Pop-Location
}
