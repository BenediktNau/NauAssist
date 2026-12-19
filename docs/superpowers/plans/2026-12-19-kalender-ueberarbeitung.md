# Plan: Kalender-Überarbeitung

Design: `docs/superpowers/specs/2026-12-19-kalender-ueberarbeitung-design.md`

## Backend
1. Modell: `TagSource` (None/Ai/User); `CalendarEvent` + `Category`, `CategorySource`,
   `IsImportant`, `ImportanceSource`; `NewEvent`/`EventUpdate` mit optionalen Feldern.
2. `EventCategoryStore` (user_settings `calendar.categories`, JSON: Name, ColorIndex, Hint).
3. CalDAV: CATEGORIES/PRIORITY/X-NAUASSIST-*-SOURCE lesen und schreiben, Overrides erben vom
   Master, fremde Kategorien bleiben. Tests im Fake-CalDAV-Server.
4. Endpunkte: DTOs erweitern; `GET/PUT /api/calendar/categories`,
   `POST /api/calendar/categories/suggest`, `POST /api/calendar/categorize`.
5. `EventCategorizer` (LLM-Batch → JSON), `CategorizationQueue` (neu angelegte Termine),
   `CategorizationScheduler` (BackgroundService, Queue + 30-min-Durchgang pro Nutzer).
6. CreateEvent-Pfad: ohne manuelle Kategorie → Queue.

## Frontend
7. Live-Punkte entfernen (ChatBubble, ThinkingTerminal, Jetzt-Linie, „●“-Texte).
8. API-Typen + Queries für Kategorien; `eventColors` nach Kategorie, Grau ohne, Wichtig betont.
9. `EventEditor` (Dialog/Sheet) für Anlegen/Bearbeiten/Löschen inkl. Serien-Abfrage;
   `NewEventModal` nutzt ihn; Popover mit Bearbeiten/Löschen; „+ Termin“; Klick/Ziehen in
   Tag/Woche, Klick in Monat.
10. Desktop: ziehbarer Trenner Chat/Kalender (localStorage), Raster füllt die Höhe.
11. Agenda-Ansicht „Demnächst“ (mobil Standard, Desktop wählbar).
12. Einstellungen: Kategorien verwalten + „Kategorien vorschlagen“; Kalender-Knopf
    „Termine einfärben“.

## Abschluss
13. `dotnet test`, `npm run build`, `npm run lint`; PR, Merge (Deploy via CI), Obsidian-Doku.
