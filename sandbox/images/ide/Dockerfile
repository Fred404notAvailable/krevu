# Krevu's embedded IDE sandbox (Part A/B): code-server (MIT) + pinned Open VSX MIT extensions + Krevu extension.
# Build context: sandbox/. Runs non-root (krevu uid 1000), read-only root, --network none, no published host ports.
FROM node:24-bookworm-slim@sha256:f3690d9da7fcdea20facb2f14f08cbd0f6e442164d8b4bae44f11e850597b48f

ARG CODE_SERVER_VERSION=4.146.0
ARG CODE_SERVER_SHA256=cf7e82ca5fe1df664d43a43d900c3c9710f8f3403a5e8d0e18f6a12d10d7401b
ARG DOTRUSH_VERSION=26.11.307
ARG DOTRUSH_SHA256=daaed53ff0d8de2bd2e7feeea845a4bfe40790800969657b8dbd6a311378e1d3
ARG BASEDPYRIGHT_VERSION=1.40.2
ARG BASEDPYRIGHT_SHA256=9c87b0b992714ca2f9298cb7e98bda621612f0ee96121a8e77ee7fcccce2f351

RUN usermod -l krevu -d /home/krevu -m node && groupmod -n krevu node \
 && apt-get update \
 && apt-get install -y --no-install-recommends curl ca-certificates git unzip zip \
 && curl -fsSL "https://github.com/coder/code-server/releases/download/v${CODE_SERVER_VERSION}/code-server-${CODE_SERVER_VERSION}-linux-amd64.tar.gz" -o /tmp/code-server.tar.gz \
 && echo "${CODE_SERVER_SHA256}  /tmp/code-server.tar.gz" | sha256sum -c - \
 && mkdir -p /opt/code-server /opt/krevu-extensions \
 && tar -xzf /tmp/code-server.tar.gz -C /opt/code-server --strip-components=1 \
 && rm -f /tmp/code-server.tar.gz \
 && ln -s /opt/code-server/bin/code-server /usr/local/bin/code-server \
 && curl -fsSL "https://open-vsx.org/api/nromanov/dotrush/${DOTRUSH_VERSION}/file/nromanov.dotrush-${DOTRUSH_VERSION}.vsix" -o /tmp/dotrush.vsix \
 && echo "${DOTRUSH_SHA256}  /tmp/dotrush.vsix" | sha256sum -c - \
 && curl -fsSL "https://open-vsx.org/api/detachhead/basedpyright/${BASEDPYRIGHT_VERSION}/file/detachhead.basedpyright-${BASEDPYRIGHT_VERSION}.vsix" -o /tmp/basedpyright.vsix \
 && echo "${BASEDPYRIGHT_SHA256}  /tmp/basedpyright.vsix" | sha256sum -c - \
 && code-server --extensions-dir /opt/krevu-extensions --install-extension /tmp/dotrush.vsix \
 && code-server --extensions-dir /opt/krevu-extensions --install-extension /tmp/basedpyright.vsix \
 && rm -f /tmp/dotrush.vsix /tmp/basedpyright.vsix \
 && rm -rf /var/lib/apt/lists/* \
 && mkdir -p /home/krevu/.local/share/code-server/User /workspace \
 && chown -R krevu:krevu /home/krevu /workspace

COPY --chmod=0644 extensions/krevu-assist /tmp/krevu-assist-src/extension
RUN printf '%s\n' \
  '<?xml version="1.0" encoding="utf-8"?>' \
  '<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">' \
  '  <Default Extension=".json" ContentType="application/json"/>' \
  '  <Default Extension=".js" ContentType="application/javascript"/>' \
  '  <Default Extension=".vsixmanifest" ContentType="text/xml"/>' \
  '</Types>' > '/tmp/krevu-assist-src/[Content_Types].xml' \
 && printf '%s\n' \
  '<?xml version="1.0" encoding="utf-8"?>' \
  '<PackageManifest Version="2.0.0" xmlns="http://schemas.microsoft.com/developer/vsx-schema/2011">' \
  '  <Metadata>' \
  '    <Identity Language="en-US" Id="krevu-assist" Version="0.1.0" Publisher="krevu"/>' \
  '    <DisplayName>Krevu Assist</DisplayName>' \
  '    <Description>In-sandbox file sync indicators and opt-in completions via Krevu API.</Description>' \
  '  </Metadata>' \
  '  <Installation><InstallationTarget Id="Microsoft.VisualStudio.Code" Version="[1.85.0,)"/></Installation>' \
  '  <Assets><Asset Type="Microsoft.VisualStudio.Code.Manifest" Path="extension/package.json" Addressable="true"/></Assets>' \
  '</PackageManifest>' > /tmp/krevu-assist-src/extension.vsixmanifest \
 && (cd /tmp/krevu-assist-src && zip -r /tmp/krevu-assist.vsix .) \
 && code-server --extensions-dir /opt/krevu-extensions --install-extension /tmp/krevu-assist.vsix \
 && apt-get purge -y --auto-remove curl unzip zip \
 && rm -rf /tmp/krevu-assist-src /tmp/krevu-assist.vsix /tmp/* \
 && chmod -R a+rX /opt/code-server /opt/krevu-extensions

COPY --chmod=0644 images/ide/krevu-ide-settings.json /opt/krevu-ide-default-settings.json
COPY --chmod=0755 images/ide/krevu-ide-bridge images/ide/krevu-ide-api-agent /usr/local/bin/
COPY --chmod=0755 runner/krevu-run runner/krevu-fs /usr/local/bin/

ENV HOME=/home/krevu CI=1
USER krevu
WORKDIR /workspace
CMD ["sleep", "infinity"]
