# Multi-stage Dockerfile for Krevu.Api + Python LangGraph Worker
# Build context must be the repository root: docker build -f api/Dockerfile .

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY api/Krevu.Contracts/Krevu.Contracts.csproj api/Krevu.Contracts/
COPY api/Krevu.Api/Krevu.Api.csproj api/Krevu.Api/
RUN dotnet restore api/Krevu.Api/Krevu.Api.csproj

COPY contracts/ contracts/
COPY api/Krevu.Contracts/ api/Krevu.Contracts/
COPY api/Krevu.Api/ api/Krevu.Api/
RUN dotnet publish api/Krevu.Api/Krevu.Api.csproj -c Release -o /app/out --no-restore

FROM docker:27-cli AS docker_cli

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

# Install Python 3, git, curl, and copy static Docker CLI (for SandboxService via /var/run/docker.sock or DOCKER_HOST)
RUN apt-get update && apt-get install -y --no-install-recommends \
    python3 python3-venv python3-pip git curl ca-certificates \
    && rm -rf /var/lib/apt/lists/*
COPY --from=docker_cli /usr/local/bin/docker /usr/local/bin/docker
COPY --from=docker_cli /usr/local/libexec/docker/cli-plugins/docker-buildx /usr/local/libexec/docker/cli-plugins/docker-buildx

# Copy published .NET API
COPY --from=build /app/out ./api-bin/

# Copy runtime config, contracts, sandbox, vault-tools config, runtime vault, and Python worker
COPY config/ ./config/
COPY contracts/ ./contracts/
COPY sandbox/ ./sandbox/
COPY vault-tools/devcrew.config.yaml ./vault-tools/devcrew.config.yaml
COPY krevu-vault-runtime/ ./krevu-vault-runtime/
COPY worker/ ./worker/

# Unpack bundled compressed skill vault (if present) into krevu-vault-runtime/registry.db
RUN if [ -f /app/krevu-vault-runtime/registry.db.gz ] && [ ! -f /app/krevu-vault-runtime/registry.db ]; then \
      gzip -df /app/krevu-vault-runtime/registry.db.gz; \
    fi && mkdir -p /app/krevu-vault-runtime/_quarantine

# Create Python venv for the worker
RUN python3 -m venv /app/worker/.venv \
    && /app/worker/.venv/bin/pip install --no-cache-dir --upgrade pip \
    && /app/worker/.venv/bin/pip install --no-cache-dir -r /app/worker/requirements.txt

RUN mkdir -p /data
VOLUME ["/data"]

ENV KREVU_API_HOST=0.0.0.0 \
    KREVU_API_PORT=5317 \
    KREVU_DATA_DIR=/data \
    KREVU_SECRET_STORE=file \
    KREVU_MODEL=scripted \
    KREVU_VAULT_DIR=/app/krevu-vault-runtime \
    KREVU_WORKER_PYTHON=/app/worker/.venv/bin/python \
    Krevu__RepoRoot=/app

EXPOSE 5317

HEALTHCHECK --interval=15s --timeout=5s --start-period=15s --retries=3 \
    CMD curl -fsS http://127.0.0.1:5317/health || exit 1

ENTRYPOINT ["dotnet", "/app/api-bin/Krevu.Api.dll"]
