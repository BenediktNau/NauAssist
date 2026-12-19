# Chat-Laufstatus: Anzeige, Verbindungsabbrüche, Fehler

## Warum

Benedikt nutzt NauAssist vor allem am Handy. Heute passiert Folgendes:

- Schreibt Nau zuerst einen Satz („Ich prüfe kurz …“) und startet danach ein Werkzeug, verschwindet die Ladeanzeige. Die Eingabe bleibt trotzdem gesperrt. Man sieht nicht, dass noch gearbeitet wird.
- Der Ladebalken läuft auf 100 % und beginnt dann von vorn. Das wirkt wie ein Fortschritt, den es nicht gibt.
- Reißt die Verbindung ab, etwa durch das Sperren des Handys, einen Proxy-Timeout oder ein Funkloch, passiert eines von zwei Dingen:
  - Die Eingabe bleibt für immer gesperrt.
  - Der Lauf wird serverseitig abgebrochen, und der angefangene Text geht verloren.
- Fehler erscheinen roh, zum Beispiel „SSE-Open fehlgeschlagen: HTTP 429“.

## Ziele

1. Man sieht immer, dass Nau arbeitet, was gerade passiert und wie lange schon.
2. Ein Verbindungsabbruch stoppt Nau nicht. Der Server arbeitet weiter und speichert die Antwort. Die App verbindet sich neu und zeigt den Stand (Entscheidung A).
3. Die Eingabe hängt nie fest. Man kann einen Lauf jederzeit stoppen.
4. Fehler stehen verständlich an der betroffenen Antwort. Ein Knopf „Erneut senden“ wiederholt die Nachricht.

**Nicht-Ziele:**
- Kein Echtzeit-Abgleich über mehrere Geräte. Ein zweites Gerät sieht den laufenden Lauf nur, wenn es neu verbindet.
- Keine Warteschlange für mehrere Nachrichten.

## Entscheidungen

Mit Benedikt abgestimmt:
- Statusanzeige statt Ladebalken.
- Lebenszeichen vom Server und eine Wachhund-Zeit im Client.
- Stopp-Knopf.
- Fehler direkt an der Antwort, mit „Erneut senden“.
- Variante A: Der Lauf überlebt einen Verbindungsabbruch.

Meine Festlegungen:
- **Ein Lauf pro Nutzer.** Eine `ChatRunRegistry` (Singleton) hält den aktiven Lauf je Nutzer-ID. Der Lauf läuft in einem eigenen DI-Scope mit gesetztem Nutzerkontext, nach dem Muster des `CategorizationScheduler`. Er hängt am Lebenszyklus der App und nicht am HTTP-Request.
- **Puffer und Abonnenten.** Der Lauf sammelt alle Ereignisse. Jeder Abonnent bekommt zuerst alles bisher Gesammelte und danach live die neuen Ereignisse. Nach dem Laufende bleibt der Lauf noch 2 Minuten abrufbar und wird dann verworfen.
- **Endpunkte:**
  - `POST /api/chat`: startet einen Lauf und streamt ihn. Läuft schon einer, gibt es 409 mit `code: "run_active"`. Der Client verbindet sich dann mit dem laufenden Lauf.
  - `GET /api/chat/stream`: Ist ein Lauf aktiv oder gerade beendet, wird er gestreamt. Sonst kommt 204.
  - `POST /api/chat/cancel`: bricht den aktiven Lauf ab.
- **Lebenszeichen.** Ist 15 Sekunden lang kein Ereignis gekommen, schickt der Chat-Stream `event: ping`. Ein reiner Kommentar reicht nicht, weil der Client Kommentare nicht meldet.
- **Speichern trotz Abbruch.** Bei einem Abbruch (Stopp oder Herunterfahren) wird der Teiltext mit `CancellationToken.None` als unvollständig gespeichert. Danach folgt `error` mit `code: "cancelled"`.
- **Fehlercodes in `error`.** Es gibt `cancelled`, `agent` (Meldung des Agenten) und `internal` (unerwartete Ausnahme, mit allgemeinem Text statt Stacktrace).
- **Wachhund im Client:**
  - Kommt 45 Sekunden lang gar nichts an, auch kein Ping, verbindet der Client neu über `GET /api/chat/stream`.
  - Wird die App nach mehr als 15 Sekunden Stille wieder sichtbar, verbindet er sofort neu.
  - Liefert der Neuverbindungsversuch 204, ist der Lauf vorbei. Dann lädt der Client den Verlauf neu, und die gespeicherte Antwort erscheint.
  - Schlägt die Neuverbindung zweimal fehl, zeigt er „Verbindung verloren“, und die Eingabe wird frei.
- **Beim Öffnen der App** fragt der Client einmal `GET /api/chat/stream` ab, damit ein noch laufender Lauf sichtbar wird.
- **Statuszeile statt Balken.** Ein pulsierender Punkt, dazu der Schritt („Denkt nach“, „Schreibt“ oder der Werkzeugname auf Deutsch, auch für die Mail-Werkzeuge) und die Laufzeit in Sekunden. Ab 60 Sekunden erscheint der Zusatz „dauert länger als üblich“. Die Zeile steht unter dem schon gestreamten Text, solange der Lauf aktiv ist. Den Punkt animiert eine CSS-Animation im bestehenden `nau-`-Stil.
- **Stopp-Knopf.** Während eines Laufs wird der Senden-Knopf zum Stopp-Knopf. Er ruft `POST /api/chat/cancel` auf.
- **Fehler an der Antwort.** Die betroffene Antwort bekommt unter dem Teiltext eine Fehlerzeile und den Knopf „Erneut senden“.
  - „Abgebrochen.“ (Stopp)
  - „Zu viele Anfragen – bitte kurz warten.“ (429)
  - „Verbindung verloren – die Antwort erscheint, sobald sie fertig ist.“
  - Die Meldung des Agenten
  - „Interner Fehler.“

  Gespeicherte unvollständige Antworten im Verlauf behalten ihre Markierung. Die Markierung heißt künftig „Abgebrochen“.

## Für die Umsetzung offen

- Komponentenschnitt im Frontend.
- Ob der Einstiegs-Abruf in `useChat` oder in einem eigenen Hook sitzt.
