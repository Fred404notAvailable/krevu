#!/usr/bin/env bash
set -euo pipefail

REPORT_DIR="${1:-reports/trivy}"
mkdir -p "$REPORT_DIR"

echo "==> [Trivy] Scanning repository filesystem (vulns + secrets + misconfig)..."
trivy fs --config trivy.yaml --format json --output "$REPORT_DIR/trivy-fs.json" .
trivy fs --config trivy.yaml --format table .

echo "==> [Trivy] Scanning Dockerfiles & Kubernetes manifests..."
for target in deploy/k8s api/Dockerfile web/Dockerfile docker-compose.yml; do
  trivy config --severity HIGH,CRITICAL --format table "$target"
done

for img in krevu-api:latest krevu-web:latest; do
  if docker image inspect "$img" >/dev/null 2>&1; then
    echo "==> [Trivy] Scanning container image $img..."
    safe_name="${img//[:\/]/_}"
    trivy image --severity HIGH,CRITICAL --ignore-unfixed --format json --output "$REPORT_DIR/trivy-${safe_name}.json" "$img"
    trivy image --severity HIGH,CRITICAL --ignore-unfixed --format table "$img"
  else
    echo "==> [Trivy] Skipping $img (not built locally)"
  fi
done
