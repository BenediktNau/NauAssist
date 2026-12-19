namespace NauAssist.Backend.Features.Calendar.Categories;

public sealed class CategorizationOptions
{
    public bool Enabled { get; set; } = true;
    public int IntervalMinutes { get; set; } = 30;
    public int InitialDelaySeconds { get; set; } = 90;
    /// <summary>Zeitraum des periodischen Durchgangs: so viele Tage zurück …</summary>
    public int PastDays { get; set; } = 7;
    /// <summary>… und so viele Tage voraus.</summary>
    public int FutureDays { get; set; } = 60;
}
