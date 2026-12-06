# Krevu's browser sandbox: the Playwright MCP server and one browser, for the visual check (docs/mcp-host.md).
# Build context: sandbox/. Everything is installed here, when the image is built; nothing is fetched at run time.
#
# It runs as a sidecar of a run's sandbox container, sharing its network namespace (--network container:<sandbox>):
# http://localhost:<port> is the project's dev server in that sandbox, and nothing else is reachable.
# Debian, not Alpine: Playwright's browsers are built for glibc.
FROM node:24-bookworm-slim@sha256:f3690d9da7fcdea20facb2f14f08cbd0f6e442164d8b4bae44f11e850597b48f

# The base image's "node" user is uid 1000: it becomes krevu, like every sandbox image.
RUN usermod -l krevu -d /home/krevu -m node && groupmod -n krevu node \
 && mkdir -p /opt/krevu-mcp /home/krevu && chown krevu:krevu /home/krevu

# @playwright/mcp 0.0.84 and the exact Playwright it pins, from the committed lock file.
WORKDIR /opt/krevu-mcp
COPY images/browser/package.json images/browser/package-lock.json ./
RUN npm ci --no-audit --no-fund --ignore-scripts \
 && npm cache clean --force

# One browser (Chromium, the build that Playwright version pins) and the system libraries it needs.
ENV PLAYWRIGHT_BROWSERS_PATH=/opt/ms-playwright
# The full Chromium build (the MCP server drives it, not the slimmer headless shell).
RUN node_modules/.bin/playwright install --with-deps chromium \
 && rm -rf /var/lib/apt/lists/* /tmp/* \
 && chmod -R a+rX /opt/ms-playwright /opt/krevu-mcp

COPY --chmod=0755 runner/krevu-run runner/krevu-fs /usr/local/bin/
ENV HOME=/home/krevu CI=1 NODE_ENV=production
USER krevu
WORKDIR /home/krevu
CMD ["sleep", "infinity"]
