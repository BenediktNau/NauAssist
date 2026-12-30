using System.Net.Sockets;
using System.Security.Authentication;
using NauAssist.Backend.Features.AutonomousAgent.Sources.Imap;

namespace NauAssist.Backend.Features.Infrastructure.Security;

/// <summary>
/// Übersetzt Exceptions in grobe, für den Client unbedenkliche Fehlertexte. Rohe
/// <c>ex.Message</c>-Texte gehören ins Log, nicht in die API-Antwort — sie verraten interne
/// Hostnamen, Pfade und Bibliotheks-Details.
/// </summary>
public static class SafeError
{
    public static string Describe(Exception ex) => ex switch
    {
        OperationCanceledException or TimeoutException => "Zeitüberschreitung — der Server hat nicht rechtzeitig geantwortet.",
        MailLoginException => ex.Message,
        AuthenticationException or MailKit.Security.AuthenticationException =>
            "Anmeldung fehlgeschlagen — bitte Benutzername und Passwort prüfen.",
        MailKit.Security.SslHandshakeException => "TLS-Verbindung fehlgeschlagen — bitte Port und SSL/StartTLS-Einstellung prüfen.",
        SocketException or HttpRequestException or IOException => "Server nicht erreichbar — bitte Host und Port prüfen.",
        MailKit.ProtocolException or MailKit.CommandException => "Der Server hat die Anfrage abgelehnt.",
        _ => "Die Anfrage ist fehlgeschlagen. Details stehen im Server-Log.",
    };
}
