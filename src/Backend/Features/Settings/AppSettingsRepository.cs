using Microsoft.EntityFrameworkCore;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Persistence;

namespace NauAssist.Backend.Features.Settings;

public sealed class AppSettingsRepository : IAppSettingsRepository
{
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
    private const string KeyGoogleClientId     = "calendar.google.client_id";
    private const string KeyGoogleClientSecret = "calendar.google.client_secret";
    private const string KeyUserPersona        = "agent.user_persona";
    public const int UserPersonaMaxLength      = 400;
    private const string KeyVapidPublic        = "push.vapid_public_key";
    private const string KeyVapidPrivate       = "push.vapid_private_key";
    private const string KeyVapidSubject       = "push.vapid_subject";
    private const string KeyPushoverToken   = "push.pushover_token";
    private const string KeyPushoverUserKey = "push.pushover_user_key";

    private readonly AppDb _db;
    private readonly IUserContext _user;

    public AppSettingsRepository(AppDb db, IUserContext user)
    {
        _db = db;
        _user = user;
    }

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

    public async Task<LlmSettings> GetLlmAsync(CancellationToken ct)
    {
        var map = await ReadAsync(ct, KeyOllamaModel, KeyOllamaSystemPrompt);

        var model = map.GetValueOrDefault(KeyOllamaModel) ?? "gemma4:26b";
        var promptRaw = map.GetValueOrDefault(KeyOllamaSystemPrompt);
        var systemPrompt = string.IsNullOrEmpty(promptRaw) ? null : promptRaw;

        return new LlmSettings(model, systemPrompt);
    }

    public Task SetLlmAsync(LlmSettings settings, CancellationToken ct) => WriteAsync(ct,
        (KeyOllamaModel, settings.OllamaModel),
        (KeyOllamaSystemPrompt, settings.SystemPrompt ?? ""));

    public async Task<OllamaUserSettings> GetOllamaAsync(CancellationToken ct)
    {
        var map = await ReadAsync(ct, KeyOllamaHost, KeyOllamaApiKey, KeyOllamaNumCtx, KeyOllamaTemperature);

        var apiKeyRaw = map.GetValueOrDefault(KeyOllamaApiKey, "");
        return new OllamaUserSettings(
            Host: map.GetValueOrDefault(KeyOllamaHost, "http://localhost:11434"),
            ApiKey: string.IsNullOrEmpty(apiKeyRaw) ? null : apiKeyRaw,
            NumCtx: int.Parse(map.GetValueOrDefault(KeyOllamaNumCtx, "16384")),
            Temperature: double.Parse(
                map.GetValueOrDefault(KeyOllamaTemperature, "0.3"),
                System.Globalization.CultureInfo.InvariantCulture));
    }

    public Task SetOllamaAsync(OllamaUserSettings settings, CancellationToken ct) => WriteAsync(ct,
        (KeyOllamaHost, settings.Host),
        (KeyOllamaApiKey, settings.ApiKey ?? ""),
        (KeyOllamaNumCtx, settings.NumCtx.ToString()),
        (KeyOllamaTemperature, settings.Temperature.ToString(System.Globalization.CultureInfo.InvariantCulture)));

    // Kalender-Einstellungen sind user-scoped (Multi-User): gelesen wird
    // user_settings des aktuellen Users mit Fallback auf die globalen
    // app_settings (Seed/Default), geschrieben wird nur in user_settings.
    public async Task<CalendarUserSettings> GetCalendarAsync(CancellationToken ct)
    {
        string[] keys = [KeyCalendarId, KeyWorkingStart, KeyWorkingEnd, KeyDefaultDuration, KeySearchHorizon];
        var map = await ReadAsync(ct, keys);

        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var userRows = await db.UserSettings.AsNoTracking()
            .Where(s => s.UserId == userId && keys.Contains(s.Key))
            .ToListAsync(ct);
        foreach (var row in userRows)
        {
            map[row.Key] = row.Value;
        }

        return new CalendarUserSettings(
            CalendarId: map.GetValueOrDefault(KeyCalendarId, "primary"),
            WorkingHoursStart: TimeOnly.Parse(map.GetValueOrDefault(KeyWorkingStart, "09:00")),
            WorkingHoursEnd: TimeOnly.Parse(map.GetValueOrDefault(KeyWorkingEnd, "18:00")),
            DefaultDurationMinutes: int.Parse(map.GetValueOrDefault(KeyDefaultDuration, "60")),
            SearchHorizonDays: int.Parse(map.GetValueOrDefault(KeySearchHorizon, "14")));
    }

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
        var clientSecret = map.GetValueOrDefault(KeyGoogleClientSecret, "");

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
            [(KeyGoogleClientId, credentials.ClientId), (KeyGoogleClientSecret, credentials.ClientSecret)], ct);
        await db.SaveChangesAsync(ct);
        await db.GoogleOAuth.ExecuteDeleteAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task<string> GetUserPersonaAsync(CancellationToken ct)
    {
        var map = await ReadAsync(ct, KeyUserPersona);
        return map.GetValueOrDefault(KeyUserPersona) ?? string.Empty;
    }

    public Task SetUserPersonaAsync(string text, CancellationToken ct)
    {
        var trimmed = text ?? string.Empty;
        if (trimmed.Length > UserPersonaMaxLength)
        {
            trimmed = trimmed[..UserPersonaMaxLength];
        }

        return WriteAsync(ct, (KeyUserPersona, trimmed));
    }

    public async Task<VapidSettings> GetVapidAsync(CancellationToken ct)
    {
        var map = await ReadAsync(ct, KeyVapidPublic, KeyVapidPrivate, KeyVapidSubject);
        return new VapidSettings(
            PublicKey: map.GetValueOrDefault(KeyVapidPublic, ""),
            PrivateKey: map.GetValueOrDefault(KeyVapidPrivate, ""),
            Subject: map.GetValueOrDefault(KeyVapidSubject, "mailto:agent@nauassist.local"));
    }

    public Task SetVapidAsync(VapidSettings vapid, CancellationToken ct) => WriteAsync(ct,
        (KeyVapidPublic, vapid.PublicKey),
        (KeyVapidPrivate, vapid.PrivateKey),
        (KeyVapidSubject, vapid.Subject));

    public async Task<PushoverSettings> GetPushoverAsync(CancellationToken ct)
    {
        var map = await ReadAsync(ct, KeyPushoverToken, KeyPushoverUserKey);
        return new PushoverSettings(
            Token: map.GetValueOrDefault(KeyPushoverToken, ""),
            UserKey: map.GetValueOrDefault(KeyPushoverUserKey, ""));
    }

    public Task SetPushoverAsync(PushoverSettings settings, CancellationToken ct) => WriteAsync(ct,
        (KeyPushoverToken, settings.Token),
        (KeyPushoverUserKey, settings.UserKey));
}
