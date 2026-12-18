# Auto-Deploy über das docker-compose-Repo (inkl. Bridge-Sidecar)

Status: freigegeben 2026-12-18 · Größe: kleine Änderung

## Ziel / Warum

NauAssist läuft auf der eigenen Infrastruktur (NVEICDOC00, Stack `nauassist` im Repo
`nausseite/docker-compose`). Jeder Push auf `main` im NauAssist-Repo soll App **und**
Sidecar dort automatisch aktualisieren, ohne dass von Hand Image-Tags gepflegt werden.
Die NauAssist-Pipeline schreibt dazu den neuen Tag in die Host-Env-Datei des Stacks; der
GitOps-Cron (`scripts/update.sh`) zieht nach und startet neu.

Der Sidecar ist heute die WhatsApp-Bridge, soll später aber auch weitere Kanäle (z. B.
Discord) bedienen.

## Ziele / Nicht-Ziele / Anti-Ziele

- **Ziel:** Push auf `main` → App + Sidecar laufen kurz darauf mit `sha-<commit>`.
- **Nicht-Ziel:** Image oder `src/sidecar` umbenennen; Discord-Anbindung.
- **Anti-Ziele:** gemischte Stände von App und Sidecar auf dem Host; ein Deploy-Job, der
  still scheitert; spätere Umbenennung, die die WhatsApp-Kopplung (Volume) verliert.

## Ansätze

- **A — neutrale Namen im Stack, Image bleibt (gewählt).** Service `nauassist-bridge`,
  Volume `bridge`, Variable `NAUASSIST_BRIDGE_IMAGE`, Wert zunächst
  `ghcr.io/benediktnau/nauassist-wa:sha-…`. Kommt Discord, ändert sich nur der Image-Name in
  `release.yml` und im Bump-Schritt; Service/Volume (WhatsApp-Session) bleiben.
- B — WA-Namen wie bisher: kein Aufwand jetzt, später Umbenennung mit Neu-Kopplung.
- C — alles jetzt umbenennen (Image, Ordner): Produkt-Refactor, gehört nicht in die
  Deploy-Aufgabe; ob Discord in denselben Container kommt, ist offen.

## Entscheidungen

**docker-compose-Repo, `nauassist/`:**
- `docker-compose.yml`: Service `nauassist-bridge` (`image: ${NAUASSIST_BRIDGE_IMAGE}`,
  Volume `bridge:/data`, `SIDECAR_TOKEN=${WHATSAPP_SHARED_SECRET}`, `PORT=3000`, nur
  `expose`, `restart: unless-stopped`). Backend: `AutonomousAgent__WhatsApp__Enabled=true`,
  `AutonomousAgent__WhatsApp__SidecarBaseUrl=http://nauassist-bridge:3000`,
  `AutonomousAgent__WhatsApp__SharedSecret=${WHATSAPP_SHARED_SECRET}`.
- `NVEICDOC00.env`: `NAUASSIST_BRIDGE_IMAGE`, `WHATSAPP_SHARED_SECRET` (zufällig erzeugt);
  beide Images auf `sha-d557a8a` (letzter grüner Release-Lauf);
  `BACKUP_VOLUMES="data bridge"`, `BACKUP_STOP_CONTAINERS="nauassist nauassist-bridge"`.
- README: Sidecar + QR-Kopplung, veralteten „Stand“-Abschnitt entfernen.

**NauAssist-Repo, PR #184 (`release.yml`, Job `deploy`):**
- Bump-Schritt setzt `NAUASSIST_BRIDGE_IMAGE` statt `NAUASSIST_WA_IMAGE`, mit Kommentar zur
  neutralen Benennung. Sonst unverändert: ein Commit für beide Images, Retry mit Rebase,
  nur bei Push auf `main`; fehlt eine Variable, scheitert der Job laut.

**Reihenfolge:** Infra-Commit zuerst (Push auf dessen `main` nur nach OK, der Cron rollt
sofort aus), dann PR #184 aktualisieren; Merge durch Benedikt.

## Bleibt bei Benedikt

Keycloak-Client + `AUTH_CLIENT_SECRET`, `docker login ghcr.io` auf NVEICDOC00,
WhatsApp per QR koppeln, PR #184 mergen.
