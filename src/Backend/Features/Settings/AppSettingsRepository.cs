using System.Globalization;
using Microsoft.Extensions.Options;
using Microsoft.EntityFrameworkCore;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Llm;
using NauAssist.Backend.Features.Infrastructure.Persistence;
using NauAssist.Backend.Features.Infrastructure.Security;

namespace NauAssist.Backend.Features.Settings;

public sealed class AppSettingsRepository : IAppSettingsRepository
{
    private const string KeyLlmProvider = "llm.provider";
    private const string KeyOllamaModel = "llm.ollama.model";
    private const string KeyOllamaSystemPrompt = "llm.system_prompt";
    private const string KeyOllamaHost = "ollama.host";
    private const string KeyOllamaApiKey = "ollama.api_key";
    private const string KeyOllamaNumCtx = "ollama.num_ctx";
    private const string KeyOllamaTemperature = "ollama.temperature";
    private const string KeyCalendarId      = "calendar.google.calendar_id";
    private const string KeyWorkingStart    = "calendar.working_hours_start";
    private const string KeyWorkingEnd      = "calendar.working_hours_end";
    private const string KeyDefaultDuration = "calendar.default_duration_min";
    private const string KeySearchHorizon   = "calendar.search_horizon_days";
    private const string KeyCalendarProvider   = "calendar.provider";
    private const string KeyCalDavUrl          = "caldav.url";
    private const string KeyCalDavUsername     = "caldav.username";
    private const string KeyCalDavPassword     = "caldav.password";
    private const string KeyGoogleClientId     = "calendar.google.client_id";
    private const string KeyGoogleClientSecret = "calendar.google.client_secret";
    private const string KeyUserPersona        = "agent.user_persona";
    private const string KeyMaxToolIterations  = "agent.max_tool_iterations";
    public const int UserPersonaMaxLength      = 400;
    private const string KeyVapidPublic        = "push.vapid_public_key";
    private const string KeyVapidPrivate       = "push.vapid_private_key";
    private const string KeyVapidSubject       = "push.vapid_subject";
    private const string KeyPushoverToken   = "push.pushover_token";
    private const string KeyPushoverUserKey = "push.pushover_user_key";

    private readonly AppDb _db;
    private readonly IUserContext _user;
    private readonly ISecretProtector _secrets;

    /// <param name="secrets">
    /// Verschlüsselung für Geheimnisse (API-Keys, Tokens). In der App immer per DI gesetzt;
    /// <c>null</c> (nur Unit-Tests) speichert unverschlüsselt.
    /// </param>
    /// <param name="auth">Auth aus (oder <c>null</c>, nur Unit-Tests) = Single-User-Betrieb mit globalen LLM-Vorgaben.</param>
    /// <param name="network">Vertrauenswürdige Hosts; dort ist für Ollama ein eigener Key Pflicht.</param>
    public AppSettingsRepository(
        AppDb db,
        IUserContext user,
        ISecretProtector? secrets = null,
        IOptions<AuthOptions>? auth = null,
        IOptions<NetworkOptions>? network = null)
    {
        _db = db;
        _user = user;
        _secrets = secrets ?? SecretProtector.None;
        _authEnabled = auth?.Value.Enabled ?? false;
        _network = network?.Value ?? new NetworkOptions();
    }

    private readonly bool _authEnabled;
    private readonly NetworkOptions _network;

    // --- Helfer: globale Einstellungen (app_settings) ---

    private async Task<Dictionary<string, string>> ReadAsync(CancellationToken ct, params string[] keys)
    {
        await using var db = _db.CreateContext();
        return await db.AppSettings.AsNoTracking()
            .Where(s => keys.Contains(s.Key))
            .ToDictionaryAsync(s => s.Key, s => s.Value, ct);
    }

