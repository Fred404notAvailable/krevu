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
# D:\krevu-vault). Docker Desktop for the sandbox tests; without it they skip,
# and the run says so. To leave them out on purpose:
#   dotnet test api\Krevu.slnx --filter Category!=Docker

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

# No test may reach the real model: the key is removed from this process, so no suite, API or
# worker started from here can see it (this machine's user environment may hold a real one).
# KREVU_TEST_ALL tells the tests that check its absence that they run under test-all.
Remove-Item Env:\KREVU_DEEPSEEK_API_KEY -ErrorAction SilentlyContinue
$env:KREVU_TEST_ALL = '1'

# Tests that need Docker (the sandbox) carry Category=Docker in C# and skip themselves when Docker is
# not running; the real-API Playwright tests skip too. Say up front which way this run goes.
# (Started through cmd, so Docker's 'not running' message on stderr never becomes a PowerShell error.)
$dockerUp = $false
if (Get-Command docker.exe -ErrorAction SilentlyContinue) {
    cmd.exe /d /c "docker.exe version --format {{.Server.Version}} >nul 2>nul"
    $dockerUp = ($LASTEXITCODE -eq 0)
}
if ($dockerUp) {
    Write-Host "Docker is running: the Docker tests run (C# Category=Docker, Playwright on the real API)." -ForegroundColor Cyan
} else {
    Write-Host "Docker is NOT running: the Docker tests skip (C# Category=Docker, Playwright on the real API)." -ForegroundColor Yellow
}

# Tests that need git (DevOps' commit: C# Category=Git) skip themselves when git is not on the PATH.
$gitUp = [bool](Get-Command git.exe -ErrorAction SilentlyContinue)
if ($gitUp) {
    Write-Host "git is on the PATH: the git tests run (C# Category=Git, the commits in the stack and graph runs)." -ForegroundColor Cyan
} else {
    Write-Host "git is NOT on the PATH: the git tests skip (C# Category=Git)." -ForegroundColor Yellow
}

Invoke-Step 'Encoding check'       '.'           $venv    @('scripts/check-encoding.py')
Invoke-Step 'Vault tests (pytest)' 'vault-tools' 'python' @('-m', 'pytest', '-q', '-p', 'no:cacheprovider')
Invoke-Step 'Contracts schema'     '.'           $venv    @('-m', 'pytest', 'contracts/tests', '-q', '-p', 'no:cacheprovider')
# The CI workflow (Phase 6): a schema check, every action pinned by SHA, no secret referenced.
Invoke-Step 'CI workflow check'    '.'           $venv    @('-m', 'pytest', 'ci/tests', '-q', '-p', 'no:cacheprovider')
Invoke-Step 'C# tests (xUnit)'     'api'         'dotnet' @('test', 'Krevu.slnx', '--nologo', '-v', 'q', '--logger', 'console;verbosity=minimal')
Invoke-Step 'Python tests (pytest)' 'worker'      $venv    @('-m', 'pytest', '-q', '-p', 'no:cacheprovider')
# The evaluation harness (Phase 6): its checks, the batch and the total cap, without a model or Docker.
$env:PYTHONPATH = (Join-Path $root 'eval') + ';' + (Join-Path $root 'worker')
Invoke-Step 'Eval harness (pytest)' 'eval'      $venv    @('-m', 'pytest', 'tests', '-q', '-p', 'no:cacheprovider')
Remove-Item Env:\PYTHONPATH -ErrorAction SilentlyContinue
Invoke-Step 'Web typecheck'        'web'         'npm.cmd' @('run', '--silent', 'typecheck')
Invoke-Step 'Web lint'             'web'         'npm.cmd' @('run', '--silent', 'lint')
Invoke-Step 'Vitest'               'web'         'npm.cmd' @('run', '--silent', 'test')
Invoke-Step 'Playwright'           'web'         'npx.cmd' @('playwright', 'test', '--reporter=line')
# The key end-to-end tests again against the real API and the fake worker (VITE_API=real).
Invoke-Step 'Playwright (real API)' 'web'        'npx.cmd' @('playwright', 'test', '-c', 'playwright.real.config.ts', '--reporter=line')

# The ten evaluation tasks in scripted mode, through the real API and the worker (Phase 6). They need the
# sandbox, so they run only when Docker is running; otherwise they are reported as skipped, never as passed.
if ($dockerUp) {
    Invoke-Step 'Evaluation batch (scripted)' '.' 'powershell.exe' @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', 'scripts/eval.ps1', '-NoBuild')
} else {
    Write-Host ""
    Write-Host "=== Evaluation batch (scripted) ===" -ForegroundColor Cyan
    Write-Host "SKIPPED: Docker is not running, and every task runs its tests in the sandbox." -ForegroundColor Yellow
}

$total = [math]::Round(((Get-Date) - $started).TotalSeconds, 1)
Write-Host ""
Write-Host "ALL PASSED in $total s" -ForegroundColor Green
if ($dockerUp) { Write-Host "  Docker tests: ran (with the scripted evaluation batch)" } else { Write-Host "  Docker tests: SKIPPED (Docker was not running), with the scripted evaluation batch" -ForegroundColor Yellow }
if ($gitUp) { Write-Host "  git tests: ran" } else { Write-Host "  git tests: SKIPPED (git was not on the PATH)" -ForegroundColor Yellow }
foreach ($r in $results) { Write-Host "  passed: $r" }
exit 0
