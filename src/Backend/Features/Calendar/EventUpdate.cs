namespace NauAssist.Backend.Features.Calendar;

/// <summary>
/// Partial-Update für einen bestehenden Termin. Nicht-null Felder werden gesetzt,
/// null-Felder bleiben unverändert.
/// </summary>
/// <param name="Category">Neue Kategorie; <c>""</c> entfernt sie (zurück auf „automatisch“).</param>
/// <param name="CategorySource">Herkunft der Kategorie; ohne Angabe <see cref="TagSource.User"/>.</param>
/// <param name="IsImportant">Neue Wichtigkeit.</param>
/// <param name="ImportanceSource">Herkunft; <see cref="TagSource.None"/> = zurück auf „automatisch“.</param>
public sealed record EventUpdate(
    string? Title = null,
    DateTimeOffset? Start = null,
    DateTimeOffset? End = null,
    string? Description = null,
    string? Location = null,
    bool? IsAllDay = null,
    string? Category = null,
    TagSource? CategorySource = null,
    bool? IsImportant = null,
    TagSource? ImportanceSource = null)
{
    public bool HasAnyChange =>
        Title is not null ||
        Start is not null ||
        End is not null ||
        Description is not null ||
        Location is not null ||
        IsAllDay is not null ||
        Category is not null ||
        IsImportant is not null ||
        ImportanceSource is not null;
}
