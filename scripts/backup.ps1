# Krevu: back up Krevu's local data directory (Part H.4).
#
#   powershell -ExecutionPolicy Bypass -File scripts\backup.ps1 [-DataDir <path>] [-OutFile <zipPath>]

param(
    [string]$DataDir = '',
    [string]$OutFile = ''
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$resolvedDataDir = if ($DataDir) { [IO.Path]::GetFullPath($DataDir) } else { [IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'Krevu')) }
if (-not (Test-Path $resolvedDataDir)) { throw "Data directory not found: $resolvedDataDir" }

$backupsDir = Join-Path $resolvedDataDir 'backups'
New-Item -ItemType Directory -Force -Path $backupsDir | Out-Null
$stamp = (Get-Date).ToUniversalTime().ToString('yyyyMMdd-HHmmss')
$dest = if ($OutFile) { [IO.Path]::GetFullPath($OutFile) } else { Join-Path $backupsDir "krevu-backup-$stamp.zip" }
if (Test-Path $dest) { Remove-Item -Force -LiteralPath $dest }

$rootPrefix = $resolvedDataDir.TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
$zip = [IO.Compression.ZipFile]::Open($dest, [IO.Compression.ZipArchiveMode]::Create)
$count = 0
try {
    foreach ($file in Get-ChildItem -LiteralPath $resolvedDataDir -File -Recurse) {
        $full = [IO.Path]::GetFullPath($file.FullName)
        if ($full.StartsWith([IO.Path]::GetFullPath($backupsDir), [StringComparison]::OrdinalIgnoreCase)) { continue }
        if ($full.EndsWith('-wal', [StringComparison]::OrdinalIgnoreCase) -or $full.EndsWith('-shm', [StringComparison]::OrdinalIgnoreCase)) { continue }
        $rel = $full.Substring($rootPrefix.Length).Replace('\', '/')
        $entry = $zip.CreateEntry($rel, [IO.Compression.CompressionLevel]::Optimal)
        $srcStream = [IO.File]::Open($full, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite)
        try {
            $dstStream = $entry.Open()
            try { $srcStream.CopyTo($dstStream) } finally { $dstStream.Dispose() }
        } finally {
            $srcStream.Dispose()
        }
        $count++
    }
} finally {
    $zip.Dispose()
}

Write-Host "Backed up $count files to $dest" -ForegroundColor Green
