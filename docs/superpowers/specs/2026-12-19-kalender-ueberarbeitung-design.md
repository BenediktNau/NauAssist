# Kalender-Überarbeitung: Bearbeiten, Übersicht, KI-Einfärbung

Stand: 2026-12-19 · Status: Entwurf zur Freigabe

## Warum

Benedikt zieht von Google Kalender weg. Termine liegen künftig in **Mailcow (CalDAV)**, und
NauAssist soll der Kalender sein, den er hauptsächlich benutzt. Heute kann die Kalender-Oberfläche
nur anzeigen (Bearbeiten geht nur über Chat bzw. die Slash-Command-Modals), alle Termine sehen
ähnlich aus (Farbe = Hash über den Titel), wichtige Termine gehen unter, der Kalender neben dem
Chat ist auf dem Desktop zu klein und gedrängt, und mobil ist ein Raster ohnehin nicht das, was er
sehen will.

Erfolg heißt: Er legt Termine in NauAssist an und ändert sie dort, erkennt auf einen Blick, was
was ist und was wichtig ist, und sieht am Handy sofort, was als Nächstes kommt.

## Ziele

1. **Termine anlegen, bearbeiten, löschen direkt im Kalender** (Desktop und mobil).
2. **Übersichtliche Ansicht:** Farbe nach Kategorie, wichtige Termine stechen heraus; Desktop-
   Kalender neben dem Chat größer und nicht gedrängt; mobil standardmäßig eine Liste
   „Demnächst“.
3. **KI-Einordnung:** Die KI ordnet Termine Kategorien zu (→ Farbe) und erkennt die seltenen
   wichtigen Termine anhand von Hinweisen im Termin.

## Nicht-Ziele

- Kategorien/Wichtigkeit für **Google**-Konten. Google behält die heutige Färbung (Titel-Hash),
  die Bearbeiten-Funktionen (Ziel 1) und die neue Ansicht (Ziel 2) gelten aber für beide Anbieter.
- Einladungen/Teilnehmer, Erinnerungen (VALARM), mehrere Kalender pro Konto.
- Umbau des Chat-Agenten. Er profitiert nur indirekt (seine angelegten Termine werden ebenfalls
  eingeordnet).

## Anti-Ziele (wäre ein Fehlschlag, auch wenn es technisch läuft)

- „Wichtig“ wird inflationär vergeben – dann sticht nichts mehr heraus.
- Die KI überschreibt eine Kategorie, die Benedikt selbst gesetzt hat (in NauAssist oder SOGo).
- Farben wechseln ständig (neue Kategorien, Umfärbungen) – man lernt sie nie.
- Das Einordnen zerstört Termindaten in Mailcow (verlorene Felder, kaputte Serien, ETag-Konflikte
  überschrieben).
- AI-Look im Design (siehe Design-Vorgaben unten).

## Entschiedene Punkte (mit Benedikt geklärt)

- **Speicher:** Mailcow/CalDAV ist künftig der Ort der Wahrheit.
- **Ansatz A – Kategorie und Wichtigkeit liegen im Termin selbst** (iCal `CATEGORIES`,
  `PRIORITY`). Verworfen: B (NauAssist-DB, verknüpft über Event-ID – nur NauAssist sieht es, ID
  hängt am CalDAV-Href, zwei Datenquellen) und „bei jeder Anzeige neu einordnen“ (langsam,
  flackernd).
- **Wichtigkeit** schätzt die KI anhand von Hinweisen ein; sie kommt selten vor. Er setzt sie nicht
  routinemäßig selbst (Überschreiben im Formular bleibt möglich).
- **Wann die KI läuft:** automatisch (neue Termine sofort, Hintergrund-Durchgang für extern
  angelegte) **plus** Knopf „Termine einfärben“ für einen Zeitraum. (Vorschlag, dem nicht
  widersprochen wurde.)
- **Kategorien:** feste Liste mit fester Farbe je Kategorie, einmalig von der KI aus den
  vorhandenen Terminen vorgeschlagen, von ihm bestätigt/angepasst; danach ordnet die KI nur zu.
- **Desktop:** Kalender neben dem Chat deutlich größer, volle Höhe.
- **Mobil:** Standard ist eine Liste der kommenden Termine ohne leere Tage/Stunden. Raster nur
  noch als Planungshilfe.
- **Reihenfolge:** 1 Bearbeiten → 2 Ansicht → 3 KI. Jeder Teil ist einzeln auslieferbar (eigener PR).

