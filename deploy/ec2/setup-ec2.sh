#!/usr/bin/env bash
set -euo pipefail

# Bootstrap script for Ubuntu 22.04/24.04 or Amazon Linux 2023 EC2 instances.
# Installs Docker, Docker Compose plugin, and Trivy, then builds and starts Krevu + Prometheus + Grafana.

echo "==> Detecting OS..."
if [ -f /etc/os-release ]; then
  . /etc/os-release
else
  echo "Cannot detect OS" >&2
  exit 1
fi

if [[ "$ID" == "ubuntu" || "$ID" == "debian" ]]; then
  sudo apt-get update -y
  sudo apt-get install -y ca-certificates curl gnupg lsb-release git
  if ! command -v docker >/dev/null 2>&1; then
    curl -fsSL https://get.docker.com | sudo sh
    sudo usermod -aG docker "$USER"
  fi
  if ! command -v trivy >/dev/null 2>&1; then
    sudo apt-get install -y wget apt-transport-https
    wget -qO - https://aquasecurity.github.io/trivy-repo/deb/public.key | gpg --dearmor | sudo tee /usr/share/keyrings/trivy.gpg >/dev/null
    echo "deb [signed-by=/usr/share/keyrings/trivy.gpg] https://aquasecurity.github.io/trivy-repo/deb generic main" | sudo tee /etc/apt/sources.list.d/trivy.list
    sudo apt-get update -y && sudo apt-get install -y trivy
  fi
elif [[ "$ID" == "amzn" ]]; then
  sudo dnf update -y
  sudo dnf install -y docker git
  sudo systemctl enable --now docker
  sudo usermod -aG docker "$USER"
  if ! docker compose version >/dev/null 2>&1; then
    sudo mkdir -p /usr/local/lib/docker/cli-plugins
    sudo curl -SL "https://github.com/docker/compose/releases/latest/download/docker-compose-linux-$(uname -m)" \
      -o /usr/local/lib/docker/cli-plugins/docker-compose
    sudo chmod +x /usr/local/lib/docker/cli-plugins/docker-compose
  fi
  if ! command -v trivy >/dev/null 2>&1; then
    curl -sfL https://raw.githubusercontent.com/aquasecurity/trivy/main/contrib/install.sh | sudo sh -s -- -b /usr/local/bin
  fi
else
  echo "Unsupported OS: $ID (install Docker, Compose plugin, and Trivy manually)" >&2
  exit 1
fi

if [ ! -f .env ]; then
  cp .env.example .env
  IMDS_TOKEN=$(curl -sS --max-time 2 -X PUT "http://169.254.169.254/latest/api/token" -H "X-aws-ec2-metadata-token-ttl-seconds: 60" || true)
  if [ -n "$IMDS_TOKEN" ]; then
    PUBLIC_IP=$(curl -sS --max-time 2 -H "X-aws-ec2-metadata-token: $IMDS_TOKEN" http://169.254.169.254/latest/meta-data/public-ipv4 || true)
  else
    PUBLIC_IP=$(curl -sS --max-time 2 http://169.254.169.254/latest/meta-data/public-ipv4 || true)
  fi
  if [ -n "$PUBLIC_IP" ]; then
    sed -i "s|KREVU_ALLOWED_ORIGINS=.*|KREVU_ALLOWED_ORIGINS=http://${PUBLIC_IP},http://${PUBLIC_IP}:80,http://localhost,http://localhost:80|" .env
    echo "==> Configured .env with EC2 public IP: $PUBLIC_IP"
  fi
fi

echo "==> Building and starting Krevu stack..."
sudo docker compose up -d --build
echo "==> Done! Web: http://localhost:80 | API: :5317 | Prometheus: :9090 | Grafana: :3000"
