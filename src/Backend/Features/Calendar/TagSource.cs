namespace NauAssist.Backend.Features.Calendar;

/// <summary>
/// Herkunft einer Kategorie bzw. Wichtigkeit an einem Termin.
/// <see cref="User"/> wird nie automatisch überschrieben.
/// </summary>
public enum TagSource
{
    None,
    Ai,
    User,
}
