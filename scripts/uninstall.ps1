# Krevu: uninstall containers, images, and Krevu data directory (Part H.2).
#
#   powershell -ExecutionPolicy Bypass -File scripts\uninstall.ps1 [-DataDir <path>] [-Yes]
#
# Removes ONLY Krevu Docker containers/images and Krevu's data directory after explicit confirmation.
# NEVER touches any user project directory or git repository.

param(
    [string]$DataDir = '',
    [switch]$Yes
)

$ErrorActionPreference = 'Stop'
$resolvedDataDir = if ($DataDir) { [IO.Path]::GetFullPath($DataDir) } else { [IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'Krevu')) }

# Hard safety guard: never delete a directory containing a user project/git repo.
if (Test-Path (Join-Path $resolvedDataDir '.git')) {
    throw "Refusing to delete '$resolvedDataDir' because it is a git repository. Pass Krevu's data folder only."
}
$rootPath = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
if ($resolvedDataDir.TrimEnd('\') -eq $rootPath.TrimEnd('\')) {
    throw "Refusing to delete the Krevu repository checkout at '$resolvedDataDir'."
}

Write-Host 'This will remove:' -ForegroundColor Yellow
Write-Host '  - Krevu Docker containers (krevu-*)'
Write-Host '  - Krevu Docker images (krevu-*)'
Write-Host "  - Krevu data directory: $resolvedDataDir"
Write-Host 'Your project repositories and source folders are NOT touched.' -ForegroundColor Green

if (-not $Yes) {
    $reply = Read-Host 'Type UNINSTALL to confirm'
    if ($reply -cne 'UNINSTALL') {
        Write-Host 'Cancelled.'
        exit 0
    }
}

if (Get-Command docker -ErrorAction SilentlyContinue) {
    & docker info --format '{{.ServerVersion}}' *> $null
    if ($LASTEXITCODE -eq 0) {
        $containers = & docker ps -a --filter 'name=krevu-' -q 2>$null
        if ($containers) {
            Write-Host 'Removing Krevu containers...' -ForegroundColor Cyan
            & docker rm -f $containers *> $null
        }
        $images = & docker images --filter 'reference=krevu*' -q 2>$null | Select-Object -Unique
        if ($images) {
            Write-Host 'Removing Krevu Docker images...' -ForegroundColor Cyan
            & docker rmi -f $images *> $null
        }
        & docker network prune -f --filter 'label=krevu' *> $null
    }
}

if (Test-Path $resolvedDataDir) {
    Write-Host "Removing data directory '$resolvedDataDir'..." -ForegroundColor Cyan
    Remove-Item -Recurse -Force -LiteralPath $resolvedDataDir
}

Write-Host 'Krevu uninstall complete.' -ForegroundColor Green
