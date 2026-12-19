namespace NauAssist.Backend.Features.Settings;

public enum CalendarProviderKind { Google, CalDav }

/// <summary>Zugang zu einer CalDAV-Kalender-Collection (z. B. Mailcow/SOGo) eines Nutzers.</summary>
public sealed record CalDavSettings(string Url, string Username, string Password);
