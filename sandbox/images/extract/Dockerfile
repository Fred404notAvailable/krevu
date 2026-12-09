# Krevu attachment extractor: offline document & image validation/extraction (Phase 8 Step 3).
# Build context: sandbox/
FROM python:3.12.13-slim-bookworm@sha256:4766d8b510c428e595d74b9cc5bbb2fae8e26316fffb4adc89908d79aacd58a2

RUN pip install --no-cache-dir \
    pypdf==7.3.0 \
    python-docx==1.2.0 \
    openpyxl==3.1.5 \
    python-pptx==1.0.2 \
    defusedxml==0.7.1 \
    lxml==6.2.1 \
    pillow==13.0.0 \
    et-xmlfile==2.0.0 \
    typing-extensions==4.15.0 \
    XlsxWriter==3.3.5

COPY --chmod=0755 images/extract/krevu-extract /usr/local/bin/krevu-extract
RUN useradd -m -u 1000 -d /home/krevu krevu && mkdir -p /input && chown krevu:krevu /input /home/krevu
ENV HOME=/home/krevu PYTHONDONTWRITEBYTECODE=1 PIP_DISABLE_PIP_VERSION_CHECK=1
USER krevu
WORKDIR /tmp
CMD ["sleep", "infinity"]