## Heutiger Stand (relevant)

- Backend: `ICalendarProvider` mit Get/Create/Update/Delete; `CalendarProviderResolver` wählt pro
  Aufruf Google oder CalDAV. `CalDavCalendarProvider` lädt iCal per Ical.Net, schreibt per PUT mit
  ETag. IDs: Href bzw. `href#RECURRENCE-ID`. Endpunkte `POST/PATCH/DELETE /api/calendar/events`
  inkl. `scope=instance|series`.
- `CalendarEvent`/`NewEvent`/`EventUpdate` kennen kein Feld für Kategorie/Priorität.
- Frontend: `CalendarBoard` (Varianten `full` / `compact`), Tag/Woche/Monat/Jahr, `EventPopover`
  nur lesend. `NewEventModal`, `MoveEventsModal`, `DeleteEventsModal` existieren als
  Slash-Command-Modals im Chat. Farben in `eventColors.ts` (Titel-Hash, 7 Farben).
- Desktop-Chat: rechte Spalte fest `w-[560px] xl:w-[620px]`, Woche mit `rowHeight` 30 px.
- LLM: `ILlmClient` pro Nutzer (`ILlmClientFactory`), JSON-Antworten wie in `IntentClassifier`.
- Hintergrund-Jobs: Muster `AutonomousAgentScheduler`/`WatchJobScheduler` (BackgroundService,
  pro Nutzer eigener DI-Scope mit gesetztem Nutzerkontext).

## Teil 1 – Termine anlegen und bearbeiten

**Einstiege**
- Button „+ Termin“ im Kalenderkopf (Desktop und mobil).
- Klick bzw. Ziehen auf freie Fläche in Tag-/Wochenansicht → „Neuer Termin“ mit dieser Zeit
  (Klick = 1 h ab der angeklickten Viertelstunde; Ziehen = gezogener Bereich).
  Klick auf einen Tag in der Monatsansicht → Ganztag bzw. 9:00 vorgeschlagen (Builder-Entscheidung).
- Klick auf einen Termin → Popover wie heute, ergänzt um **Bearbeiten** und **Löschen**.
  Hover-Popover bleibt lesend.

**Editor** (ein gemeinsames `EventEditor`, ersetzt die Logik in `NewEventModal`; der
`/termin`-Command nutzt ihn ebenfalls)
- Felder: Titel, Ganztag, Start, Ende, Ort, Beschreibung, **Kategorie** (Auswahl aus der Liste,
  „automatisch“ als Standard), **Wichtig** (dreistufig: automatisch / wichtig / nicht wichtig).
  Kategorie/Wichtig nur sichtbar bei CalDAV.
- Desktop: Dialog. Mobil: Vollbild-Sheet; darunter eine kleine Tagesvorschau des gewählten Tages
  (belegte Zeiten), damit man freie Zeiten sieht.
- Serien: Beim Speichern/Löschen einer Serien-Instanz Abfrage „Nur dieser Termin / Ganze Serie“
  (Backend kann das schon). **Anlegen von Serien ist nicht Teil** (siehe offene Punkte).
- Nach Speichern: Kalender-Queries invalidieren; Fehler (409 nicht verbunden, 404/412 Konflikt)
  verständlich anzeigen, bei Konflikt „Termin wurde inzwischen geändert – neu laden“.

**Backend**
- `CalendarEvent` bekommt `Category` (string?) und `IsImportant` (bool) sowie
  `CategorySource`/`ImportanceSource` (`none|ai|user`), `NewEvent`/`EventUpdate` entsprechend
  optionale Felder; DTOs und `api/calendar.ts` erweitert.
- Google-Provider ignoriert die Felder (liefert null/false).

## Teil 2 – Ansicht

**Farben (`eventColors.ts`)**
- Farbe = Farbe der Kategorie aus den Nutzereinstellungen. Palette mit 8–10 klar unterscheidbaren
  Farben (dunkles Theme, gut lesbar), jede Kategorie bekommt eine feste Palette-Position.
- Ohne Kategorie: neutrales Grau (macht sichtbar, was noch nicht eingeordnet ist).
- Google-Konten: weiter Titel-Hash.
- **Wichtig:** volle, kräftige Farbe, fette Schrift, „!“-Marker; normale Termine etwas gedämpfter,
  damit der Kontrast entsteht. Gilt in allen Ansichten, Popover und Liste.

