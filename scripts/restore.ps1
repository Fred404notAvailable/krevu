# Krevu: restore a backed-up Krevu data directory (Part H.4).
#
#   powershell -ExecutionPolicy Bypass -File scripts\restore.ps1 -Archive <zipPath> [-DataDir <path>] [-Force]
#
# Validates every zip entry against path traversal (zip-slip) before writing any file.

param(
    [Parameter(Mandatory = $true)]
    [string]$Archive,
    [string]$DataDir = '',
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$zipPath = [IO.Path]::GetFullPath($Archive)
if (-not (Test-Path $zipPath)) { throw "Backup archive not found: $zipPath" }
$resolvedDataDir = if ($DataDir) { [IO.Path]::GetFullPath($DataDir) } else { [IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'Krevu')) }
$rootPrefix = $resolvedDataDir.TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar

if ((Test-Path $resolvedDataDir) -and -not $Force) {
    $reply = Read-Host "Restore will overwrite files in '$resolvedDataDir'. Type RESTORE to confirm"
    if ($reply -cne 'RESTORE') {
        Write-Host 'Cancelled.'
        exit 0
    }
}

New-Item -ItemType Directory -Force -Path $resolvedDataDir | Out-Null
$zip = [IO.Compression.ZipFile]::OpenRead($zipPath)
$count = 0
try {
    foreach ($entry in $zip.Entries) {
        if (-not $entry.Name) { continue }
        $candidate = [IO.Path]::GetFullPath((Join-Path $resolvedDataDir $entry.FullName))
        if (-not $candidate.StartsWith($rootPrefix, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Unsafe path inside backup archive: $($entry.FullName)"
        }
    }
    foreach ($entry in $zip.Entries) {
        if (-not $entry.Name) { continue }
        $dest = [IO.Path]::GetFullPath((Join-Path $resolvedDataDir $entry.FullName))
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $dest) | Out-Null
        $srcStream = $entry.Open()
        try {
            $dstStream = [IO.File]::Open($dest, [IO.FileMode]::Create, [IO.FileAccess]::Write, [IO.FileShare]::None)
            try { $srcStream.CopyTo($dstStream) } finally { $dstStream.Dispose() }
        } finally {
            $srcStream.Dispose()
        }
        $count++
    }
} finally {
    $zip.Dispose()
}

Write-Host "Restored $count files into $resolvedDataDir" -ForegroundColor Green
