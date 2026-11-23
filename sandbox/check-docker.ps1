# Krevu sandbox check: proves the Docker isolation Phase 4 will rely on.
#
#   powershell -ExecutionPolicy Bypass -File sandbox\check-docker.ps1 [-WorkDir D:\krevu-projects\_docker-check] [-Json out.json]
#
#  1. No network: a container started with --network none cannot reach the internet.
#  2. Mount: a folder on D: mounted into a container can be read and written both ways.
#  3. docker cp: a folder copied into a container and back is byte-for-byte the same.
#  4. Limits: a 256 MB memory limit and a 10-second time limit are both enforced.
#  5. Registries: with the network on, can the container reach registry.npmjs.org,
#     api.nuget.org and pypi.org?
#  6. Speed (report only): 2,000 small files on a D: mount vs the container disk.
#
# Needs Docker Desktop running (Linux containers). Pulls alpine (small) once.
# Cleans up its own containers and work folder. Exit code 0 when every
# required check passed; the registry checks only report.
#
# Note for Windows PowerShell 5.1: arguments to native programs lose embedded
# double quotes, so the container scripts below use single quotes only.

param(
    [string]$WorkDir = 'D:\krevu-projects\_docker-check',
    [string]$Image = 'alpine:3.20',
    [string]$Json = ''
)

$ErrorActionPreference = 'Continue'
$results = [ordered]@{}
$started = Get-Date
$tag = 'krevu-check-' + [guid]::NewGuid().ToString('N').Substring(0, 8)

function Invoke-Docker([string[]]$A) {
    # Run docker with an argument list; return stdout and stderr as one string.
    $out = & docker.exe @A 2>&1 | ForEach-Object { "$_" }
    $global:dockerExit = $LASTEXITCODE
    return (($out -join "`n").Trim())
}

function Record([string]$Name, [bool]$Pass, [string]$Detail, [bool]$Required = $true) {
    $results[$Name] = [ordered]@{ pass = $Pass; required = $Required; detail = $Detail }
    $label = if ($Pass) { 'PASS' } elseif ($Required) { 'FAIL' } else { 'INFO' }
    $color = if ($Pass) { 'Green' } elseif ($Required) { 'Red' } else { 'Yellow' }
    Write-Host ("[{0}] {1}: {2}" -f $label, $Name, $Detail) -ForegroundColor $color
}

function Get-Tree([string]$Dir) {
    # relative path -> SHA-256, for comparing two folders
    $map = @{}
    $full = (Resolve-Path -LiteralPath $Dir).Path
    Get-ChildItem -LiteralPath $full -Recurse -File | ForEach-Object {
        $rel = $_.FullName.Substring($full.Length).TrimStart('\').Replace('\', '/')
        $map[$rel] = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
    }
    return $map
}

function Wait-Exit([string]$Name, [double]$Seconds) {
    # Poll until the container stops or the deadline passes; return $true if it is still running.
    $deadline = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $deadline) {
        if ((Invoke-Docker @('inspect', '-f', '{{.State.Running}}', $Name)) -ne 'true') { return $false }
        Start-Sleep -Milliseconds 250
    }
    return ((Invoke-Docker @('inspect', '-f', '{{.State.Running}}', $Name)) -eq 'true')
}

# --- 0. Docker is up --------------------------------------------------------
$server = Invoke-Docker @('version', '--format', '{{.Server.Version}}')
if ($dockerExit -ne 0) {
    Write-Host "Docker is not running or not reachable: $server" -ForegroundColor Red
    Write-Host 'Start Docker Desktop and run this again.'
    exit 2
}
$os = Invoke-Docker @('info', '--format', '{{.OSType}}/{{.Architecture}} cgroup{{.CgroupVersion}}')
Write-Host "Docker server $server ($os)"
$results['0. Docker'] = [ordered]@{ pass = $true; required = $true; detail = "server $server, $os" }
$null = Invoke-Docker @('pull', '-q', $Image)
if ($dockerExit -ne 0) { Write-Host "Could not pull $Image" -ForegroundColor Red; exit 2 }

