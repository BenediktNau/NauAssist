using System.Text.Json;
using Microsoft.Extensions.Options;
using NauAssist.Backend.Features.Agent;
using NauAssist.Backend.Features.Infrastructure.Time;
using NauAssist.Backend.Features.Web;

namespace NauAssist.Backend.Features.WatchJobs.Tools;

/// <summary>
/// Lässt den Chat-Agenten aus dem Gespräch einen persistenten Hintergrund-Watcher anlegen
/// (das „selbstgeschriebene Tool"). Erzwingt die Kadenz-Untergrenze und die Obergrenze
/// aktiver Jobs pro User. Vorbild: <c>LookupFreeSlotsTool</c>.
/// </summary>
public sealed class CreateWatchJobTool : ITool
{
    public string Name => "create_watch_job";

    public string Description =>
        "Legt einen dauerhaft laufenden Hintergrund-Beobachter (Watch-Job) an. Zwei Arten: " +
        "kind='web_availability' prüft regelmäßig eine Ja/Nein-Frage (z.B. Produkt wieder bestellbar) und meldet sich nur bei einem Treffer. " +
        "kind='briefing' fasst regelmäßig zusammen, was es zu einem Thema Neues gibt (z.B. tägliche Tech-/Security-News), und meldet sich bei jedem Lauf. " +
        "Nennt der User eine Uhrzeit oder Tageszeit ('morgens', 'um 7'), setze schedule.dailyAt. Meldungen kommen per Push und als Chat-Nachricht. " +
        "Der Job läuft entkoppelt vom Chat — nach dem Anlegen kurz bestätigen; der User kann normal weiterreden.";

    public JsonElement ParameterSchema { get; } = JsonDocument.Parse("""
        {
          "type": "object",
          "properties": {
            "title": { "type": "string", "description": "Kurzer, sprechender Titel des Beobachters" },
            "goal": { "type": "string", "description": "Was beobachtet wird, in einem Satz" },
            "kind": { "type": "string", "enum": ["web_availability", "briefing"], "description": "web_availability = Ja/Nein-Prüfung, meldet nur bei Treffer (Standard). briefing = regelmäßige Zusammenfassung von Neuigkeiten, meldet bei jedem Lauf." },
            "spec": {
              "type": "object",
              "properties": {
                "searchQueries": { "type": "array", "items": { "type": "string" }, "description": "Web-Suchanfragen, mehrquellig" },
                "targetUrls": { "type": "array", "items": { "type": "string" }, "description": "Konkrete URLs, die bei jedem Lauf frisch geladen werden. Für briefing bevorzugt RSS-/Atom-Feeds oder News-Übersichtsseiten, die du sicher kennst — keine geratenen Adressen." },
                "judgeQuestion": { "type": "string", "description": "Präzise Ja/Nein-Frage, die der Prüf-Schritt beantwortet (nur web_availability)" },
                "successCriteria": { "type": "string", "description": "web_availability: wann gilt das Ziel als erfüllt. briefing: was als wichtig zählt (Auswahlkriterien)." }
              }
            },
            "schedule": {
              "type": "object",
              "properties": {
                "intervalSeconds": { "type": "integer", "description": "Prüfintervall in Sekunden. Weglassen = einmal täglich (Standard). Nur setzen, wenn der User ausdrücklich häufiger oder seltener prüfen lassen will." },
                "maxIntervalSeconds": { "type": "integer", "description": "Obergrenze fürs Backoff in Sekunden" },
                "dailyAt": { "type": "string", "description": "Feste Uhrzeit HH:mm (24h, Zeitzone des Users) für genau einen Lauf pro Tag, z.B. 07:00. Setzen, sobald der User eine Uhrzeit oder Tageszeit nennt; intervalSeconds entfällt dann." }
              }
            },
            "notify": {
              "type": "object",
              "properties": {
                "channels": { "type": "array", "items": { "type": "string" }, "description": "Benachrichtigungskanäle: webpush, pushover" },
                "fireOnce": { "type": "boolean", "description": "Nach dem ersten Treffer beenden (true) oder weiterbeobachten (false)" }
              }
            },
            "budget": {
              "type": "object",
              "properties": {
                "maxChecks": { "type": "integer", "description": "Optional: maximale Anzahl Prüfungen" },
                "expiresAt": { "type": "string", "format": "date-time", "description": "Optional: ISO-8601-Ablaufzeitpunkt" }
              }
            }
          },
          "required": ["title", "goal", "spec"]
        }
        """).RootElement;

