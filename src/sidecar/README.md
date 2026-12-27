# nauassist-wa — WhatsApp-Sidecar (Baileys)

Hält die persistente WhatsApp-Web-Session ([Baileys](https://github.com/WhiskeySockets/Baileys)),
speichert Text-Nachrichten befristet in SQLite und bietet dem .NET-Backend eine
schmale HTTP-API. Das Backend pollt neue Nachrichten im 20-min-Tick (`WhatsAppObserver`),
durchsucht freigegebene Chats (`WhatsAppChatSearch`) und sendet Antworten (`WhatsAppSender`).

Durchsuchbar sind Texte, Bildunterschriften und Fotos (gespeichert wird nur der Verweis, geladen erst beim Abruf): alles seit dem Verbinden und der jüngste
Verlauf, den das Handy beim Pairing mitschickt. Der Verlauf geht nicht an den Agenten-Poll.

> ⚠️ Inoffizielle WhatsApp-Web-Anbindung (ToS). Die genutzte Nummer kann gesperrt
> werden — **Zweitnummer** verwenden, nicht die private Hauptnummer.

## Umgebungsvariablen

| Variable | Default | Bedeutung |
| --- | --- | --- |
| `PORT` | `3000` | HTTP-Port |
| `DATA_DIR` | `/data` | Volume: `sessions/<id>/` (Auth-State) + `buffer.db` |
| `SIDECAR_TOKEN` | _(leer)_ | Bearer-Token. **Pflicht** — ohne Token startet der Sidecar nicht |
| `ALLOW_INSECURE_NO_AUTH` | `false` | `true` erlaubt den Start ohne Token (nur lokale Entwicklung!) |
| `MAX_BUFFER_ROWS` | `50000` | Obergrenze gespeicherter Nachrichten (alle Sessions zusammen) |
| `RETENTION_DAYS` | `90` | Ältere Nachrichten werden gelöscht — so weit reicht die Suche zurück |
| `LOG_LEVEL` | `info` | pino-Loglevel |

## HTTP-API

Alle Routen außer `/health` erwarten `Authorization: Bearer <SIDECAR_TOKEN>`.
Session-IDs müssen `^[A-Za-z0-9_-]{1,64}$` entsprechen (sie werden als Verzeichnisname
genutzt) — alles andere wird mit `400 invalid_session_id` abgelehnt.

| Methode & Pfad | Zweck |
| --- | --- |
| `POST /sessions` `{ sessionId? }` | Session starten/renutzen → `{ sessionId, state }` |
| `GET /sessions/:id` | Status während der Kopplung → `{ state, qr?, phone?, pairingCode?, pairingPhone?, linking }` |
| `POST /sessions/:id/pairing-code` `{ phone }` | Code zum Eintippen statt QR → `{ code, phone }` |
| `GET /sessions/:id/chats` | Chats und Gruppen für die Auswahl → `[{ chatId, name, aliases }]` |
| `GET /sessions/:id/messages?since=&limit=` | Gepufferte Nachrichten → `{ messages, cursor }`; `chatAliases` je Nachricht = alle Kennungen des Chats |
| `POST /sessions/:id/search` `{ chatIds, allDirect?, excludeIds?, terms?, chat?, photosOnly?, from?, to?, limit? }` | Suche in den angegebenen Chats (`allDirect`: dazu alle Einzelchats, `excludeIds` geht vor), neueste zuerst → `{ messages, truncated, chats, oldestTs }` |
| `POST /sessions/:id/photos/:seq` `{ chatIds, allDirect?, excludeIds? }` | Lädt ein Foto aus einem freigegebenen Chat (`seq` und `photo: true` stehen im Suchtreffer) → Bilddaten |
| `POST /sessions/:id/send` `{ chatId, text }` | Antwort senden → `{ ok }` |
| `DELETE /sessions/:id` | Logout, Auth-State und gespeicherte Nachrichten löschen |
| `GET /health` | `200 "ok"` |

`state` ∈ `pairing` · `connected` · `loggedOut` · `disconnected`. `qr` ist eine
Data-URL (PNG) zum direkten Anzeigen.

## Lokal entwickeln

```bash
npm install
SIDECAR_TOKEN=dev DATA_DIR=./data npm run dev

# Session starten + QR holen
curl -s localhost:3000/sessions -H 'Authorization: Bearer dev' -X POST -d '{}'
curl -s localhost:3000/sessions/<id> -H 'Authorization: Bearer dev' | jq -r .qr
# Data-URL in den Browser kopieren, mit dem Handy scannen.
```

## Docker

```bash
docker build -t nauassist-wa .
docker run --rm -p 3000:3000 -v wa:/data -e SIDECAR_TOKEN=secret nauassist-wa
```

Im Gesamt-Setup wird der Container über das docker-compose-Profil `whatsapp`
gestartet (siehe Repo-Root `docker-compose.yml`).
