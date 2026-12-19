using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Persistence;

namespace NauAssist.Backend.Features.Calendar.Categories;

public interface IEventCategoryStore
{
    Task<IReadOnlyList<EventCategory>> GetAsync(CancellationToken ct);
    Task SetAsync(IReadOnlyList<EventCategory> categories, CancellationToken ct);
}

/// <summary>Kategorienliste des aktuellen Nutzers, als JSON in <c>user_settings</c>.</summary>
public sealed class EventCategoryStore : IEventCategoryStore
{
    public const string Key = "calendar.categories";
    public const int MaxCategories = 12;
    public const int MaxNameLength = 40;
    public const int MaxHintLength = 200;
    public const int PaletteSize = 10;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly AppDb _db;
    private readonly IUserContext _user;

    public EventCategoryStore(AppDb db, IUserContext user)
    {
        _db = db;
        _user = user;
    }

    public async Task<IReadOnlyList<EventCategory>> GetAsync(CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var raw = await db.UserSettings.AsNoTracking()
            .Where(s => s.UserId == userId && s.Key == Key)
            .Select(s => s.Value)
            .FirstOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(raw)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<EventCategory>>(raw, Json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public async Task SetAsync(IReadOnlyList<EventCategory> categories, CancellationToken ct)
    {
        var clean = Normalize(categories);
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var row = await db.UserSettings.FirstOrDefaultAsync(s => s.UserId == userId && s.Key == Key, ct);
        var value = JsonSerializer.Serialize(clean, Json);
        if (row is null) db.UserSettings.Add(new UserSettingRow { UserId = userId, Key = Key, Value = value });
        else row.Value = value;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Prüft und bereinigt eine Liste: Namen getrimmt und eindeutig (Groß/klein egal), Farbe in der Palette.
    /// Wirft <see cref="ArgumentException"/> bei ungültigen Eingaben.
    /// </summary>
    public static IReadOnlyList<EventCategory> Normalize(IReadOnlyList<EventCategory> categories)
    {
        if (categories.Count > MaxCategories)
            throw new ArgumentException($"Höchstens {MaxCategories} Kategorien.");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<EventCategory>();
        foreach (var c in categories)
        {
            var name = (c.Name ?? "").Trim();
            if (name.Length == 0) throw new ArgumentException("Kategorie-Name darf nicht leer sein.");
            if (name.Length > MaxNameLength) throw new ArgumentException($"Kategorie-Name höchstens {MaxNameLength} Zeichen.");
            if (name.Contains(',') || name.Contains(';')) throw new ArgumentException("Kategorie-Name darf kein Komma oder Semikolon enthalten.");
            if (!seen.Add(name)) throw new ArgumentException($"Kategorie „{name}“ ist doppelt.");
            var hint = string.IsNullOrWhiteSpace(c.Hint) ? null : c.Hint.Trim();
            if (hint is { Length: > MaxHintLength }) hint = hint[..MaxHintLength];
            var color = ((c.ColorIndex % PaletteSize) + PaletteSize) % PaletteSize;
            result.Add(new EventCategory(name, color, hint));
        }
        return result;
    }

    /// <summary>Erste Kategorie aus <paramref name="eventCategories"/>, die in der Liste steht (Schreibweise der Liste).</summary>
    public static string? Match(IEnumerable<string> eventCategories, IReadOnlyList<EventCategory> list)
    {
        foreach (var c in eventCategories)
        {
            var hit = list.FirstOrDefault(l => string.Equals(l.Name, c.Trim(), StringComparison.OrdinalIgnoreCase));
            if (hit is not null) return hit.Name;
        }
        return null;
    }
}