    private readonly WatchJobRepository _repo;
    private readonly ClockContext _clock;
    private readonly WatchJobOptions _options;

    public CreateWatchJobTool(WatchJobRepository repo, ClockContext clock, IOptions<WatchJobOptions> options)
    {
        _repo = repo;
        _clock = clock;
        _options = options.Value;
    }

    public async Task<JsonElement> ExecuteAsync(JsonElement args, CancellationToken ct)
    {
        var title = GetString(args, "title");
        var goal = GetString(args, "goal");
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(goal))
        {
            return Error("title und goal sind erforderlich.");
        }

        var kindRaw = GetString(args, "kind") ?? "web_availability";
        if (!WatchJobKindExtensions.TryParseWire(kindRaw, out var kind))
        {
            return Error($"Unbekannte kind '{kindRaw}'. Erlaubt: web_availability, briefing.");
        }

        var specEl = GetObject(args, "spec");
        var searchQueries = GetStringArray(specEl, "searchQueries");
        var targetUrls = GetStringArray(specEl, "targetUrls");
        var judgeQuestion = GetString(specEl, "judgeQuestion");
        var successCriteria = GetString(specEl, "successCriteria");

        if (searchQueries.Count == 0 && targetUrls.Count == 0)
        {
            return Error("Mindestens eine searchQuery oder targetUrl ist erforderlich.");
        }

        foreach (var targetUrl in targetUrls)
        {
            if (!SsrfGuard.IsAllowedUrl(targetUrl, out _))
            {
                return Error($"Ungültige targetUrl '{targetUrl}'. Nur absolute http:// oder https:// URLs sind erlaubt.");
            }
        }

        var isBriefing = kind == WatchJobKind.Briefing;
        if (isBriefing)
        {
            // Ein Briefing hat keine Ja/Nein-Frage; die Auswahlkriterien sind optional.
            judgeQuestion = string.IsNullOrWhiteSpace(judgeQuestion) ? goal : judgeQuestion;
            successCriteria ??= "";
        }
        else if (string.IsNullOrWhiteSpace(judgeQuestion) || string.IsNullOrWhiteSpace(successCriteria))
        {
            return Error("spec.judgeQuestion und spec.successCriteria sind erforderlich.");
        }

        var active = await _repo.ListActiveByUserAsync(ct);
        if (active.Count >= _options.MaxActivePerUser)
        {
            return Error($"Limit aktiver Watch-Jobs erreicht ({_options.MaxActivePerUser}). Bitte zuerst einen pausieren/stoppen.");
        }

        var scheduleEl = GetObject(args, "schedule");
        var requestedInterval = GetInt(scheduleEl, "intervalSeconds") ?? _options.DefaultIntervalSeconds;
        var interval = Math.Max(requestedInterval, _options.MinIntervalSeconds);
        // Backoff ohne Vorgabe: bis zum Zehnfachen, aber nie seltener als das Standard-Intervall —
        // ein täglicher Job bleibt täglich, statt sich auf mehrere Tage zu strecken.
        var defaultMax = Math.Min((long)interval * 10, Math.Max(interval, _options.DefaultIntervalSeconds));
        var maxInterval = Math.Max(GetInt(scheduleEl, "maxIntervalSeconds") ?? (int)defaultMax, interval);

