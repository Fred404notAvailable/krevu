param(
    [string]$ReportDir = "reports\trivy",
    [switch]$FailOnFindings
)

$ErrorActionPreference = "Stop"
New-Item -ItemType Directory -Force -Path $ReportDir | Out-Null

$exitCodeFlag = if ($FailOnFindings) { @("--exit-code", "1") } else { @() }

Write-Host "==> [Trivy] Scanning repository filesystem..." -ForegroundColor Cyan
trivy fs --config trivy.yaml @exitCodeFlag --format json --output "$ReportDir\trivy-fs.json" .
trivy fs --config trivy.yaml --format table .

Write-Host "==> [Trivy] Scanning Dockerfiles & Kubernetes manifests..." -ForegroundColor Cyan
foreach ($target in @("deploy/k8s", "api/Dockerfile", "web/Dockerfile", "docker-compose.yml")) {
    trivy config --severity HIGH,CRITICAL @exitCodeFlag --format table $target
}

foreach ($img in @("krevu-api:latest", "krevu-web:latest")) {
    docker image inspect $img *> $null
    if ($LASTEXITCODE -eq 0) {
        Write-Host "==> [Trivy] Scanning image $img..." -ForegroundColor Cyan
        $safe = $img -replace '[:/]', '_'
        trivy image --severity HIGH,CRITICAL --ignore-unfixed @exitCodeFlag --format json --output "$ReportDir\trivy-$safe.json" $img
        trivy image --severity HIGH,CRITICAL --ignore-unfixed --format table $img
    } else {
        Write-Host "==> [Trivy] Skipping $img (not built locally)" -ForegroundColor Yellow
    }
}
