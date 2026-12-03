# Krevu sandbox: Python 3.12. docs/sandbox.md. Build context: sandbox/
FROM python:3.12.13-slim-bookworm@sha256:4766d8b510c428e595d74b9cc5bbb2fae8e26316fffb4adc89908d79aacd58a2
RUN useradd -m -u 1000 -d /home/krevu krevu \
 && mkdir -p /workspace /baseline && chown krevu:krevu /workspace /home/krevu
COPY --chmod=0755 runner/krevu-run runner/krevu-fs /usr/local/bin/
ENV HOME=/home/krevu CI=1 PYTHONDONTWRITEBYTECODE=1 PIP_DISABLE_PIP_VERSION_CHECK=1 PIP_NO_CACHE_DIR=1
USER krevu
WORKDIR /workspace
CMD ["sleep", "infinity"]
