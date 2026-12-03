# Krevu sandbox: .NET 10. docs/sandbox.md. Build context: sandbox/
FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:cf3f65c82e25016f002204a1940137934f5a368b4fa7084b6b744b08a4832eff
# The base image's uid 1000 user (ubuntu) makes way for krevu.
RUN (getent passwd 1000 | cut -d: -f1 | xargs -r userdel -r 2>/dev/null || true) \
 && useradd -m -u 1000 -d /home/krevu krevu \
 && mkdir -p /workspace /baseline && chown krevu:krevu /workspace /home/krevu
COPY --chmod=0755 runner/krevu-run runner/krevu-fs /usr/local/bin/
ENV HOME=/home/krevu CI=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 \
    NUGET_XMLDOC_MODE=skip MSBUILDDISABLENODEREUSE=1 DOTNET_CLI_HOME=/home/krevu
USER krevu
WORKDIR /workspace
CMD ["sleep", "infinity"]