        // Feste Uhrzeit: genau ein Lauf pro Tag, das Intervall spielt dann keine Rolle mehr.
        var dailyAtRaw = GetString(scheduleEl, "dailyAt");
        string? dailyAt = null;
        var dailyTime = default(TimeOnly);
        if (!string.IsNullOrWhiteSpace(dailyAtRaw))
        {
            if (!WatchJobDailyTime.TryParse(dailyAtRaw, out dailyTime))
            {
                return Error($"Ungültige schedule.dailyAt '{dailyAtRaw}'. Erwartet wird HH:mm, z.B. 07:00.");
            }

            dailyAt = dailyTime.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
            interval = maxInterval = 86_400;
        }

        var notifyEl = GetObject(args, "notify");
        var channels = GetStringArray(notifyEl, "channels");
        if (channels.Count == 0) channels = new[] { "webpush" };
        // Ein Briefing läuft weiter, bis der User es stoppt.
        var fireOnce = !isBriefing && (GetBool(notifyEl, "fireOnce") ?? true);

        var budgetEl = GetObject(args, "budget");
        var maxChecks = GetInt(budgetEl, "maxChecks");
        var expiresAt = GetDateTime(budgetEl, "expiresAt");

        var snapshot = _clock.Build();
        var now = snapshot.NowUtc;
        var zone = TimeZoneInfo.FindSystemTimeZoneById(snapshot.Timezone);
        // Mit fester Uhrzeit beginnt der Job zum nächsten Termin, sonst sofort.
        var firstDue = dailyAt is null ? now : WatchJobDailyTime.NextOccurrence(dailyTime, now, zone);
        var job = await _repo.InsertAsync(
            title: title,
            goal: goal,
            kind: kind,
            spec: new WatchJobSpec(searchQueries, targetUrls, judgeQuestion!, successCriteria!),
            schedule: new WatchJobSchedule(interval, maxInterval, dailyAt),
            notify: new WatchJobNotify(channels, fireOnce),
            budget: new WatchJobBudget(maxChecks, expiresAt),
            nextDueAt: firstDue,
            now: now,
            ct);

        return JsonSerializer.SerializeToElement(new
        {
            ok = true,
            id = job.Id,
            title = job.Title,
            kind = kind.ToWire(),
            interval_seconds = interval,
            daily_at = dailyAt,
            next_check = job.NextDueAt.ToString("O"),
            next_check_local = TimeZoneInfo.ConvertTime(job.NextDueAt, zone).ToString("yyyy-MM-dd HH:mm"),
            timezone = snapshot.Timezone,
        });
    }

    private static JsonElement Error(string message) =>
        JsonSerializer.SerializeToElement(new { ok = false, error = message });

    private static JsonElement GetObject(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object
        && parent.TryGetProperty(name, out var el)
        && el.ValueKind == JsonValueKind.Object
            ? el
            : default;

    private static string? GetString(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object
            || !parent.TryGetProperty(name, out var el)
            || el.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var s = el.GetString();
        return string.IsNullOrWhiteSpace(s) ? null : s;
    }

    private static IReadOnlyList<string> GetStringArray(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object
            || !parent.TryGetProperty(name, out var el)
            || el.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<string>();
        }

        return el.EnumerateArray()
            .Where(x => x.ValueKind == JsonValueKind.String)
            .Select(x => x.GetString()!)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToList();
    }

    private static int? GetInt(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(name, out var el)) return null;
        return el.ValueKind switch
        {
            JsonValueKind.Number when el.TryGetInt32(out var i) => i,
            JsonValueKind.String when int.TryParse(el.GetString(), out var i) => i,
            _ => null,
        };
    }

    private static bool? GetBool(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(name, out var el)) return null;
        return el.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null,
        };
    }

    private static DateTimeOffset? GetDateTime(JsonElement parent, string name)
    {
        var s = GetString(parent, name);
        return s is not null && DateTimeOffset.TryParse(s, out var dt) ? dt : null;
    }
}