**Desktop, Kalender neben dem Chat (`ChatView`)**
- Spaltenbreite per ziehbarem Trenner, Standard ca. 50/50, Grenzen z. B. 420 px bis 65 %,
  in `localStorage` gemerkt.
- Woche/Tag füllen die verfügbare Höhe: `rowHeight` aus Containerhöhe ÷ Stundenanzahl
  (ResizeObserver), mit Minimum (z. B. 28 px) – darunter scrollt das Raster.
- Termin-Blöcke: Titel bis zu 2 Zeilen, Uhrzeit wenn Platz; Vorschlags-Ghosts lesbar.
- Die „Heute“-Karte unter dem Raster entfällt im Compact-Modus oder wandert nach oben
  (Builder-Entscheidung, Hauptsache: keine Leerfläche).

**Mobil, Kalender-Tab**
- Neue **Ansicht „Demnächst“** (Agenda) als Standard: ab jetzt die nächsten ~30 Tage, nach Tagen
  gruppiert („Heute“, „Morgen“, „Mo 22.12.“), leere Tage weggelassen; laufender/nächster Termin
  hervorgehoben; Endlos-Nachladen beim Scrollen.
- Umschalter Demnächst / Tag / Woche / Monat bleibt (Raster für die Planung).
- Desktop-Kalenderseite (`full`) bekommt „Demnächst“ ebenfalls als wählbare Ansicht.

**Design-Vorgaben** (bestehende Vorgaben im Projekt): keine „01 ——— LABEL“-Eyebrows
(`SectionHead` nutzen), Auswahl ohne linke Randleiste, gleiche Animationen mobil/desktop,
anbieterneutrale Texte („Dein Kalender“).

## Teil 3 – KI-Einordnung

**Speicherung im Termin (CalDAV)**
- `CATEGORIES`: NauAssist liest/schreibt **eine** Kategorie aus der eigenen Liste. Weitere
  vorhandene Kategorien im Termin bleiben unangetastet erhalten.
  Gelesen wird: erste Kategorie im Termin, die in der Nutzerliste vorkommt (Groß/klein egal).
- `PRIORITY`: wichtig = `1`; nicht wichtig = Eigenschaft entfernt (bzw. unverändert, wenn sie
  vorher ≠ 1 war und die KI „nicht wichtig“ sagt).
- Herkunft: `X-NAUASSIST-CATEGORY-SOURCE:ai|user` und `X-NAUASSIST-PRIORITY-SOURCE:ai|user`.
  Eine Kategorie/Priorität **ohne** Herkunftsmarker gilt als vom Nutzer gesetzt (z. B. in SOGo) und
  wird nie automatisch überschrieben. Setzt der Nutzer in NauAssist etwas, wird `user` geschrieben.
- Serien: eingeordnet wird der Master; Instanzen erben. Ausnahmen (Overrides) erben vom Master,
  sofern sie nichts Eigenes haben.
- Schreiben per PUT mit ETag; bei 412 überspringen, nächster Durchgang versucht es erneut. Alle
  übrigen iCal-Felder bleiben byte-nah erhalten (nur die genannten Properties ändern).

**Kategorien-Liste (Einstellungen)**
- Pro Nutzer in der NauAssist-DB: Name, Farbe (Palette-Index), Reihenfolge, optional kurze
  Beschreibung als Hinweis für die KI (z. B. „Sport – Training, Wettkämpfe“).
- Einrichten: Button „Kategorien vorschlagen“ → KI liest Titel/Ort der letzten ~90 und nächsten
  ~60 Tage und schlägt 5–8 Kategorien vor; Nutzer bearbeitet und speichert. Danach erfindet die
  KI keine neuen.
- Umbenennen einer Kategorie benennt sie in den Terminen nicht automatisch um (Folge: Termine
  gelten als „ohne Kategorie“ und werden beim nächsten Lauf neu eingeordnet, sofern KI-Herkunft).
  Builder darf das verbessern, muss aber nicht.

**Einordnung**
- `EventCategorizer`: Batch von bis zu ~20 Terminen pro LLM-Aufruf (Titel, Zeit, Ort,
  gekürzte Beschreibung) + Kategorienliste → JSON `[{id, category|null, important}]`.
  Prompt: „wichtig“ ist die Ausnahme, im Zweifel nein; Beispiele für Hinweise (Arzt, Prüfung,
  Deadline, Behörde, Vorstellungsgespräch, „wichtig“/„!“ im Titel, externe Gesprächspartner).
  Unbekannte Kategorie in der Antwort → ignorieren.