    /// <summary>Schreibt mehrere Werte in einer Transaktion (SaveChanges ist atomar).</summary>
    private async Task WriteAsync(CancellationToken ct, params (string Key, string Value)[] values)
    {
        await using var db = _db.CreateContext();
        await ApplyAsync(db, values, ct);
        await db.SaveChangesAsync(ct);
    }

    private static async Task ApplyAsync(
        NauAssistDbContext db, (string Key, string Value)[] values, CancellationToken ct)
    {
        var keys = values.Select(v => v.Key).ToArray();
        var existing = await db.AppSettings.Where(s => keys.Contains(s.Key)).ToDictionaryAsync(s => s.Key, ct);
        foreach (var (key, value) in values)
        {
            if (existing.TryGetValue(key, out var row)) row.Value = value;
            else db.AppSettings.Add(new AppSettingRow { Key = key, Value = value });
        }
    }

    // --- Helfer: Einstellungen des aktuellen Users (user_settings) ---

    private async Task<Dictionary<string, string>> ReadUserAsync(CancellationToken ct, params string[] keys)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        return await db.UserSettings.AsNoTracking()
            .Where(s => s.UserId == userId && keys.Contains(s.Key))
            .ToDictionaryAsync(s => s.Key, s => s.Value, ct);
    }

    private async Task WriteUserAsync(CancellationToken ct, params (string Key, string Value)[] values)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var keys = values.Select(v => v.Key).ToArray();
        var existing = await db.UserSettings
            .Where(s => s.UserId == userId && keys.Contains(s.Key))
            .ToDictionaryAsync(s => s.Key, ct);
        foreach (var (key, value) in values)
        {
            if (existing.TryGetValue(key, out var row)) row.Value = value;
            else db.UserSettings.Add(new UserSettingRow { UserId = userId, Key = key, Value = value });
        }
        await db.SaveChangesAsync(ct);
    }

    // --- Helfer: User-Wert mit Fallback auf die globale Vorgabe ---

    /// <summary>
    /// Liest <paramref name="keys"/> global (app_settings) und überlagert sie mit den Zeilen
    /// des aktuellen Users (user_settings). <c>UserKeys</c> nennt die Keys, die der User selbst
    /// gesetzt hat.
    /// </summary>
    private async Task<(Dictionary<string, string> Values, HashSet<string> UserKeys)> ReadWithUserOverrideAsync(
        CancellationToken ct, params string[] keys)
    {
        var values = await ReadAsync(ct, keys);
        var userRows = await ReadUserAsync(ct, keys);
        foreach (var (key, value) in userRows) values[key] = value;
        return (values, userRows.Keys.ToHashSet());
    }

    // LLM-Einstellungen gehören dem Nutzer. Echte Nutzer (Auth an) lesen ausschließlich ihre eigenen
    // Zeilen – nie globale Werte oder den Key des Betreibers. Nur der Single-User ohne Auth
    // (DefaultUser) nutzt wie früher die globalen Vorgaben als Fallback.
    // Entscheidend ist der Betriebsmodus, nicht die User-ID: mit Auth bekommt auch der
    // (geseedete) DefaultUser keine globalen Werte.
    private bool IsSingleUser => !_authEnabled;

    private static readonly string[] LlmKeys =
        [KeyLlmProvider, KeyOllamaModel, KeyOllamaSystemPrompt, KeyOllamaHost, KeyOllamaApiKey, KeyOllamaNumCtx, KeyOllamaTemperature];

    private async Task<Dictionary<string, string>> ReadLlmRowsAsync(CancellationToken ct, params string[] keys)
    {
        if (!IsSingleUser) return await ReadUserAsync(ct, keys);
        var (map, _) = await ReadWithUserOverrideAsync(ct, keys);
        return map;
    }

    public async Task<LlmSettings> GetLlmAsync(CancellationToken ct)
    {
        var map = await ReadLlmRowsAsync(ct, KeyOllamaModel, KeyOllamaSystemPrompt);

        var model = map.GetValueOrDefault(KeyOllamaModel) ?? (IsSingleUser ? "gemma4:26b" : "");
        var promptRaw = map.GetValueOrDefault(KeyOllamaSystemPrompt);
        var systemPrompt = string.IsNullOrEmpty(promptRaw) ? null : promptRaw;

        return new LlmSettings(model, systemPrompt);
    }

    public Task SetLlmAsync(LlmSettings settings, CancellationToken ct) => WriteUserAsync(ct,
        (KeyOllamaModel, settings.OllamaModel),
        (KeyOllamaSystemPrompt, settings.SystemPrompt ?? ""));

    public async Task<OllamaUserSettings> GetOllamaAsync(CancellationToken ct)
    {
        var map = await ReadLlmRowsAsync(ct, KeyLlmProvider, KeyOllamaHost, KeyOllamaApiKey, KeyOllamaNumCtx, KeyOllamaTemperature);
        string Get(string key, string fallback) => map.GetValueOrDefault(key) ?? fallback;

        var apiKey = _secrets.Unprotect(Get(KeyOllamaApiKey, ""));
        return new OllamaUserSettings(
            Host: Get(KeyOllamaHost, IsSingleUser ? "http://localhost:11434" : ""),
            ApiKey: string.IsNullOrEmpty(apiKey) ? null : apiKey,
            NumCtx: int.Parse(Get(KeyOllamaNumCtx, "16384")),
            Temperature: double.Parse(Get(KeyOllamaTemperature, "0.3"), System.Globalization.CultureInfo.InvariantCulture),
            Provider: LlmProviderPresets.TryParse(map.GetValueOrDefault(KeyLlmProvider), out var p) ? p : LlmProvider.Ollama);
    }

    public async Task<bool> IsLlmConfiguredAsync(CancellationToken ct)
    {
        if (IsSingleUser) return true;

        var own = await ReadUserAsync(ct, LlmKeys);
        if (string.IsNullOrWhiteSpace(own.GetValueOrDefault(KeyOllamaModel))) return false;

        LlmProvider provider;
        if (own.TryGetValue(KeyLlmProvider, out var raw))
        {
            if (!LlmProviderPresets.TryParse(raw, out provider)) return false;
        }
        else
        {
            // Bestand vor der Anbieter-Auswahl: eigener Host + eigenes Modell ⇒ Ollama.
            if (string.IsNullOrWhiteSpace(own.GetValueOrDefault(KeyOllamaHost))) return false;
            provider = LlmProvider.Ollama;
        }

        var host = own.GetValueOrDefault(KeyOllamaHost);
        if (provider == LlmProvider.Ollama && string.IsNullOrWhiteSpace(host)) return false;
        var hasKey = !string.IsNullOrEmpty(_secrets.Unprotect(own.GetValueOrDefault(KeyOllamaApiKey, "")));
        if (hasKey) return true;

        // Ohne Key: nur Anbieter ohne Key-Pflicht – und nie ein vertrauenswürdiger Heimnetz-Host
        // (sonst nutzt ein Alt-Eintrag mit dem Betreiber-Host dessen offenes Ollama mit).
        return !LlmProviderPresets.For(provider).KeyRequired
            && !(provider == LlmProvider.Ollama && _network.IsTrusted(host));
    }

    public async Task<string?> GetOwnOllamaApiKeyAsync(CancellationToken ct)
    {
        var own = await ReadUserAsync(ct, KeyOllamaApiKey);
        var key = _secrets.Unprotect(own.GetValueOrDefault(KeyOllamaApiKey, ""));
        return string.IsNullOrEmpty(key) ? null : key;
    }

    public Task SetOllamaAsync(OllamaUserSettings settings, CancellationToken ct) => WriteUserAsync(ct,
        (KeyLlmProvider, LlmProviderPresets.ToKey(settings.Provider)),
        (KeyOllamaHost, settings.Host),
        (KeyOllamaApiKey, _secrets.Protect(settings.ApiKey ?? "")),
        (KeyOllamaNumCtx, settings.NumCtx.ToString()),
        (KeyOllamaTemperature, settings.Temperature.ToString(System.Globalization.CultureInfo.InvariantCulture)));

    // Kalender-Einstellungen sind user-scoped (Multi-User): gelesen wird
    // user_settings des aktuellen Users mit Fallback auf die globalen
    // app_settings (Seed/Default), geschrieben wird nur in user_settings.
    public async Task<CalendarUserSettings> GetCalendarAsync(CancellationToken ct)
    {
        string[] keys = [KeyCalendarId, KeyWorkingStart, KeyWorkingEnd, KeyDefaultDuration, KeySearchHorizon];
        var (map, _) = await ReadWithUserOverrideAsync(ct, keys);

        return new CalendarUserSettings(
            CalendarId: map.GetValueOrDefault(KeyCalendarId, "primary"),
            WorkingHoursStart: TimeOnly.Parse(map.GetValueOrDefault(KeyWorkingStart, "09:00")),
            WorkingHoursEnd: TimeOnly.Parse(map.GetValueOrDefault(KeyWorkingEnd, "18:00")),
            DefaultDurationMinutes: int.Parse(map.GetValueOrDefault(KeyDefaultDuration, "60")),
            SearchHorizonDays: int.Parse(map.GetValueOrDefault(KeySearchHorizon, "14")));
    }

    // Kalender-Anbieter und CalDAV-Zugang gehören allein dem Nutzer (kein globaler Fallback).
    public async Task<CalendarProviderKind> GetCalendarProviderAsync(CancellationToken ct)
    {
        var own = await ReadUserAsync(ct, KeyCalendarProvider);
        return own.GetValueOrDefault(KeyCalendarProvider) == "caldav" ? CalendarProviderKind.CalDav : CalendarProviderKind.Google;
    }

    public Task SetCalendarProviderAsync(CalendarProviderKind kind, CancellationToken ct) =>
        WriteUserAsync(ct, (KeyCalendarProvider, kind == CalendarProviderKind.CalDav ? "caldav" : "google"));

    public async Task<CalDavSettings?> GetCalDavAsync(CancellationToken ct)
    {
        var own = await ReadUserAsync(ct, KeyCalDavUrl, KeyCalDavUsername, KeyCalDavPassword);
        var url = own.GetValueOrDefault(KeyCalDavUrl);
        if (string.IsNullOrWhiteSpace(url)) return null;
        return new CalDavSettings(
            url,
            own.GetValueOrDefault(KeyCalDavUsername, ""),
            _secrets.Unprotect(own.GetValueOrDefault(KeyCalDavPassword, "")));
    }

    public Task SetCalDavAsync(CalDavSettings settings, CancellationToken ct) => WriteUserAsync(ct,
        (KeyCalDavUrl, settings.Url),
        (KeyCalDavUsername, settings.Username),
        (KeyCalDavPassword, _secrets.Protect(settings.Password)),
        (KeyCalendarProvider, "caldav"));

    public async Task SetCalendarAsync(CalendarUserSettings settings, CancellationToken ct)
    {
        (string Key, string Value)[] values =
        [
            (KeyCalendarId, settings.CalendarId),
            (KeyWorkingStart, settings.WorkingHoursStart.ToString("HH:mm")),
            (KeyWorkingEnd, settings.WorkingHoursEnd.ToString("HH:mm")),
            (KeyDefaultDuration, settings.DefaultDurationMinutes.ToString()),
            (KeySearchHorizon, settings.SearchHorizonDays.ToString()),
        ];

        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var keys = values.Select(v => v.Key).ToArray();
        var existing = await db.UserSettings
            .Where(s => s.UserId == userId && keys.Contains(s.Key))
            .ToDictionaryAsync(s => s.Key, ct);
        foreach (var (key, value) in values)
        {
            if (existing.TryGetValue(key, out var row)) row.Value = value;
            else db.UserSettings.Add(new UserSettingRow { UserId = userId, Key = key, Value = value });
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task<GoogleCredentials?> GetGoogleCredentialsAsync(CancellationToken ct)
    {
        var map = await ReadAsync(ct, KeyGoogleClientId, KeyGoogleClientSecret);

        var clientId = map.GetValueOrDefault(KeyGoogleClientId, "");
        var clientSecret = _secrets.Unprotect(map.GetValueOrDefault(KeyGoogleClientSecret, ""));

        if (string.IsNullOrEmpty(clientId))
        {
            return null;
        }

        return new GoogleCredentials(clientId, clientSecret);
    }

    /// <summary>Neue Credentials entwerten alle gespeicherten OAuth-Token — beides in einer Transaktion.</summary>
    public async Task SetGoogleCredentialsAsync(GoogleCredentials credentials, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await ApplyAsync(db,
            [(KeyGoogleClientId, credentials.ClientId), (KeyGoogleClientSecret, _secrets.Protect(credentials.ClientSecret))], ct);
        await db.SaveChangesAsync(ct);
        await db.GoogleOAuth.ExecuteDeleteAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task<string> GetUserPersonaAsync(CancellationToken ct)
    {
        // Persona-Memory ist user-scoped: sie wird aus den Nachrichten EINES Users gelernt
        // und darf nicht in den Kontext anderer User gelangen.
        var map = await ReadUserAsync(ct, KeyUserPersona);
        return map.GetValueOrDefault(KeyUserPersona) ?? string.Empty;
    }

    public Task SetUserPersonaAsync(string text, CancellationToken ct)
    {
        var trimmed = text ?? string.Empty;
        if (trimmed.Length > UserPersonaMaxLength)
        {
            trimmed = trimmed[..UserPersonaMaxLength];
        }

        return WriteUserAsync(ct, (KeyUserPersona, trimmed));
    }

    public async Task<int?> GetMaxToolIterationsAsync(CancellationToken ct)
    {
        var map = await ReadUserAsync(ct, KeyMaxToolIterations);
        return int.TryParse(map.GetValueOrDefault(KeyMaxToolIterations), NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    public Task SetMaxToolIterationsAsync(int? value, CancellationToken ct) =>
        WriteUserAsync(ct, (KeyMaxToolIterations, value?.ToString(CultureInfo.InvariantCulture) ?? ""));

    public async Task<VapidSettings> GetVapidAsync(CancellationToken ct)
    {
        var map = await ReadAsync(ct, KeyVapidPublic, KeyVapidPrivate, KeyVapidSubject);
        return new VapidSettings(
            PublicKey: map.GetValueOrDefault(KeyVapidPublic, ""),
            PrivateKey: _secrets.Unprotect(map.GetValueOrDefault(KeyVapidPrivate, "")),
            Subject: map.GetValueOrDefault(KeyVapidSubject, "mailto:agent@nauassist.local"));
    }

    public Task SetVapidAsync(VapidSettings vapid, CancellationToken ct) => WriteAsync(ct,
        (KeyVapidPublic, vapid.PublicKey),
        (KeyVapidPrivate, _secrets.Protect(vapid.PrivateKey)),
        (KeyVapidSubject, vapid.Subject));

    public async Task<PushoverSettings> GetPushoverAsync(CancellationToken ct)
    {
        var map = await ReadUserAsync(ct, KeyPushoverToken, KeyPushoverUserKey);
        return new PushoverSettings(
            Token: _secrets.Unprotect(map.GetValueOrDefault(KeyPushoverToken, "")),
            UserKey: _secrets.Unprotect(map.GetValueOrDefault(KeyPushoverUserKey, "")));
    }

    public Task SetPushoverAsync(PushoverSettings settings, CancellationToken ct) => WriteUserAsync(ct,
        (KeyPushoverToken, _secrets.Protect(settings.Token)),
        (KeyPushoverUserKey, _secrets.Protect(settings.UserKey)));
}