New-Item -ItemType Directory -Force -Path $WorkDir | Out-Null
try {
    # --- 1. No network ------------------------------------------------------
    $script = "ls /sys/class/net | tr '\n' ' '; echo; (wget -q -T 5 -O /dev/null https://example.com && echo REACHED) || echo BLOCKED; (nslookup example.com >/dev/null 2>&1 && echo DNS_OK) || echo DNS_FAIL; (nc -z -w 5 1.1.1.1 443 && echo TCP_OK) || echo TCP_FAIL"
    $out = Invoke-Docker @('run', '--rm', '--label', $tag, '--network', 'none', $Image, 'sh', '-c', $script)
    $ifaces = ($out -split "`n")[0].Trim()
    $blocked = ($out -match 'BLOCKED') -and ($out -notmatch 'REACHED') -and ($out -match 'DNS_FAIL') -and ($out -match 'TCP_FAIL') -and ($ifaces -eq 'lo')
    Record '1. No network (--network none)' $blocked ("interfaces: $ifaces; https to example.com: " + $(if ($out -match 'REACHED') { 'reached' } else { 'blocked' }) + '; DNS: ' + $(if ($out -match 'DNS_OK') { 'resolves' } else { 'fails' }) + '; raw TCP to 1.1.1.1:443: ' + $(if ($out -match 'TCP_OK') { 'connects' } else { 'fails' }))

    # --- 2. Mount a folder on D: --------------------------------------------
    $mount = Join-Path $WorkDir 'mount'
    New-Item -ItemType Directory -Force -Path $mount | Out-Null
    $token = [guid]::NewGuid().ToString()
    [IO.File]::WriteAllText((Join-Path $mount 'from-host.txt'), $token)
    $script = "cat /work/from-host.txt; echo; echo written-in-container > /work/from-container.txt; mkdir -p /work/sub; dd if=/dev/urandom of=/work/sub/blob.bin bs=1024 count=256 2>/dev/null; sha256sum /work/sub/blob.bin"
    $t = Get-Date
    $out = Invoke-Docker @('run', '--rm', '--label', $tag, '--network', 'none', '-v', "${mount}:/work", $Image, 'sh', '-c', $script)
    $ms = [int]((Get-Date) - $t).TotalMilliseconds
    $readOk = $out -match [regex]::Escape($token)
    $back = Join-Path $mount 'from-container.txt'
    $writeOk = (Test-Path $back) -and ([IO.File]::ReadAllText($back).Trim() -eq 'written-in-container')
    $blob = Join-Path $mount 'sub\blob.bin'
    $hashIn = if ($out -match '([0-9a-f]{64})\s+/work/sub/blob.bin') { $Matches[1].ToUpper() } else { '' }
    $blobOk = (Test-Path $blob) -and ((Get-Item $blob).Length -eq 262144) -and ((Get-FileHash $blob -Algorithm SHA256).Hash -eq $hashIn)
    Record '2. Mount a D: folder (read and write)' ($readOk -and $writeOk -and $blobOk) "container read the host file: $readOk; host read the container file: $writeOk; 256 KB binary written in the container has the same SHA-256 on the host: $blobOk; one run took $ms ms"

    # --- 3. docker cp in and back -------------------------------------------
    $src = Join-Path $WorkDir 'cp-src'
    $dst = Join-Path $WorkDir 'cp-back'
    New-Item -ItemType Directory -Force -Path (Join-Path $src 'nested\deeper') | Out-Null
    [IO.File]::WriteAllText((Join-Path $src 'readme.md'), "# copy test`nline two`n")
    [IO.File]::WriteAllText((Join-Path $src 'nested\data.json'), '{"a": 1, "b": [1, 2, 3]}')
    [IO.File]::WriteAllText((Join-Path $src 'space name.txt'), 'a file name with a space')
    $bytes = New-Object byte[] 1048576; (New-Object Random 42).NextBytes($bytes)
    [IO.File]::WriteAllBytes((Join-Path $src 'nested\deeper\random.bin'), $bytes)
    $cid = Invoke-Docker @('create', '--label', $tag, '--network', 'none', $Image, 'sleep', '120')
    $null = Invoke-Docker @('start', $cid)
    $null = Invoke-Docker @('cp', $src, "${cid}:/work")
    $cpIn = $dockerExit -eq 0
    $inside = Invoke-Docker @('exec', $cid, 'sh', '-c', 'find /work -type f | wc -l')
    $null = Invoke-Docker @('cp', "${cid}:/work", $dst)
    $cpOut = $dockerExit -eq 0
    $a = Get-Tree $src
    $b = if (Test-Path $dst) { Get-Tree $dst } else { @{} }
    $same = ($a.Count -gt 0) -and ($a.Count -eq $b.Count) -and (@($a.Keys | Where-Object { $a[$_] -ne $b[$_] }).Count -eq 0)
    Record '3. docker cp in and back' ($cpIn -and $cpOut -and $same) "copied in: $cpIn ($inside files inside the container); copied back: $cpOut; $($a.Count) files including a 1 MB binary and a name with a space, SHA-256 identical: $same"

    # --- 4a. Memory limit 256 MB --------------------------------------------
    $name = "$tag-mem"
    # 'tail' holds all 600 MB in memory (no newlines to split on). The kernel
    # kills that process, not the shell above it, so read its own exit status:
    # 137 means it was killed with SIGKILL.
    $script = 'cat /sys/fs/cgroup/memory.max 2>/dev/null || cat /sys/fs/cgroup/memory/memory.limit_in_bytes; head -c 600m /dev/zero | tail > /dev/null; echo HOG_EXIT=$?'
    $out = Invoke-Docker @('run', '--name', $name, '--label', $tag, '--network', 'none', '-m', '256m', '--memory-swap', '256m', $Image, 'sh', '-c', $script)
    $exit = $dockerExit
    $oom = Invoke-Docker @('inspect', '-f', '{{.State.OOMKilled}}', $name)
    $limit = ($out -split "`n")[0].Trim()
    $hog = if ($out -match 'HOG_EXIT=(\d+)') { $Matches[1] } else { '?' }
    $memOk = ($limit -eq '268435456') -and ($hog -eq '137') -and ($oom -eq 'true')
    Record '4a. Memory limit 256 MB' $memOk "cgroup limit inside: $limit bytes; a process trying to hold 600 MB was killed (exit $hog, SIGKILL); Docker reports OOMKilled: $oom; container exit $exit"

    # --- 4b. Time limit 10 s ------------------------------------------------
    # Docker has no wall-clock limit of its own, so the host enforces it: start,
    # wait 10 s, kill.
    $name = "$tag-time"
    $null = Invoke-Docker @('run', '-d', '--name', $name, '--label', $tag, '--network', 'none', $Image, 'sleep', '600')
    $t = Get-Date
    $stillRunning = Wait-Exit $name 10
    if ($stillRunning) { $null = Invoke-Docker @('kill', $name) }
    $elapsed = [math]::Round(((Get-Date) - $t).TotalSeconds, 1)
    $state = Invoke-Docker @('inspect', '-f', '{{.State.Status}} exit {{.State.ExitCode}}', $name)
    $hostOk = $stillRunning -and ($elapsed -ge 9.5) -and ($elapsed -le 13) -and ($state -match 'exited')

    # A second layer inside the container. Without --init the command runs as
    # PID 1, which ignores SIGTERM, so 'timeout' cannot stop it; --init fixes
    # that. The host still caps this run at 20 s so the check never hangs.
    $name2 = "$tag-time-init"
    $null = Invoke-Docker @('run', '-d', '--init', '--name', $name2, '--label', $tag, '--network', 'none', $Image, 'timeout', '10', 'sleep', '600')
    $t2 = Get-Date
    $stuck = Wait-Exit $name2 20
    if ($stuck) { $null = Invoke-Docker @('kill', $name2) }
    $innerSecs = [math]::Round(((Get-Date) - $t2).TotalSeconds, 1)
    $innerExit = Invoke-Docker @('inspect', '-f', '{{.State.ExitCode}}', $name2)
    $initOk = (-not $stuck) -and ($innerSecs -le 13)
    Record '4b. Time limit 10 s' ($hostOk -and $initOk) "host kill: a 600 s job was stopped after $elapsed s ($state); in-container 'timeout 10' with --init stopped after $innerSecs s (exit $innerExit)"

    # --- 6. Small-file speed: D: mount vs the container's own disk ----------
    # npm and pip write thousands of small files; this is what decides mount
    # vs copy in Phase 4. Write 2,000 files of 1 KB, then read them all back.
    # busybox 'date' has no nanoseconds, so each run is timed from the host,
    # less the start-up time of an empty container.
    $speed = Join-Path $WorkDir 'speed'
    New-Item -ItemType Directory -Force -Path $speed | Out-Null
    $vol = "${speed}:/mnt/speed"
    $work = 'mkdir -p DIR; i=0; while [ $i -lt 2000 ]; do head -c 1024 /dev/urandom > DIR/f$i; i=$((i+1)); done; cat DIR/* > /dev/null; ls DIR | wc -l'
    function Time-Run([string[]]$A) { $t = Get-Date; $o = Invoke-Docker $A; return @([int]((Get-Date) - $t).TotalMilliseconds, $o) }
    $base = (Time-Run @('run', '--rm', '--label', $tag, '--network', 'none', '-v', $vol, $Image, 'true'))[0]
    $mnt = Time-Run @('run', '--rm', '--label', $tag, '--network', 'none', '-v', $vol, $Image, 'sh', '-c', $work.Replace('DIR', '/mnt/speed/files'))
    $tmp = Time-Run @('run', '--rm', '--label', $tag, '--network', 'none', '-v', $vol, $Image, 'sh', '-c', $work.Replace('DIR', '/tmp/files'))
    if ($mnt[1].Trim() -eq '2000' -and $tmp[1].Trim() -eq '2000') {
        $mMs = [math]::Max(1, $mnt[0] - $base); $cMs = [math]::Max(1, $tmp[0] - $base)
        $ratio = [math]::Round($mMs / $cMs, 1)
        Record '6. 2,000 small files: D: mount vs container disk' $true "write and read back: on the D: mount $mMs ms, on the container disk $cMs ms (empty container start-up $base ms already subtracted); the mount takes ${ratio}x as long" $false
    } else {
        Record '6. 2,000 small files: D: mount vs container disk' $false "could not measure: mount '$($mnt[1])', container '$($tmp[1])'" $false
    }

    # --- 5. Registries with the network on ----------------------------------
    $targets = [ordered]@{
        'registry.npmjs.org' = 'https://registry.npmjs.org/left-pad'
        'api.nuget.org'      = 'https://api.nuget.org/v3/index.json'
        'pypi.org'           = 'https://pypi.org/simple/pip/'
    }
    foreach ($h in $targets.Keys) {
        $url = $targets[$h]
        $script = "wget -q -T 15 -S -O /dev/null $url 2>&1 | grep -m1 HTTP/ || echo NO_RESPONSE"
        $t = Get-Date
        $out = Invoke-Docker @('run', '--rm', '--label', $tag, $Image, 'sh', '-c', $script)
        $ms = [int]((Get-Date) - $t).TotalMilliseconds
        $ok = $out -match 'HTTP/\S+\s+(200|301|302)'
        Record "5. Reach $h" $ok ("$url -> " + (($out -replace '\s+', ' ').Trim()) + " ($ms ms)") $false
    }
}
finally {
    $ids = Invoke-Docker @('ps', '-aq', '--filter', "label=$tag")
    if ($ids) { $null = Invoke-Docker (@('rm', '-f') + ($ids -split "`n")) }
    Remove-Item -LiteralPath $WorkDir -Recurse -Force -ErrorAction SilentlyContinue
}

$failed = @($results.Keys | Where-Object { $results[$_].required -and -not $results[$_].pass })
$secs = [math]::Round(((Get-Date) - $started).TotalSeconds, 1)
Write-Host ''
if ($failed.Count) { Write-Host "FAILED: $($failed -join '; ') ($secs s)" -ForegroundColor Red } else { Write-Host "All required checks passed ($secs s)" -ForegroundColor Green }
if ($Json) { $results | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $Json -Encoding utf8 }
exit $(if ($failed.Count) { 1 } else { 0 })
