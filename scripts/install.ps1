# Krevu: fresh-machine installer (Part H.2).
#
#   powershell -ExecutionPolicy Bypass -File scripts\install.ps1 [-DataDir <path>] [-Dev] [-SkipDocker] [-NoStart]
#
# Checks prerequisites (.NET 10, Python 3.12+, Node/npm, Docker), initializes
# worker\.venv and web\node_modules if absent, builds the API and container images,
# initializes the data directory, and starts Krevu (unless -NoStart is set).

param(
    [string]$DataDir = '',
    [switch]$Dev,
    [switch]$SkipDocker,
    [switch]$NoStart
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$resolvedDataDir = if ($DataDir) { [IO.Path]::GetFullPath($DataDir) } else { Join-Path $env:LOCALAPPDATA 'Krevu' }

function Require-Tool([string]$Name, [string]$Hint) {
    if (-not (Get-Command $Name -ErrorAction SilentlyContinue)) {
        throw "Missing prerequisite '$Name'. $Hint"
    }
}

Write-Host 'Checking prerequisites...' -ForegroundColor Cyan
Require-Tool 'dotnet' 'Install the .NET 10 SDK.'
$dotnetVer = (& dotnet --version).Trim()
if ([int]($dotnetVer.Split('.')[0]) -lt 10) { throw "Found .NET $dotnetVer, but .NET 10 or newer is required." }

Require-Tool 'python' 'Install Python 3.12 or newer.'
Require-Tool 'node' 'Install Node.js 20+.'
Require-Tool 'npm.cmd' 'Install Node.js / npm.'
if (-not (Get-Command 'git' -ErrorAction SilentlyContinue)) {
    Write-Warning 'git is not on PATH; commit and branch export features will wait until git is installed.'
}

if (-not $SkipDocker) {
    Require-Tool 'docker' 'Install Docker Desktop and start the daemon.'
    & docker info --format '{{.ServerVersion}}' *> $null
    if ($LASTEXITCODE -ne 0) { throw 'Docker is installed, but the Docker daemon is not running. Start Docker Desktop and re-run.' }
}

$venvPy = Join-Path $root 'worker\.venv\Scripts\python.exe'
if (-not (Test-Path $venvPy)) {
    Write-Host 'Creating worker virtual environment (worker\.venv)...' -ForegroundColor Cyan
    & python -m venv (Join-Path $root 'worker\.venv')
    if ($LASTEXITCODE -ne 0) { throw 'Failed to create worker\.venv.' }
    & $venvPy -m pip install --upgrade pip
    & $venvPy -m pip install -r (Join-Path $root 'worker\requirements.txt')
    if ($LASTEXITCODE -ne 0) { throw 'Failed to install worker runtime packages.' }
    if ($Dev) {
        & $venvPy -m pip install -r (Join-Path $root 'worker\requirements-dev.txt')
        if ($LASTEXITCODE -ne 0) { throw 'Failed to install worker dev packages.' }
    }
} else {
    Write-Host 'worker\.venv already present.' -ForegroundColor DarkGray
}

$nodeModules = Join-Path $root 'web\node_modules'
if (-not (Test-Path $nodeModules)) {
    Write-Host 'Installing web dependencies (npm ci)...' -ForegroundColor Cyan
    Push-Location (Join-Path $root 'web')
    try {
        & npm.cmd ci
        if ($LASTEXITCODE -ne 0) { throw 'npm ci failed in web\.' }
    } finally {
        Pop-Location
    }
} else {
    Write-Host 'web\node_modules already present.' -ForegroundColor DarkGray
}

Write-Host 'Building Krevu API...' -ForegroundColor Cyan
& dotnet build (Join-Path $root 'api\Krevu.Api\Krevu.Api.csproj') --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Failed to build Krevu.Api.' }

New-Item -ItemType Directory -Force -Path $resolvedDataDir | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $resolvedDataDir 'backups') | Out-Null
Write-Host "Data directory initialized at $resolvedDataDir" -ForegroundColor Green

if (-not $SkipDocker) {
    Write-Host 'Ensuring offline scan image is built...' -ForegroundColor Cyan
    $scanTag = (& powershell -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'rebuild-scan-image.ps1') -TagOnly | Out-String).Trim()
    $existingScan = & docker images -q $scanTag 2>$null
    if (-not $existingScan) {
        & powershell -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'rebuild-scan-image.ps1')
        if ($LASTEXITCODE -ne 0) { throw 'Failed to build scan image.' }
    } else {
        Write-Host "Scan image already built ($scanTag)." -ForegroundColor DarkGray
    }

    $sandboxImages = @(
        @{ Name = 'krevu-sandbox-extract:local'; Dockerfile = 'sandbox\images\extract\Dockerfile' },
        @{ Name = 'krevu-sandbox-node:local';    Dockerfile = 'sandbox\images\node\Dockerfile' },
        @{ Name = 'krevu-sandbox-python:local';  Dockerfile = 'sandbox\images\python\Dockerfile' },
        @{ Name = 'krevu-sandbox-dotnet:local';  Dockerfile = 'sandbox\images\dotnet\Dockerfile' }
    )
    foreach ($img in $sandboxImages) {
        $df = Join-Path $root $img.Dockerfile
        if (Test-Path $df) {
            $have = & docker images -q $img.Name 2>$null
            if (-not $have) {
                Write-Host "Building $($img.Name)..." -ForegroundColor Cyan
                & docker build -q -t $img.Name -f $df (Join-Path $root 'sandbox')
                if ($LASTEXITCODE -ne 0) { Write-Warning "Could not pre-build $($img.Name); the API will build it on first run." }
            }
        }
    }
}

Write-Host ''
Write-Host 'Krevu installation complete.' -ForegroundColor Green
if ($NoStart) {
    Write-Host "Start anytime with: powershell -ExecutionPolicy Bypass -File scripts\dev.ps1 -DataDir `"$resolvedDataDir`""
    exit 0
}

& powershell -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'dev.ps1') -DataDir $resolvedDataDir
