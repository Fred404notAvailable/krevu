# Multi-stage Dockerfile for Krevu Web (React + Vite -> Nginx)
# Build context must be the repository root: docker build -f web/Dockerfile .

FROM node:24-alpine AS build
WORKDIR /src/web

COPY web/package.json web/package-lock.json ./
RUN npm ci --no-audit --no-fund

COPY web/ ./
ARG VITE_API=real
ENV VITE_API=${VITE_API}
RUN npm run build

FROM nginx:alpine AS runtime
RUN apk upgrade --no-cache
COPY web/nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /src/web/dist /usr/share/nginx/html

EXPOSE 80

HEALTHCHECK --interval=15s --timeout=5s --start-period=5s --retries=3 \
    CMD wget -qO- http://127.0.0.1/nginx-health || exit 1
