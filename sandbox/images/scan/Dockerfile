# Krevu's scan image: Semgrep, gitleaks and OSV-Scanner, all offline at scan time
# (docs/security-review-devops.md). Build context: sandbox/
# Everything the scanners need is baked in here, when the image is built: Krevu's Semgrep rules,
# gitleaks' default rules (in its binary), and OSV's npm, PyPI and NuGet databases.
FROM python:3.12.13-slim-bookworm@sha256:4766d8b510c428e595d74b9cc5bbb2fae8e26316fffb4adc89908d79aacd58a2

RUN pip install --no-cache-dir semgrep==1.188.0

# Release binaries, checked against the releases' published SHA-256.
ADD --checksum=sha256:551f6fc83ea457d62a0d98237cbad105af8d557003051f41f3e7ca7b3f2470eb \
    https://github.com/gitleaks/gitleaks/releases/download/v8.30.1/gitleaks_8.30.1_linux_x64.tar.gz /tmp/gitleaks.tar.gz
ADD --checksum=sha256:fb7dab19a8bd9bbe5c3189f09d4b7ee1820c9553a23bac202648a56efd2f6ee8 \
    https://github.com/google/osv-scanner/releases/download/v2.7.1/osv-scanner_linux_amd64 /usr/local/bin/osv-scanner
RUN tar -xzf /tmp/gitleaks.tar.gz -C /usr/local/bin gitleaks && rm /tmp/gitleaks.tar.gz \
 && chmod 0755 /usr/local/bin/gitleaks /usr/local/bin/osv-scanner

# OSV's databases for the three stacks, downloaded now (never at scan time), and their date.
COPY scan/osv-seed /opt/osv/seed
ENV OSV_SCANNER_LOCAL_DB_CACHE_DIRECTORY=/opt/osv/db
RUN mkdir -p /opt/osv/db \
 && (osv-scanner scan source --offline-vulnerabilities --download-offline-databases --format json -r /opt/osv/seed > /dev/null || true) \
 && ls /opt/osv/db/osv-scalibr/npm/all.zip /opt/osv/db/osv-scalibr/PyPI/all.zip /opt/osv/db/osv-scalibr/NuGet/all.zip \
 && date -u +%Y-%m-%dT%H:%M:%SZ > /opt/osv/DB_DATE \
 && chmod -R a+rX /opt/osv

COPY scan/rules /opt/krevu/rules
COPY --chmod=0755 runner/krevu-run runner/krevu-fs scan/krevu-scan /usr/local/bin/

RUN useradd -m -u 1000 -d /home/krevu krevu && mkdir -p /scan /workspace && chown krevu:krevu /scan /workspace /home/krevu
ENV HOME=/home/krevu SEMGREP_SEND_METRICS=off SEMGREP_ENABLE_VERSION_CHECK=0 PYTHONDONTWRITEBYTECODE=1
USER krevu
WORKDIR /scan
CMD ["sleep", "infinity"]
