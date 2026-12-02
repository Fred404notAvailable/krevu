# Krevu: run every test in order and stop at the first failure.
#
#   powershell -ExecutionPolicy Bypass -File scripts\test-all.ps1
#
# Steps: vault tests, contracts schema (meta-schema, fixtures, drift), C#
# contract tests (xUnit), Python contract tests (pytest), web typecheck, web
# lint, Vitest, Playwright.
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

Invoke-Step 'Vault tests (pytest)' 'vault-tools' 'python' @('-m', 'pytest', '-q', '-p', 'no:cacheprovider')
Invoke-Step 'Contracts schema'     '.'           $venv    @('-m', 'pytest', 'contracts/tests', '-q', '-p', 'no:cacheprovider')
Invoke-Step 'C# contracts (xUnit)' 'api'         'dotnet' @('test', 'Krevu.slnx', '--nologo', '-v', 'q')
Invoke-Step 'Python contracts'     'worker'      $venv    @('-m', 'pytest', '-q', '-p', 'no:cacheprovider')
Invoke-Step 'Web typecheck'        'web'         'npm.cmd' @('run', '--silent', 'typecheck')
Invoke-Step 'Web lint'             'web'         'npm.cmd' @('run', '--silent', 'lint')
Invoke-Step 'Vitest'               'web'         'npm.cmd' @('run', '--silent', 'test')
Invoke-Step 'Playwright'           'web'         'npx.cmd' @('playwright', 'test', '--reporter=line')

$total = [math]::Round(((Get-Date) - $started).TotalSeconds, 1)
Write-Host ""
Write-Host "ALL PASSED in $total s" -ForegroundColor Green
foreach ($r in $results) { Write-Host "  passed: $r" }
exit 0
