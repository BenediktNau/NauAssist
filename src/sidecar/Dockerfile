# syntax=docker/dockerfile:1.7

# ── Build ──────────────────────────────────────────────────────
FROM node:26-alpine AS builder
WORKDIR /build
# better-sqlite3 kompiliert ein natives Modul → Build-Tools nötig.
RUN apk add --no-cache python3 make g++
# npm ci: exakt die Versionen aus dem Lockfile (reproduzierbar, kein stilles Nachziehen).
COPY package.json package-lock.json ./
RUN npm ci
COPY tsconfig.json ./
COPY src ./src
RUN npm run build && npm prune --omit=dev

# ── Runtime ────────────────────────────────────────────────────
FROM node:26-alpine AS runtime
RUN apk add --no-cache tini \
 && addgroup -g 10001 wa \
 && adduser  -D -u 10001 -G wa wa \
 && mkdir -p /data \
 && chown -R 10001:10001 /data

WORKDIR /app
# Code gehört root (nur lesbar für den Laufzeit-User); schreibbar ist allein /data.
COPY --from=builder /build/node_modules ./node_modules
COPY --from=builder /build/dist         ./dist
COPY --from=builder /build/package.json ./package.json

USER 10001:10001

ENV NODE_ENV=production \
    DATA_DIR=/data \
    PORT=3000

VOLUME ["/data"]
EXPOSE 3000

HEALTHCHECK --interval=30s --timeout=5s --start-period=10s --retries=3 \
  CMD wget -qO- http://127.0.0.1:3000/health || exit 1

ENTRYPOINT ["/sbin/tini", "--"]
CMD ["node", "dist/index.js"]
