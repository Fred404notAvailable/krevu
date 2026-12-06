# Krevu's embedded IDE sandbox (Part A spike): code-server (MIT) pinned by release SHA-256 on Debian bookworm-slim.
# Build context: sandbox/. Runs non-root (krevu uid 1000), read-only root, --network none, no published host ports.
# Exposed ONLY via Krevu.Api reverse proxy using `krevu-ide-bridge` over `docker exec -i`.
FROM node:24-bookworm-slim@sha256:f3690d9da7fcdea20facb2f14f08cbd0f6e442164d8b4bae44f11e850597b48f

ARG CODE_SERVER_VERSION=4.146.0
ARG CODE_SERVER_SHA256=cf7e82ca5fe1df664d43a43d900c3c9710f8f3403a5e8d0e18f6a12d10d7401b

RUN usermod -l krevu -d /home/krevu -m node && groupmod -n krevu node \
 && apt-get update \
 && apt-get install -y --no-install-recommends curl ca-certificates git \
 && curl -fsSL "https://github.com/coder/code-server/releases/download/v${CODE_SERVER_VERSION}/code-server-${CODE_SERVER_VERSION}-linux-amd64.tar.gz" -o /tmp/code-server.tar.gz \
 && echo "${CODE_SERVER_SHA256}  /tmp/code-server.tar.gz" | sha256sum -c - \
 && mkdir -p /opt/code-server \
 && tar -xzf /tmp/code-server.tar.gz -C /opt/code-server --strip-components=1 \
 && rm -f /tmp/code-server.tar.gz \
 && apt-get purge -y --auto-remove curl \
 && rm -rf /var/lib/apt/lists/* /tmp/* \
 && ln -s /opt/code-server/bin/code-server /usr/local/bin/code-server \
 && mkdir -p /home/krevu/.local/share/code-server/User /workspace \
 && chown -R krevu:krevu /home/krevu /workspace \
 && chmod -R a+rX /opt/code-server

COPY --chmod=0644 images/ide/krevu-ide-settings.json /opt/krevu-ide-default-settings.json
COPY --chmod=0755 images/ide/krevu-ide-bridge /usr/local/bin/krevu-ide-bridge
COPY --chmod=0755 runner/krevu-run runner/krevu-fs /usr/local/bin/

ENV HOME=/home/krevu CI=1
USER krevu
WORKDIR /workspace
CMD ["sleep", "infinity"]
