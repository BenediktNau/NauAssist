# NauAssist

Persönlicher, selbst gehosteter KI-Assistent für Kalender, Mail und Web – als installierbare PWA.
Ein .NET-Container liefert API und Frontend, die Daten liegen in einer SQLite-Datei.

![Chat mit Kalender](docs/screenshots/desktop-chat.png)

| Mail | Watcher |
|---|---|
| ![Mail](docs/screenshots/desktop-mail.png) | ![Watcher](docs/screenshots/desktop-watchers.png) |

<p>
  <img src="docs/screenshots/mobile-chat.png" alt="Chat (mobil)" width="230">
  <img src="docs/screenshots/mobile-calendar.png" alt="Kalender (mobil)" width="230">
  <img src="docs/screenshots/mobile-watchers.png" alt="Watcher (mobil)" width="230">
</p>

## Was es kann

- **Chat-Agent:** Termine anlegen, ändern, löschen und freie Zeiten finden – in Google Calendar
  oder CalDAV (z. B. Mailcow/SOGo). Eigene Planungsregeln wie „keine Termine vor 9 Uhr“.
- **Mail:** Voller Mail-Client für beliebig viele IMAP-Postfächer, getrennt oder gemeinsam: Ordner,
  Suche, Schreiben, Weiterleiten, geplantes Senden, Rückgängig. Beim Antworten liegt sofort ein
  Vorschlag im Entwurf, und der Schnellchat kennt die offene Mail. Bei „Schreibe eine Mail an …“ sucht Nau
  die Adresse in den bisherigen Mails. Gesendet wird nur auf Klick. Newsletter
  lassen sich mit einem Klick abbestellen, in der Mail oder über eine Auswahl im Chat.
  Outlook- und Microsoft-365-Postfächer verbindet man über „Mit Microsoft anmelden“. Dafür trägt der Admin
  NauAssist einmal bei Microsoft ein; die Anleitung steht unter Einstellungen → E-Mail.
- **Terminvorschläge:** Liest E-Mail (IMAP) und WhatsApp auf Terminanfragen, schlägt freie Zeiten vor
  und schreibt einen Antwortentwurf. Vorher schlägt Nau in Kalender, freigegebenen Chats und Mails nach,
  ob es um etwas geht, das schon feststeht. Bestätigte Termine trägst du mit einem Klick ein.
  Vorschläge stehen gestrichelt im Kalender und melden sich als Hinweis in der App.
- **Chat-Suche:** Findet Absprachen in deinen WhatsApp-Chats („Wann war der Arzttermin?“).
- **Fotos:** Liest Fotos, die du im Chat mitschickst, und auf Nachfrage Fotos aus freigegebenen
  WhatsApp-Chats. Braucht ein Sprachmodell, das Bilder versteht.
- **Web:** Sucht im Internet (DuckDuckGo, ohne API-Key) und liest Webseiten.
- **Watcher:** Aufträge im Hintergrund, im Chat angelegt – Beobachtungen („sag mir, wenn …“) und
  Briefings zu fester Uhrzeit („informiere mich jeden Morgen um 7 über …“).
- **Mail-Assistent:** Meldet wichtige unbeantwortete Mails, sucht und sortiert im Chat und führt
  Mail-Regeln aus. Automatisch weitergeleitet wird nur per Regel, die du selbst bestätigt hast. Löschen nur nach Freigabe und immer in den Papierkorb.
- **Push:** Web-Push aufs Handy, optional Pushover.
- **Sprachmodell pro Nutzer:** Ollama, ChatGPT oder Claude mit eigenem Key.

## Installation

Voraussetzung: Docker mit Compose. Für PWA-Installation und Push braucht es HTTPS über einen
Reverse-Proxy.

```bash
git clone https://github.com/BenediktNau/NauAssist.git
cd NauAssist
cp .env.example .env
docker compose up -d
```

Die App läuft auf http://localhost:8080 und führt beim ersten Start durch die Einrichtung
(Sprachmodell, Kalender, Mail).

- **Kein Login im Standardbetrieb:** Der Port ist deshalb nur an `127.0.0.1` gebunden. Für Zugriff
  aus dem Netz die Anmeldung aktivieren oder einen geschützten Reverse-Proxy davorsetzen.
- **`/app/data` sichern:** Dort liegen Datenbank, Push-Schlüssel und unter `keys/` der Schlüssel
  für gespeicherte Zugangsdaten. Ohne das Volume ist nach jedem Update alles weg.

## Optionale Funktionen

| Funktion | Einschalten |
|---|---|
| Mail-Assistent (Regeln, „Zu beantworten“, Hinweise; der Mail-Client läuft auch ohne) | `MAIL_ASSISTANT_ENABLED=true` in der `.env` |
| WhatsApp | Compose-Profil `whatsapp`, siehe `.env.example` |
| Watcher | `AutonomousAgent__WatchJobs__Enabled=true` in der Umgebung des Containers |
| Anmeldung, mehrere Nutzer | Compose-Profil `auth` (Keycloak), siehe [docs/COOLIFY.md](docs/COOLIFY.md) |
| PostgreSQL statt SQLite | `DB_PROVIDER` und `DB_CONNECTION_STRING` in der `.env` |
| Interne Server (z. B. Ollama im LAN) | `TRUSTED_HOST_0=hostname` in der `.env` |

Freigegeben sind alle Einzelchats, Gruppen schaltest du einzeln ein, Ausnahmen liest der Agent nie.
Gekoppelt wird per QR-Code oder, wenn WhatsApp auf demselben Handy läuft, per Kopplungscode.
WhatsApp läuft über die inoffizielle Bibliothek Baileys. Das verstößt gegen die
Nutzungsbedingungen von WhatsApp und kann zur Sperrung führen – nimm eine Zweitnummer.

Deployment hinter Coolify oder Traefik: [docs/COOLIFY.md](docs/COOLIFY.md).

## Entwicklung

Voraussetzung: .NET 11 SDK und Node 26.

```bash
dotnet run --project src/Backend
```

```bash
cd src/frontend && npm install && npm run dev
```

```bash
dotnet test src/Backend.Tests
```

Schemaänderungen brauchen je eine EF-Core-Migration für SQLite und PostgreSQL unter
`src/Backend/Features/Infrastructure/Persistence/EfMigrations/`. Der WhatsApp-Sidecar hat eine
eigene Anleitung in `src/sidecar/README.md`.

Persönliches Projekt ohne Open-Source-Lizenz.