- Kandidaten: Termine ohne Kategorie aus der Liste bzw. mit `ai`-Herkunft nur beim Knopf-Lauf.
  Wichtigkeit wird nur bewertet, wenn die Herkunft nicht `user` ist.
- **Sofort beim Anlegen:** Termine, die über NauAssist (Editor oder Chat-Agent) ohne manuelle
  Wahl angelegt werden, kommen in eine In-Memory-Queue; ein Hintergrunddienst ordnet sie innerhalb
  von Sekunden ein. Das Anlegen selbst wartet nicht auf das LLM.
- **Hintergrund-Durchgang:** `CategorizationScheduler` (BackgroundService, Muster wie die
  bestehenden Scheduler), z. B. alle 30 min, pro Nutzer mit CalDAV + LLM + Kategorienliste,
  Zeitraum heute −7 bis +60 Tage, nur Kandidaten.
- **Knopf „Termine einfärben“** im Kalender (Zeitraum = angezeigter Zeitraum, optional
  „KI-Einordnungen neu bewerten“): `POST /api/calendar/categorize {from,to,reevaluateAi}`;
  läuft im Hintergrund, Frontend zeigt Fortschritt/Ende (Polling oder bestehender SSE-Kanal,
  Builder-Entscheidung) und lädt danach neu.
- Ohne LLM-Konfiguration oder ohne Kategorienliste: kein Lauf, Knopf zeigt einen Hinweis.
- Jeder Lauf ins `audit_log` (Anzahl eingeordnet / übersprungen / Fehler).

## Nachtrag (Benedikt, 2026-12-19)

- Die gelben „Live“-Punkte (z. B. vor „NAU · 01:36“ im Chat, pulsierender Punkt im
  Denk-Indikator, „●“ vor „VERBUNDEN“, Punkt an der Jetzt-Linie) wirken nach AI-Look und kommen
  **überall** weg.
- Danach: PR, Deploy (Merge → CI rollt aus), PC herunterfahren. Keine weitere Rückfragerunde;
  offene Punkte entscheidet Claude und vermerkt sie hier.

## Von Claude entschiedene Punkte (bitte beim Lesen prüfen)

- **Kein Anlegen von Serien** im Editor (Wiederholung bleibt SOGo/Handy vorbehalten); bestehende
  Serien lassen sich bearbeiten/löschen (Instanz oder Serie).
- Kategorienliste liegt als JSON in `user_settings` (`calendar.categories`) in einer eigenen
  Klasse `EventCategoryStore` – kein Umbau von `IAppSettingsRepository`.
- `PRIORITY` 1–4 gilt als wichtig (RFC 5545 „hoch“), NauAssist schreibt `1`.
- Fortschritt des Knopfs: Der Knopf-Lauf läuft synchron im Request (Batches, Zeitraum = sichtbare
  Ansicht, gedeckelt auf 200 Termine) und liefert die Zählung zurück – kein Polling/SSE nötig.
- „Demnächst“ zeigt fest 30 Tage mit Knopf „Weitere 30 Tage“.
- Monatsansicht: Klick auf einen Tag springt weiter in die Woche (wie bisher); Anlegen dort über „+ Termin“.
- Handy: Tippen auf einen Termin öffnet direkt den Editor (kein Popover); kein Ziehen zum Anlegen (würde Scrollen blockieren), nur Tippen.

## Offene Punkte für den Builder (bewusst nicht entschieden)

- Genaues Palette-Design, Agenda-Layout im Detail, Trenner-Optik – im bestehenden Stil.
- Polling vs. SSE für den Knopf-Fortschritt.
- Ob „Demnächst“ beim Scrollen nachlädt oder fest 30 Tage zeigt.

## Tests

- Backend: CalDAV-Roundtrip-Tests für CATEGORIES/PRIORITY/X-Marker (fremde Kategorien und Felder
  bleiben erhalten, Serien, Overrides, 412), Kandidatenauswahl (user-Herkunft unantastbar),
  Categorizer mit Fake-LLM (ungültige/unbekannte Antworten), Endpunkt-Tests.
- Frontend: vorhandene Test-Konventionen; mindestens Farbzuordnung, Editor-Validierung,
  Agenda-Gruppierung.
