# Krevu: run the whole app locally against the real backend.
#
#   powershell -ExecutionPolicy Bypass -File scripts\dev.ps1
#
# Starts the C# API (which starts the Python worker itself) and the web app with
# VITE_API=real, waits for the API's /health, then prints the address to open.
# Ctrl+C stops everything (the worker runs in the API's job object and goes with it).
#
# Options: -ApiPort 5317 -WebPort 5173 -DataDir <folder> (default %LOCALAPPDATA%\Krevu)
#          -WorkerSpeed <n> (KREVU_WORKER_SPEED, 1 = the mock's pace, 0 = no waits)
# Needs what test-all needs: the .NET 10 SDK, worker\.venv, and web\node_modules.

param(
    [int]$ApiPort = 5317,
    [int]$WebPort = 5173,
    [string]$DataDir = '',
    [string]$WorkerSpeed = ''
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$apiUrl = "http://127.0.0.1:$ApiPort"
$webUrl = "http://127.0.0.1:$WebPort"
$procs = @()

function Stop-Tree([System.Diagnostics.Process]$p) {
    if ($p -and -not $p.HasExited) { & taskkill.exe /T /F /PID $p.Id *> $null }
}

try {
    Write-Host 'Building the API...' -ForegroundColor Cyan
    & dotnet build (Join-Path $root 'api\Krevu.Api\Krevu.Api.csproj') --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'The API did not build.' }

    # Load optional scripts/.env (keys are never printed).
    $dotEnv = Join-Path $PSScriptRoot '.env'
    if (Test-Path $dotEnv) {
        Get-Content $dotEnv | ForEach-Object {
            if ($_ -match '^\s*([^#=]+?)\s*=\s*(.*)\s*$') {
                $k = $matches[1].Trim()
                $v = $matches[2].Trim().Trim('"').Trim("'")
                if ($k -and -not [Environment]::GetEnvironmentVariable($k)) {
                    [Environment]::SetEnvironmentVariable($k, $v, 'Process')
                }
            }
        }
    }

    # Child processes inherit these; nothing secret is set here.
    $env:KREVU_API_PORT = "$ApiPort"
    $env:KREVU_ALLOWED_ORIGINS = "http://127.0.0.1:$WebPort,http://localhost:$WebPort,$apiUrl,http://localhost:$ApiPort"
    if ($DataDir) { $env:KREVU_DATA_DIR = $DataDir }
    if ($WorkerSpeed) { $env:KREVU_WORKER_SPEED = $WorkerSpeed }
    $env:KREVU_API_URL = $apiUrl
    $env:VITE_API = 'real'

    Write-Host "Starting the API on $apiUrl..." -ForegroundColor Cyan
    $procs += Start-Process dotnet -ArgumentList @('run', '--no-build', '--project', (Join-Path $root 'api\Krevu.Api')) `
        -WorkingDirectory $root -NoNewWindow -PassThru

    Write-Host "Starting the web app on $webUrl..." -ForegroundColor Cyan
    $procs += Start-Process 'npm.cmd' -ArgumentList @('run', 'dev', '--', '--host', '127.0.0.1', '--port', "$WebPort", '--strictPort') `
        -WorkingDirectory (Join-Path $root 'web') -NoNewWindow -PassThru

    $deadline = (Get-Date).AddSeconds(60)
    $health = $null
    while (-not $health) {
        if ($procs[0].HasExited) { throw "The API stopped (exit code $($procs[0].ExitCode))." }
        if ((Get-Date) -gt $deadline) { throw "The API did not answer $apiUrl/health within 60 s." }
        try { $health = Invoke-RestMethod "$apiUrl/health" -TimeoutSec 2 } catch { Start-Sleep -Milliseconds 500 }
    }

    Write-Host ''
    Write-Host "Krevu is running: $webUrl" -ForegroundColor Green
    Write-Host "  API $apiUrl (version $($health.version)), worker: $($health.worker)"
    Write-Host '  Press Ctrl+C to stop.'
    while ($true) {
        foreach ($p in $procs) { if ($p.HasExited) { throw "A process stopped (PID $($p.Id), exit code $($p.ExitCode))." } }
        Start-Sleep -Seconds 1
    }
}
finally {
    Write-Host 'Stopping...' -ForegroundColor Cyan
    foreach ($p in $procs) { Stop-Tree $p }
}
