namespace NauAssist.Backend.Features.AutonomousAgent.Sources;

/// <param name="AllDirectChats">Nur WhatsApp: alle Einzelchats sind freigegeben, auch neue.</param>
public sealed record SourceAccount(
    long Id,
    string Kind,
    string DisplayName,
    string CredentialsJson,
    IReadOnlyList<string> Allowlist,
    bool Enabled,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string? Color = null,
    bool AllDirectChats = false,
    IReadOnlyList<string>? Blocklist = null)
{
    /// <summary>Nur WhatsApp: Chats, die der Agent nie liest — auch wenn sie sonst freigegeben wären.</summary>
    public IReadOnlyList<string> Blocklist { get; init; } = Blocklist ?? [];
}
