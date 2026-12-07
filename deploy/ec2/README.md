# Deploying Krevu on AWS EC2

## Recommended EC2 Instance
- **OS:** Ubuntu 24.04 LTS or Amazon Linux 2023
- **Instance Type:** `t3.large` (2 vCPU, 8 GiB RAM) or larger if running Docker sandboxes + Playwright browser sidecars
- **Storage:** 30+ GiB gp3 EBS (sandbox images + `krevu-sandbox-browser` is ~1.84 GB)

## EC2 Security Group Inbound Rules
| Port | Protocol | Source | Purpose |
|---|---|---|---|
| `22` | TCP | Your IP | SSH |
| `80` | TCP | `0.0.0.0/0` (or ALB) | Krevu Web UI + `/api` reverse proxy |
| `3000` | TCP | Your IP / VPN | Grafana Dashboards |
| `9090` | TCP | Your IP / VPN | Prometheus UI (restrict in production) |

## Quick Start on EC2
```bash
git clone https://github.com/Fred404notAvailable/krevu.git
cd krevu
chmod +x deploy/ec2/setup-ec2.sh
./deploy/ec2/setup-ec2.sh
```

## Testing with Groq API on EC2
Edit `.env` before or after running `setup-ec2.sh`:
```dotenv
KREVU_MODEL=groq
KREVU_GROQ_API_KEY=gsk_your_key_here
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
