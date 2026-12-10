# Deploying Krevu on AWS EC2

## Recommended EC2 Instance
- **OS:** Ubuntu 24.04 LTS or Amazon Linux 2023
- **Instance Type:**
  - `t3.small` (2 GiB RAM) or `t3.medium` (4 GiB RAM): comfortable for Krevu + Prometheus + Grafana + sandboxes
  - `t2.micro` / `t3.micro` (1 GiB RAM, AWS Free Tier): supported (`krevu-api` + `krevu-web` + `prometheus` + `grafana` use ~410 MiB RAM at idle); `setup-ec2.sh` automatically creates a 4 GiB swapfile, builds images one at a time, and sets `KREVU_SANDBOX_MEMORY=512m`
- **Storage:** 25–30 GiB gp3 EBS (sandbox images + `krevu-sandbox-browser` take ~2–3 GB if used)

## EC2 Security Group Inbound Rules
| Port | Protocol | Source | Purpose |
|---|---|---|---|
| `22` | TCP | Your IP | SSH |
| `80` | TCP | `0.0.0.0/0` (or ALB) | Krevu Web UI + `/api` reverse proxy |
| `3000` | TCP | Your IP / VPN | Grafana Dashboards |
| `9090` | TCP | Your IP / VPN | Prometheus UI (restrict in production) |

## Quick Start on EC2
```bash
git clone https://github.com/shoyo44/Crevu.git
cd Crevu
chmod +x deploy/ec2/setup-ec2.sh
./deploy/ec2/setup-ec2.sh
```

## Configuring DeepSeek API on EC2 (Primary)
Edit `.env` before or after running `setup-ec2.sh` (or save your DeepSeek key directly in **Settings -> Keys**):
```dotenv
KREVU_MODEL=deepseek
KREVU_DEEPSEEK_API_KEY=sk-your-deepseek-key
# Optional for AICredits DeepSeek gateway keys:
# KREVU_MODEL_CONFIG=/app/config/model.aicredits.json
```
Then restart the API container:
```bash
sudo docker compose up -d krevu-api
```

## Run Trivy Security Scan on EC2
```bash
chmod +x scripts/trivy-scan.sh
./scripts/trivy-scan.sh
```

## Kubernetes Deployment (EKS / k3s on EC2)
```bash
kubectl apply -k deploy/k8s/
# Optional if kube-prometheus-stack is installed:
kubectl apply -f deploy/k8s/servicemonitor.yaml
```
