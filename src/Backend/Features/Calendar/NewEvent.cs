namespace NauAssist.Backend.Features.Calendar;

/// <param name="Category">Vom Nutzer gewählte Kategorie; <c>null</c> = automatisch (KI ordnet ein).</param>
/// <param name="IsImportant">Vom Nutzer gesetzte Wichtigkeit; <c>null</c> = automatisch.</param>
public sealed record NewEvent(
    string Title,
    DateTimeOffset Start,
    DateTimeOffset End,
    string? Description,
    string? Location,
    bool IsAllDay = false,
    string? Category = null,
    bool? IsImportant = null)
{
    /// <summary>True, wenn die KI den Termin noch einordnen soll.</summary>
    public bool NeedsCategorization => Category is null || IsImportant is null;
}
