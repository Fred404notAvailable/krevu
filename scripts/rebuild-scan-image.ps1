# Krevu: rebuild the scan image so its offline vulnerability databases are fresh (Phase 6, Step A).
#
#   powershell -ExecutionPolicy Bypass -File scripts\rebuild-scan-image.ps1
#
# Gate 2 shows the age of the OSV databases baked into the scan image and warns
# (never blocks) when they are older than 30 days. This script rebuilds that
# image without Docker's cache, under the same tag the API uses
# (SandboxService.ScanImageTag: a hash of the image's files), so the next scan
# uses the new databases. It then prints the new database date.
#
# It downloads the scanners (checked by SHA-256) and OSV's npm, PyPI and NuGet
# databases, so it needs the network and Docker Desktop, and takes a few
# minutes. Run it when you choose to; nothing runs it on a schedule.
#
# -TagOnly prints the tag and stops (no Docker, no network): the tests use it.

param([switch]$TagOnly)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$sandbox = Join-Path $root 'sandbox'

# The same files, in the same order, as SandboxService.ScanImageFiles.
$files = @(
    'images\scan\Dockerfile', 'runner\krevu-run', 'runner\krevu-fs',
    'scan\krevu-scan', 'scan\rules\krevu.yaml',
    'scan\osv-seed\package-lock.json', 'scan\osv-seed\requirements.txt',
    'scan\osv-seed\packages.lock.json', 'scan\osv-seed\README.md'
)

function Get-Lf([string]$Path) { return [IO.File]::ReadAllText($Path).Replace("`r`n", "`n") }

$parts = foreach ($f in $files) { $f + "`n" + (Get-Lf (Join-Path $sandbox $f)) }
$sha = [Security.Cryptography.SHA256]::Create()
$bytes = $sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(($parts -join "`n")))
$hash = (($bytes | ForEach-Object { $_.ToString('x2') }) -join '').Substring(0, 12)
$tag = "krevu-sandbox-scan:$hash"

if ($TagOnly) { Write-Output $tag; exit 0 }

if (-not (Get-Command docker.exe -ErrorAction SilentlyContinue)) { throw 'Docker is not on the PATH. Start Docker Desktop and try again.' }
& docker.exe info --format '{{.ServerVersion}}' *> $null
if ($LASTEXITCODE -ne 0) { throw 'Docker is not running. Start Docker Desktop and try again.' }

function Get-DbDate {
    $d = & docker.exe run --rm --network none --entrypoint cat $tag /opt/osv/DB_DATE 2>$null
    if ($LASTEXITCODE -eq 0) { return ($d | Out-String).Trim() } else { return $null }
}

$before = Get-DbDate
if ($before) { Write-Host "Current database date: $before" } else { Write-Host "No scan image yet under $tag." }

# The build context holds only these files, each with LF line endings, as the API builds it.
$ctx = Join-Path ([IO.Path]::GetTempPath()) ('krevu-build-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $ctx | Out-Null
try {
    $utf8 = New-Object Text.UTF8Encoding($false)
    foreach ($f in $files) {
        $dest = Join-Path $ctx $f
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $dest) | Out-Null
        [IO.File]::WriteAllText($dest, (Get-Lf (Join-Path $sandbox $f)), $utf8)
    }
    Write-Host "Rebuilding $tag without the cache (this downloads the databases; a few minutes)..."
    & docker.exe build --no-cache -q -t $tag -f (Join-Path $ctx 'images\scan\Dockerfile') $ctx
    if ($LASTEXITCODE -ne 0) { throw "The scan image did not build (exit code $LASTEXITCODE)." }
} finally {
    Remove-Item -Recurse -Force $ctx
}

$after = Get-DbDate
if (-not $after) { throw 'The image was built, but its database date could not be read.' }
Write-Host "New database date: $after" -ForegroundColor Green
