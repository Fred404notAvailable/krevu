# Krevu sandbox: Node 24 (React, Vite, TypeScript). docs/sandbox.md. Build context: sandbox/
FROM node:24-alpine@sha256:da569d43a16b0fb87cfd57abdbf55e8bf7175a19683ebca4328bbddb68061a4c
# The base image's "node" user is uid 1000: it becomes krevu.
RUN deluser --remove-home node && adduser -D -u 1000 -h /home/krevu krevu \
 && mkdir -p /workspace /baseline && chown krevu:krevu /workspace /home/krevu
COPY --chmod=0755 runner/krevu-run runner/krevu-fs /usr/local/bin/
ENV HOME=/home/krevu CI=1 NPM_CONFIG_UPDATE_NOTIFIER=false NPM_CONFIG_FUND=false NPM_CONFIG_AUDIT=false
USER krevu
WORKDIR /workspace
CMD ["sleep", "infinity"]
