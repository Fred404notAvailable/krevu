# Krevu: run every test in order and stop at the first failure.
#
#   powershell -ExecutionPolicy Bypass -File scripts\test-all.ps1
#
# Steps: the encoding check (no byte-order marks or mojibake in tracked files), vault tests, contracts schema (meta-schema, fixtures, drift), C# tests
# (contracts, API unit, integration with the fake worker, security), Python
# tests (contracts, fake worker), web typecheck, web lint, Vitest, Playwright
# on the mock, and Playwright on the real API (VITE_API=real).
# Needs: Python with vault-tools/requirements.txt installed; the worker venv
# (python -m venv worker\.venv, then worker\requirements-dev.txt); the .NET 10
# SDK; Node with web/ dependencies installed (npm ci); Chrome (Playwright uses
# channel 'chrome'); and the vault data folder (vault.data_dir, default
# D:\krevu-vault).

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$started = Get-Date
$results = @()

function Invoke-Step {
    param([string]$Name, [string]$Dir, [string]$Exe, [string[]]$Arguments)
    Write-Host ""
    Write-Host "=== $Name ===" -ForegroundColor Cyan
    $t = Get-Date
    Push-Location (Join-Path $root $Dir)
    try {
        & $Exe @Arguments
        $code = $LASTEXITCODE
    } finally {
        Pop-Location
    }
    $secs = [math]::Round(((Get-Date) - $t).TotalSeconds, 1)
    if ($code -ne 0) {
        Write-Host ""
        Write-Host "FAILED at step: $Name (exit code $code, after $secs s)" -ForegroundColor Red
        foreach ($r in $script:results) { Write-Host "  passed: $r" }
        exit 1
    }
    $script:results += "$Name ($secs s)"
}

$venv = Join-Path $root 'worker\.venv\Scripts\python.exe'

Invoke-Step 'Encoding check'       '.'           $venv    @('scripts/check-encoding.py')
Invoke-Step 'Vault tests (pytest)' 'vault-tools' 'python' @('-m', 'pytest', '-q', '-p', 'no:cacheprovider')
Invoke-Step 'Contracts schema'     '.'           $venv    @('-m', 'pytest', 'contracts/tests', '-q', '-p', 'no:cacheprovider')
Invoke-Step 'C# tests (xUnit)'     'api'         'dotnet' @('test', 'Krevu.slnx', '--nologo', '-v', 'q', '--logger', 'console;verbosity=minimal')
Invoke-Step 'Python tests (pytest)' 'worker'      $venv    @('-m', 'pytest', '-q', '-p', 'no:cacheprovider')
Invoke-Step 'Web typecheck'        'web'         'npm.cmd' @('run', '--silent', 'typecheck')
Invoke-Step 'Web lint'             'web'         'npm.cmd' @('run', '--silent', 'lint')
Invoke-Step 'Vitest'               'web'         'npm.cmd' @('run', '--silent', 'test')
Invoke-Step 'Playwright'           'web'         'npx.cmd' @('playwright', 'test', '--reporter=line')
# The key end-to-end tests again against the real API and the fake worker (VITE_API=real).
Invoke-Step 'Playwright (real API)' 'web'        'npx.cmd' @('playwright', 'test', '-c', 'playwright.real.config.ts', '--reporter=line')

$total = [math]::Round(((Get-Date) - $started).TotalSeconds, 1)
Write-Host ""
Write-Host "ALL PASSED in $total s" -ForegroundColor Green
foreach ($r in $results) { Write-Host "  passed: $r" }
exit 0
