# NauAssist

**Persönlicher, selbst gehosteter KI-Kalender-Assistent als installierbare PWA.**

NauAssist steuert deinen Kalender (Google oder CalDAV, z. B. Mailcow/SOGo) per Chat
(eigenes Sprachmodell: Ollama, ChatGPT oder Claude) und betreibt daneben einen **autonomen Agenten**,
der **E-Mail (IMAP)** und **WhatsApp** eigenständig auf Terminanfragen scannt,
passende freie Slots vorschlägt und sich per **Web-Push** auf dem Handy meldet.

> Ein einziger .NET-Container serviert API **und** Frontend; alle Daten liegen in
> einer SQLite-Datei. WhatsApp und Multi-User-Auth sind **opt-in** über
> Compose-Profile.

---

## Screenshots

### Desktop

![Chat-Agent – „Was steht heute auf deinem Plan?"](docs/screenshots/desktop-chat.png)

| Einstellungen (Master-Detail) | Empfehlungen (autonomer Agent) |
|---|---|
| ![Einstellungen](docs/screenshots/desktop-settings.png) | ![Empfehlungen](docs/screenshots/desktop-recommendations.png) |

### Mobile

<table>
  <tr>
    <td><img src="docs/screenshots/mobile-chat.png" alt="Chat (mobil)" width="240"></td>
    <td><img src="docs/screenshots/mobile-calendar.png" alt="Kalender (mobil)" width="240"></td>
    <td><img src="docs/screenshots/mobile-settings.png" alt="Einstellungen (mobil)" width="240"></td>
  </tr>
  <tr align="center">
    <td>Chat + untere Tab-Leiste</td><td>Kalender</td><td>Einstellungen</td>
  </tr>
</table>

> Die Aufnahmen stammen aus einer frischen Instanz — Kalender/Empfehlungen zeigen
> daher den Onboarding-Zustand (Google noch nicht verbunden).

---

## Features

### 💬 Chat-Agent (Kalender per Sprache)
- Termine **anlegen / ändern / löschen**, freie **Slots finden**, Kalenderbereiche
  und Wochenüberblick abfragen — bei Serienterminen wahlweise *nur dieser Termin*
  oder *ganze Serie*.
- **SSE-Streaming** mit sichtbarer „Denkphase" des Agenten.
- **Planungsregeln** („keine Termine vor 9 Uhr") — der `RuleApplicator` annotiert
  vorgeschlagene Slots entsprechend.
- Vorschläge erscheinen als klickbare **Slot-Karten** und als **Ghost-Events** in
  der Wochenansicht.
- **Slash-Commands** als Schnellzugriff: `/termin`, `/woche`, `/frei`, `/loeschen`,
  `/verschieben`, `/regeln` (öffnen Modals statt Freitext).

### 🤖 Autonomer Agent (20-Minuten-Tick)
- Scannt IMAP-Postfächer und WhatsApp-Chats (Allowlist) auf Terminanfragen.
- Pipeline: günstiger Pre-Filter → LLM-Intent-Classifier → Slot-Suche →
  Empfehlung (max. 3 Slots, Confidence-Schwelle 0,6).
- **Thread-Awareness**: Folgenachrichten (< 24 h) aktualisieren die bestehende
  Empfehlung statt eine neue zu erzeugen.
- **Web-Push**-Benachrichtigung mit Deep-Link auf die Empfehlungs-Seite.
- **Antwort-Flow**: LLM-generierter Entwurf (mit Persona-Memory) — kopieren oder
  direkt über SMTP / WhatsApp zurücksenden.

### 📬 Mail-Assistent (opt-in)
- Spiegelt Posteingang und Gesendet der IMAP-Konten (letzte 14 Tage, nur Kopfdaten +
  Textanfang) und stuft neue Mails per LLM ein: *wichtig?* *erwartet eine Antwort?*
  Newsletter und Automails werden ohne LLM-Aufruf aussortiert.
- **Proaktiver Hinweis**: Wichtige Mails, die nach 24 h noch unbeantwortet sind, meldet
  der Assistent von sich aus (Chat-Nachricht + Push, nur zwischen 8 und 20 Uhr, einmal
  pro Mail). Eine Antwort erkennt er am `\Answered`-Flag oder an der Mail in „Gesendet".
  Standard-Kanal ist Web-Push (pro User). Pushover ist installationsweit konfiguriert und
  deshalb nicht voreingestellt — bei nur einem User per `AutonomousAgent:Mail:NudgeChannels`
  zuschaltbar.
- **Mail-Werkzeuge im Chat**: suchen, lesen, einsortieren/archivieren, Erinnerung abhaken.
- **Löschen nur nach Freigabe, immer in den Papierkorb**: Der Agent legt einen
  Lösch-Antrag an; ausgeführt wird er erst in einem späteren Chat-Zug, also nachdem du
  geantwortet hast — das prüft der Code, nicht nur der Prompt. Liegt unter der vorgeschlagenen
  UID inzwischen eine andere Mail, wird sie nicht angefasst. Endgültiges Löschen gibt es nicht; aus dem
  Papierkorb stellt er Mails wieder in den Ursprungsordner zurück.
- Aktivieren: `MAIL_ASSISTANT_ENABLED=true` in der `.env`.

### 📱 Oberfläche (React-PWA, installierbar)
- Chat mit Kalender-Sidebar (Desktop), Kalender-Seite (Woche/Monat/Jahr,
  „What's next" für heute, Event-Popover), Empfehlungs-Seite, Settings
  (Master-Detail).
- Mobil: untere Tab-Leiste, randloser Chat. Installierbar via Service Worker +
  Manifest.
- **Capabilities-Endpoint** schaltet UI-Sektionen nur frei, wenn das Feature
  serverseitig aktiv ist (z. B. WhatsApp).

### 🔐 Optional & opt-in
- **WhatsApp** über einen Baileys-Sidecar (Compose-Profil `whatsapp`).
- **Multi-User** über Keycloak als BFF (Compose-Profil `auth`); ohne das Profil
  läuft alles als Single-User.

---

## Tech-Stack

| Schicht | Technologie |
|---|---|
| Backend | .NET 11 Minimal API, Vertical Slice + Mediator-Handler, **EF Core** (SQLite als Standard, PostgreSQL optional) |
| Frontend | React 19, Vite, TypeScript, Tailwind CSS v4, TanStack Query |
| WhatsApp-Sidecar | Node (Alpine), Fastify, [Baileys](https://github.com/WhiskeySockets/Baileys), eigene SQLite |
| LLM | Pro Nutzer wählbar: Ollama, ChatGPT (OpenAI) oder Claude (Anthropic) – über die OpenAI-kompatible API |
| Integrationen | Google Calendar API (OAuth), IMAP/SMTP, Web-Push (VAPID), Keycloak (OIDC) |

## Architektur

```
Browser (React-PWA, installierbar)
   │  HTTPS (Reverse-Proxy terminiert TLS)
   ▼
┌─────────────────────────────────────────────┐
│ nauassist  (.NET 11, Port 8080)             │
│  Minimal API + wwwroot (Frontend-Build)     │
│  ├─ Chat-Agent (AgentRunner + Tools, SSE)   │
│  ├─ AutonomousAgentScheduler (20-min-Tick)  │
│  ├─ Google-Calendar-Provider (OAuth)        │
│  └─ SQLite  /app/data/nauassist.db          │
└──────┬───────────────┬──────────────────────┘
       │ Bearer-Token  │ OIDC-Backchannel (intern)
       ▼               ▼
 nauassist-wa      keycloak (Profil "auth")
 (Profil "whatsapp", Baileys/Fastify,
  nur im Compose-Netz erreichbar)
       │
       ▼  extern: Ollama · Google Calendar · IMAP/SMTP · Web-Push
```

Mehr Detail: [`docs/COOLIFY.md`](docs/COOLIFY.md) und die Design-Specs unter
`docs/superpowers/specs/`.

---

## Installation

### Voraussetzungen
- [Docker](https://docs.docker.com/get-docker/) + Docker Compose
- Eine erreichbare [Ollama](https://ollama.com)-Instanz (für den LLM-Agenten)
- **HTTPS** in Produktion (Pflicht für PWA-Installation, Web-Push und
  Secure-Cookies — ein Reverse-Proxy wie Traefik/Caddy terminiert TLS; die App
  liest `X-Forwarded-*` bereits)

### Schnellstart (Docker, Single-User)

```bash
git clone https://github.com/BenediktNau/NauAssist.git
cd NauAssist
cp .env.example .env        # Standard reicht für den Minimal-Betrieb
docker compose up -d        # baut/zieht das Image, startet einen Container
```

- App: http://localhost:8080 · Healthcheck: `/health`
- Läuft als Non-Root (UID 10001).
- 🔒 **Der Port ist standardmäßig nur an `127.0.0.1` gebunden.** Im Single-User-Modus
  gibt es kein Login — wer den Port erreicht, hat vollen Zugriff auf Kalender, Mails und
  Einstellungen. Für Zugriff aus dem LAN `NAUASSIST_BIND=0.0.0.0` setzen **und** Auth
  aktivieren (siehe unten) oder einen Reverse-Proxy mit Zugriffsschutz davorschalten.
- ⚠️ **Volume auf `/app/data` ist Pflicht.** Die SQLite-DB hält dort *alles*
  (Settings, User, Chats, Kalender-Config **und die auto-generierten
  VAPID-Push-Keys**). Ohne persistentes Volume sind nach jedem Redeploy die Daten
  weg und alle Push-Subscriptions tot. (Im `docker-compose.yml` bereits als Volume
  `nauassist-data` angelegt.)

- 🔑 Unter `/app/data/keys` liegt der **Key-Ring**, mit dem Passwörter, Tokens und
  API-Keys in der DB verschlüsselt werden (und Login-Sessions signiert). Geht er
  verloren, müssen alle Zugangsdaten neu eingegeben werden — also **mitsichern**.
  Optional getrennt von der DB ablegen: `Security__DataProtectionKeysPath=/pfad`.

Statt selbst zu bauen, kannst du das vorgebaute Image nutzen:
`ghcr.io/benediktnau/nauassist:latest`.

### Ersteinrichtung (Assistent oder Settings, nach dem ersten Start)

Neue Nutzer führt der **Einrichtungs-Assistent** durch Modell (Pflicht) → Kalender → Mail → WhatsApp.
Er öffnet sich über „MODELL EINRICHTEN →“ in der Chat-Sperre und ist jederzeit über
„// EINRICHTUNGS-ASSISTENT“ in den Einstellungen erreichbar. Dieselben Schritte gehen auch einzeln:

1. **Sprachmodell** wählen — Ollama (Base-URL), ChatGPT oder Claude, jeweils mit eigenem Key, dann Modell.
2. **Kalender** — entweder **Mailcow/CALDAV**: Server, E-Mail und Passwort eintragen; NauAssist
   prüft IMAP-Login und SOGo-Kalender (`https://{server}/SOGo/dav/{email}/Calendar/`) und legt
   Mail-Konto und Kalender in einem Schritt an (beides oder nichts). Andere CalDAV-Server über
   „Andere CalDAV-Adresse“. Oder **Google**: OAuth-Credentials hinterlegen und den Flow durchlaufen.
3. **System-Prompt** optional anpassen (nur Persona — die Tool-Regeln stecken fest
   im Backend, `AgentOperatingRules`).
4. **Push** auf dem Zielgerät aktivieren (PWA installieren → PushSection).
5. **Quellen** für den autonomen Agenten: IMAP-Konto und/oder WhatsApp einrichten;
   Persona-Memory füttern (Stil der Antwortentwürfe).

### Optional: WhatsApp aktivieren

In der `.env` die drei Zeilen einkommentieren, dann `docker compose up -d`:

```bash
COMPOSE_PROFILES=whatsapp
WHATSAPP_ENABLED=true
WHATSAPP_SHARED_SECRET=$(openssl rand -hex 24)   # Token Backend <-> Sidecar
```

Das ist der eine Schalter: er startet den `nauassist-wa`-Container **und** schaltet
Backend-Feature, Endpoints und UI-Section frei. Das Shared-Secret ist **Pflicht** — ohne
es verweigern Backend und Sidecar den Start. Pairing per QR-Code unter
Settings → WhatsApp, danach die Chat-Allowlist pflegen.

> ⚠️ Baileys ist eine **inoffizielle** WhatsApp-Web-Anbindung (verstößt gegen die
> WhatsApp-ToS, Sperr-Risiko). **Zweitnummer** verwenden. Der Sidecar braucht ein
> eigenes persistentes `/data`-Volume, sonst nach jedem Deploy neuer QR-Login.

### Optional: Multi-User / Keycloak

Compose-Profil `auth` (BFF-Login, kein Token im Browser). Braucht **zwei
öffentliche Domains** (App + Keycloak) und ein paar Variablen — die vollständige
Anleitung steht in [`docs/COOLIFY.md`](docs/COOLIFY.md) und im
[`docker-compose.yml`](docker-compose.yml).

- Es gibt **keine eingebauten Secrets**: `AUTH_CLIENT_SECRET` und
  `KEYCLOAK_ADMIN_PASSWORD` musst du selbst setzen (`openssl rand -hex 32`).
- Der Realm-Import legt **keine User** an — User in der Keycloak-Admin-Konsole anlegen.
- **Sprachmodell pro User:** Jeder User richtet sein eigenes Modell ein (Ollama, ChatGPT
  oder Claude mit eigenem Key). Es gibt **keinen Rückgriff** auf ein Modell oder einen Key
  des Betreibers: ohne eigenes Modell ist der Chat gesperrt, Hintergrund-Jobs überspringen
  den User. Kalender, Einstellungen usw. bleiben nutzbar.
- **Vertrauenswürdige Hosts:** Vom User eingetragene Adressen laufen über einen SSRF-Schutz
  (keine privaten IPs). Interne Server (z. B. dein Ollama im LAN) gibst du in der `.env` frei:
  `TRUSTED_HOST_0=ollama.lan` und optional `TRUSTED_HOST_1=…` (nur Hostname, **ohne Port**;
  Compose reicht sie als `Network__TrustedHosts__N` durch). Für ein Ollama auf dieser Liste
  verlangt NauAssist einen API-Key – beim Speichern und beim Verbindungstest. Dasselbe gilt
  für einen Mailcow-/CalDAV-Server, den NauAssist nur über eine interne Adresse erreicht.
- **Admin-Rolle:** Nur der Google-OAuth-Client ist instanzweit und braucht die Realm-Rolle
  `nauassist-admin` (Keycloak → Users → Role mapping; danach neu einloggen). Alles andere —
  Sprachmodell, Kalender, Regeln, Persona, Pushover, Quellen, Chats — ist pro User getrennt.
- Lokal ausprobieren (Dev-Zugangsdaten `admin/admin`, Testuser `test/test`,
  **nie produktiv**):
  `COMPOSE_PROFILES=auth docker compose -f docker-compose.yml -f docker-compose.dev.yml up -d`

### Optional: PostgreSQL statt SQLite

Standard ist die SQLite-Datei im Volume. Wer lieber PostgreSQL nutzt, setzt in der `.env`:

```bash
DB_PROVIDER=postgres
DB_CONNECTION_STRING=Host=db;Database=nauassist;Username=nauassist;Password=change-me
```

Das Schema legt NauAssist beim Start selbst an (EF-Core-Migrationen). Ein Umzug bestehender
SQLite-Daten nach PostgreSQL ist nicht eingebaut. Bestehende SQLite-Installationen laufen ohne
Zutun weiter: Beim ersten Start nach dem Update wird das vorhandene Schema übernommen.

### Lokale Entwicklung

```bash
# Backend (lauscht auf :5182 — vom Vite-Dev-Proxy erwartet)
dotnet run --project src/Backend

# Frontend (Vite-Dev-Server, proxyt /api -> :5182)
cd src/frontend && npm install && npm run dev

# Tests (SQLite)
dotnet test src/Backend.Tests

# Dieselbe Suite gegen PostgreSQL (legt pro Test eine Wegwerf-Datenbank an)
NAUASSIST_TEST_POSTGRES="Host=localhost;Username=postgres;Password=…" dotnet test src/Backend.Tests
```

**Schema ändern:** Entity bzw. `NauAssistDbContext` anpassen und für *beide* Datenbanken eine
Migration erzeugen (`dotnet tool install --global dotnet-ef`):

```bash
cd src/Backend
dotnet ef migrations add <Name> --context SqliteNauAssistDbContext   --output-dir Features/Infrastructure/Persistence/EfMigrations/Sqlite
dotnet ef migrations add <Name> --context PostgresNauAssistDbContext --output-dir Features/Infrastructure/Persistence/EfMigrations/Postgres
```

Die `.sql`-Dateien unter `Persistence/Migrations` sind der eingefrorene Altbestand (nur für die
Übernahme bestehender SQLite-Datenbanken) — dort nichts mehr ergänzen.

Der WhatsApp-Sidecar wird separat gestartet — siehe `src/sidecar/README.md`
(ohne Token startet er nur mit `ALLOW_INSECURE_NO_AUTH=true` — nur lokal!).

Voraussetzung: **.NET 11 SDK** und Node 26.

---

## Deployment

Produktiv läuft NauAssist hinter einem Reverse-Proxy (z. B. **Coolify**/Traefik).
Vollständige Anleitung: [`docs/COOLIFY.md`](docs/COOLIFY.md). Kurz-Checkliste:

- [ ] `/app/data` persistent (sonst Datenverlust + tote Push-Keys)
- [ ] HTTPS aktiv (PWA + Push + Cookies)
- [ ] Port 8080, Healthcheck `/health`
- [ ] Secrets als echte Secrets, nicht plain Env — eigene, zufällige Werte
- [ ] `/app/data/keys` (Key-Ring) im Backup
- [ ] Ohne Auth: Port nicht öffentlich erreichbar
- [ ] Auth (falls genutzt): zwei Domains, `NAUASSIST_PUBLIC_URL` == App-Domain,
      `keycloak-data` persistent, Rolle `nauassist-admin` vergeben

Releases entstehen über `v*`-Tags → GitHub Actions (`release.yml`) baut **App** und
**Sidecar** und pusht sie nach GHCR (`:latest` nur bei `v*`-Tags).

## Projektstruktur

```
src/
├─ Backend/         .NET 11 API + Agenten (Vertical Slice unter Features/)
├─ Backend.Tests/   xUnit-Tests
├─ frontend/        React + Vite + Tailwind (PWA)
└─ sidecar/         WhatsApp-Sidecar (Node + Fastify + Baileys)
keycloak/           Realm-Import für den Auth-Modus
docs/               Deployment (COOLIFY.md) + Design-Specs
Dockerfile          Multi-Stage-Build (Frontend + Backend, inkl. Tests)
docker-compose.yml  Kern-App + opt-in-Profile (whatsapp, auth)
```

## Tests & CI

GitHub Actions baut und testet bei jedem Push; **Trivy** (Container-Scan) und
**npm audit** laufen pro Build und wöchentlich. Images gehen nach GHCR.

## Hinweise

Persönliches, selbst gehostetes Projekt — kein expliziter Open-Source-Lizenz-Header
(„all rights reserved"). Die WhatsApp-Anbindung ist inoffiziell (siehe oben).
