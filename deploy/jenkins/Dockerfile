# Local Jenkins controller with .NET 10, Python 3, Node 24, Docker CLI/Compose, and Trivy
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS dotnet_sdk
FROM node:24-bookworm-slim AS node_runtime
FROM aquasec/trivy:latest AS trivy_bin

FROM jenkins/jenkins:lts-jdk17
USER root

# Install system packages, .NET globalization dependency (libicu-dev), Python 3, and Docker CLI + Compose plugin
RUN apt-get update && apt-get install -y --no-install-recommends \
    libicu-dev python3 python3-venv python3-pip git curl ca-certificates gnupg jq \
    && install -m 0755 -d /etc/apt/keyrings \
    && curl -fsSL https://download.docker.com/linux/debian/gpg -o /etc/apt/keyrings/docker.asc \
    && chmod a+r /etc/apt/keyrings/docker.asc \
    && . /etc/os-release \
    && echo "deb [arch=$(dpkg --print-architecture) signed-by=/etc/apt/keyrings/docker.asc] https://download.docker.com/linux/debian ${VERSION_CODENAME} stable" > /etc/apt/sources.list.d/docker.list \
    && apt-get update && apt-get install -y --no-install-recommends docker-ce-cli docker-compose-plugin \
    && rm -rf /var/lib/apt/lists/* \
    && git config --global --add safe.directory '*'

# .NET 10 SDK
COPY --from=dotnet_sdk /usr/share/dotnet /usr/share/dotnet
RUN ln -sf /usr/share/dotnet/dotnet /usr/local/bin/dotnet
ENV DOTNET_ROOT=/usr/share/dotnet

# Node.js 24 + npm
COPY --from=node_runtime /usr/local/bin/node /usr/local/bin/node
COPY --from=node_runtime /usr/local/lib/node_modules /usr/local/lib/node_modules
RUN ln -sf /usr/local/lib/node_modules/npm/bin/npm-cli.js /usr/local/bin/npm \
    && ln -sf /usr/local/lib/node_modules/npm/bin/npx-cli.js /usr/local/bin/npx

# Trivy CLI
COPY --from=trivy_bin /usr/local/bin/trivy /usr/local/bin/trivy

# Install pipeline plugins
RUN jenkins-plugin-cli --plugins \
    workflow-aggregator \
    git \
    junit \
    timestamper \
    ws-cleanup \
    pipeline-stage-view

# Auto-create krevu-pipeline on startup
COPY deploy/jenkins/init.groovy.d/ /usr/share/jenkins/ref/init.groovy.d/
