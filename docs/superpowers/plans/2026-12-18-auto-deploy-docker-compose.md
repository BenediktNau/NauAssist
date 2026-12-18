# Auto-Deploy über docker-compose-Repo Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Jeder Push auf `main` bumpt App- und Bridge-Image im Stack `nauassist` auf NVEICDOC00.

**Architecture:** Infra-Stack bekommt den Sidecar als neutral benannten Service `nauassist-bridge`;
der `deploy`-Job in `release.yml` (PR #184) setzt `NAUASSIST_IMAGE` + `NAUASSIST_BRIDGE_IMAGE`
in `nauassist/NVEICDOC00.env` und pusht ins Infra-Repo; der Host-Cron rollt aus.

**Tech Stack:** Docker Compose, GitHub Actions, Bash.

**Spec:** `docs/superpowers/specs/2026-12-18-auto-deploy-docker-compose-design.md`

## Global Constraints

- Infra-Repo: `/home/bnau/workspace/docker-compose` (`nausseite/docker-compose`), Ordner `nauassist/`.
- NauAssist-Worktree: `/home/bnau/workspace/NauAssist-wt-deploy`, Branch `ci/deploy-docker-compose`.
- Namen exakt: Service `nauassist-bridge`, Volume `bridge`, Variable `NAUASSIST_BRIDGE_IMAGE`,
  Image-Wert `ghcr.io/benediktnau/nauassist-wa:sha-<7>`.
- Start-Tag beider Images: `sha-d557a8a`.
- Infra-`main` wird nur nach ausdrücklichem OK gepusht (Cron rollt sofort aus).
- Secrets (`WHATSAPP_SHARED_SECRET`, `AUTH_CLIENT_SECRET`) nie in Ausgaben/Logs zeigen.

## Review Focus

- Variable fehlt in der Env-Datei → Job muss mit Fehler abbrechen, nicht still durchlaufen (Task 2, Test b).
- Tag schon gesetzt → kein leerer Commit, Exit 0 (Task 2, Test c).
- `AUTH_CLIENT_SECRET` leer → Stack startet bewusst nicht; Bridge darf das nicht kaschieren (nur Hinweis in README).
- Backup mit zwei Volumes/Containern → `docker compose config` muss beide Namen kennen (Task 1, Step 2).
- Housekeeping-Commit parallel → Retry-Schleife mit Rebase bleibt erhalten (Review in Task 2).

---

### Task 1: Bridge-Service im Infra-Stack

**Files:**
- Modify: `docker-compose/nauassist/docker-compose.yml`
- Modify: `docker-compose/nauassist/NVEICDOC00.env`
- Modify: `docker-compose/nauassist/README.md`

**Interfaces:**
- Produces: Env-Zeilen `NAUASSIST_IMAGE=…` und `NAUASSIST_BRIDGE_IMAGE=…` (je eine, am Zeilenanfang), die Task 2 per `sed` ersetzt.

- [ ] **Step 1:** Service `nauassist-bridge` ergänzen (`image: ${NAUASSIST_BRIDGE_IMAGE}`, `restart: unless-stopped`,
  `environment: SIDECAR_TOKEN: ${WHATSAPP_SHARED_SECRET}`, `PORT: "3000"`, `volumes: bridge:/data`, `expose: ["3000"]`);
  Backend-Env: `AutonomousAgent__WhatsApp__Enabled: "true"`, `AutonomousAgent__WhatsApp__SidecarBaseUrl: http://nauassist-bridge:3000`,
  `AutonomousAgent__WhatsApp__SharedSecret: ${WHATSAPP_SHARED_SECRET}`; Volume `bridge` deklarieren; Kommentar zur neutralen Benennung.
- [ ] **Step 2:** Env: beide Images auf `sha-d557a8a`, `NAUASSIST_BRIDGE_IMAGE` ergänzen, `WHATSAPP_SHARED_SECRET=$(openssl rand -hex 32)`,
  `BACKUP_VOLUMES="data bridge"`, `BACKUP_STOP_CONTAINERS="nauassist nauassist-bridge"`.
  Verify: `cd nauassist && docker compose --env-file NVEICDOC00.env config --services` → `nauassist`, `nauassist-bridge`;
  `… config --volumes` → `bridge`, `data`.
- [ ] **Step 3:** README: Bridge/QR-Kopplung beschreiben, „Stand 2026-12-17“ und erledigten Schritt 3 bereinigen, `NAUASSIST_BRIDGE_IMAGE` beim Deploy nennen.
- [ ] **Step 4:** Commit `feat(nauassist): bridge sidecar (whatsapp) + auto-deploy tags`. **Push erst nach OK.**

### Task 2: Deploy-Job auf `NAUASSIST_BRIDGE_IMAGE` umstellen (PR #184)

**Files:**
- Modify: `.github/workflows/release.yml` (Job `deploy`, Schritt „Bump image tags“)

**Interfaces:**
- Consumes: Env-Zeilen aus Task 1.

- [ ] **Step 1:** `set_image NAUASSIST_WA_IMAGE` → `set_image NAUASSIST_BRIDGE_IMAGE "ghcr.io/benediktnau/nauassist-wa:${tag}"`; Kommentar: Stack-Name neutral, weil Sidecar später weitere Kanäle bedient.
- [ ] **Step 2:** Bump-Skript lokal gegen Kopie der Env testen (`GITHUB_SHA` gesetzt, Temp-Git-Repo):
  a) normaler Lauf → beide Zeilen auf `sha-<7>`, ein Commit `chore: deploy nauassist sha-<7>`;
  b) ohne `NAUASSIST_BRIDGE_IMAGE` → Exit ≠ 0, Meldung „fehlt“;
  c) zweiter Lauf → „nichts zu tun“, Exit 0, kein neuer Commit.
- [ ] **Step 3:** `actionlint .github/workflows/release.yml` (falls installiert) → keine Fehler.
- [ ] **Step 4:** Spec + Plan + Workflow committen (Subject-Line ohne Co-Author-Trailer), auf `ci/deploy-docker-compose` pushen.
