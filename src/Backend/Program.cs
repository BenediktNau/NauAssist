using NauAssist.Backend.Features.Notifications;
using NauAssist.Backend.Features.Calendar.Categories;
using NauAssist.Backend.Features.Calendar.CalDav;
using Mediator;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NauAssist.Backend.Endpoints;
using NauAssist.Backend.Features.Agent;
using NauAssist.Backend.Features.Agent.Tools;
using NauAssist.Backend.Features.AutonomousAgent;
using NauAssist.Backend.Features.AutonomousAgent.Classification;
using NauAssist.Backend.Features.AutonomousAgent.Context;
using NauAssist.Backend.Features.AutonomousAgent.Push;
using NauAssist.Backend.Features.AutonomousAgent.Sources;
using NauAssist.Backend.Features.AutonomousAgent.Sources.Imap;
using NauAssist.Backend.Features.AutonomousAgent.Sources.WhatsApp;
using NauAssist.Backend.Features.Calendar;
using NauAssist.Backend.Features.Calendar.CalendarContext;
using NauAssist.Backend.Features.Calendar.Google;
using NauAssist.Backend.Features.Chat;
using NauAssist.Backend.Features.Chat.Runs;
using NauAssist.Backend.Features.ChatSearch;
using NauAssist.Backend.Features.Events;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Audit;
using NauAssist.Backend.Features.Infrastructure.Llm;
using NauAssist.Backend.Features.Infrastructure.Llm.Ollama;
using NauAssist.Backend.Features.Infrastructure.Persistence;
using NauAssist.Backend.Features.Infrastructure.Security;
using NauAssist.Backend.Features.Infrastructure.Time;
using NauAssist.Backend.Features.Mail;
using NauAssist.Backend.Features.Mail.Client;
using NauAssist.Backend.Features.Mail.Newsletters;
using NauAssist.Backend.Features.Mail.Rules;
using NauAssist.Backend.Features.Mail.Rules.Tools;
using NauAssist.Backend.Features.Mail.Tools;
using NauAssist.Backend.Features.Rules;
using NauAssist.Backend.Features.Settings;
using NauAssist.Backend.Features.WatchJobs;
using NauAssist.Backend.Features.WatchJobs.Notify;
using NauAssist.Backend.Features.WatchJobs.Tools;
using NauAssist.Backend.Features.Web;
using NauAssist.Backend.Features.Web.Tools;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<PersistenceOptions>(builder.Configuration.GetSection("Persistence"));
builder.Services.Configure<AuthOptions>(builder.Configuration.GetSection("Auth"));
builder.Services.Configure<NetworkOptions>(builder.Configuration.GetSection("Network"));
builder.Services.Configure<AgentOptions>(builder.Configuration.GetSection("Agent"));
builder.Services.Configure<AutonomousAgentOptions>(builder.Configuration.GetSection("AutonomousAgent"));
builder.Services.Configure<TimeOptions>(builder.Configuration.GetSection("Time"));

builder.Services.AddSingleton<AppDb>();
builder.Services.AddSingleton<DbInitializer>();

// Key-Ring, Secret-Verschlüsselung, Forwarded-Header-Vertrauen, Rate-Limits.
builder.AddSecurityHardening();

// Live-Events an die offene PWA (SSE unter /api/events) — Singleton, damit Publisher
// (z.B. WatchJobNotifier) und Subscriber (Endpoint) dieselbe Instanz teilen.
builder.Services.AddSingleton<ProactiveEventBroker>();

// Chat-Läufe: losgelöst vom Request, damit ein Verbindungsabbruch den Agenten nicht stoppt.
builder.Services.AddSingleton(new ChatRunClock(() => DateTimeOffset.UtcNow));
builder.Services.AddSingleton<ChatRunRegistry>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ChatRunRegistry>());
builder.Services.AddSingleton(new ChatStreamOptions());

// User-Kontext: scoped, beide Interfaces auf derselben Instanz. Default = Single-User;
// gesetzt wird er von der Auth-Middleware (HTTP) bzw. vom Scheduler (Background).
builder.Services.AddScoped<UserContextHolder>();
builder.Services.AddScoped<IUserContext>(sp => sp.GetRequiredService<UserContextHolder>());
builder.Services.AddScoped<IUserContextSetter>(sp => sp.GetRequiredService<UserContextHolder>());
builder.Services.AddScoped<UserRepository>();
builder.Services.AddHttpContextAccessor();

// Keycloak-Auth (BFF) ist opt-in — aus heißt: exakt heutiges Single-User-Verhalten.
var authOptions = builder.Configuration.GetSection("Auth").Get<AuthOptions>() ?? new AuthOptions();
if (authOptions.Enabled)
{
    builder.AddBffAuth(authOptions);
}

builder.Services.AddSingleton<Func<DateTimeOffset>>(_ => () => DateTimeOffset.UtcNow);
builder.Services.AddSingleton<TimeZoneInfo>(sp =>
{
    var opts = sp.GetRequiredService<IOptions<TimeOptions>>().Value;
    return TimeZoneInfo.FindSystemTimeZoneById(opts.Zone);
});
builder.Services.AddSingleton<ClockContext>(sp =>
{
    var clock = sp.GetRequiredService<Func<DateTimeOffset>>();
    var zone = sp.GetRequiredService<TimeZoneInfo>();
    return new ClockContext(clock, zone);
});
builder.Services.AddScoped<RuleRepository>();
builder.Services.AddSingleton(sp =>
    new RuleApplicator(sp.GetRequiredService<TimeZoneInfo>()));

// Calendar
builder.Services.AddSingleton<SqliteDataStore>();
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<AuthSessionStore>();
builder.Services.AddScoped<GoogleAuthService>();
builder.Services.AddScoped<GoogleCalendarProvider>();
builder.Services.AddScoped<CalDavCalendarProvider>();
builder.Services.AddScoped<IEventCategoryStore, EventCategoryStore>();
builder.Services.AddScoped<EventCategorizer>();
builder.Services.AddSingleton<CategorizationQueue>();
builder.Services.Configure<CategorizationOptions>(builder.Configuration.GetSection("Categorization"));
builder.Services.AddHostedService<CategorizationScheduler>();
builder.Services.AddScoped<ICalendarProvider>(sp => new CalendarProviderResolver(
    sp.GetRequiredService<IAppSettingsRepository>(),
    () => sp.GetRequiredService<GoogleCalendarProvider>(),
    () => sp.GetRequiredService<CalDavCalendarProvider>()));
builder.Services.AddScoped(sp =>
{
    var settings = sp.GetRequiredService<IAppSettingsRepository>();
    var cal = settings.GetCalendarAsync(CancellationToken.None).GetAwaiter().GetResult();
    return new FreeSlotCalculator(
        sp.GetRequiredService<TimeZoneInfo>(),
        cal.WorkingHoursStart,
        cal.WorkingHoursEnd,
        DayOfWeekFlags.WeekdaysOnly);
});

builder.Services.AddScoped<CalendarContextBuilder>();

// LLM
builder.Services.Configure<OllamaOptions>(builder.Configuration.GetSection("Ollama"));
builder.Services.AddHttpClient(LlmHttp.TrustedClientName);
// LLM-Hosts, die ein User selbst eingetragen hat ⇒ SSRF-gehärtet (kein Zugriff ins interne Netz).
builder.Services.AddHttpClient(LlmHttp.GuardedClientName)
    .ConfigurePrimaryHttpMessageHandler(SsrfGuard.CreateGuardedHandler);
builder.Services.AddScoped<IAppSettingsRepository, AppSettingsRepository>();
builder.Services.AddScoped<ILlmClientFactory, LlmClientFactory>();
builder.Services.AddScoped<ILlmClient>(sp =>
{
    var factory = sp.GetRequiredService<ILlmClientFactory>();
    return factory.CreateAsync(CancellationToken.None).GetAwaiter().GetResult();
});

// Agent-Tools (alle Scoped, weil sie IMediator brauchen)
builder.Services.AddScoped<ITool, LookupFreeSlotsTool>();
builder.Services.AddScoped<ITool, CreateEventTool>();
builder.Services.AddScoped<ITool, DeleteEventTool>();
builder.Services.AddScoped<ITool, UpdateEventTool>();
builder.Services.AddScoped<ITool, GetCalendarRangeTool>();
builder.Services.AddScoped<ITool, ListRulesTool>();
builder.Services.AddScoped<ITool, AddRuleTool>();
builder.Services.AddScoped<ITool, DeleteRuleTool>();
builder.Services.AddScoped<ITool, PresentProposalsTool>();
builder.Services.AddScoped<ITool, GetCurrentTimeTool>();
builder.Services.AddScoped<ITool, SetMailDraftTool>();
builder.Services.AddScoped<AgentRunner>();

// Chat & Audit
builder.Services.AddScoped<MessageRepository>();
builder.Services.AddHostedService<ChatPhotoCleanup>();
builder.Services.AddScoped<ChatTurnContext>();
builder.Services.AddScoped<ChatClearMarkerRepository>();
builder.Services.AddScoped<IChatClearMarkerSource>(sp => sp.GetRequiredService<ChatClearMarkerRepository>());
builder.Services.AddScoped<ChatContextCutoff>(sp => new ChatContextCutoff(
    sp.GetRequiredService<IChatClearMarkerSource>(),
    sp.GetRequiredService<Func<DateTimeOffset>>(),
    sp.GetRequiredService<TimeZoneInfo>()));
builder.Services.AddScoped<AuditLogRepository>();

// Autonomer Agent — Scheduler als Singleton (manueller Trigger + BackgroundService teilen Instanz)
builder.Services.AddScoped<SuggestionRepository>();
builder.Services.AddScoped<SourceAccountRepository>();
builder.Services.AddScoped<SourceCursorRepository>();
builder.Services.AddScoped<ImapClient>();
builder.Services.AddSingleton<MailLogin>();
builder.Services.AddSingleton<MicrosoftOAuth>();
builder.Services.AddHttpClient(MicrosoftOAuth.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(60));
builder.Services.AddScoped<IImapProbe>(sp => sp.GetRequiredService<ImapClient>());
builder.Services.AddScoped<ISourceObserver, ImapObserver>();
builder.Services.AddScoped<ISourceSender, SmtpSender>();

// WhatsApp (opt-in): nur registrieren, wenn aktiviert. Options werden immer gebunden,
// damit der Capabilities-Endpoint den Enabled-Status lesen kann.
builder.Services.Configure<WhatsAppOptions>(
    builder.Configuration.GetSection("AutonomousAgent:WhatsApp"));
var whatsAppOptions = builder.Configuration
    .GetSection("AutonomousAgent:WhatsApp").Get<WhatsAppOptions>() ?? new WhatsAppOptions();
// Besitzer-Zuordnung der Sidecar-Sessions — immer registriert (der Account-Endpoint prüft damit).
builder.Services.AddScoped<WhatsAppSessionRepository>();
if (whatsAppOptions.Enabled)
{
    // Der Sidecar hält die komplette WhatsApp-Session: ohne Shared-Secret wäre er für
    // jeden Container im Netz offen. Deshalb hier hart abbrechen statt still weiterlaufen.
    if (string.IsNullOrWhiteSpace(whatsAppOptions.SharedSecret))
    {
        throw new InvalidOperationException(
            "AutonomousAgent__WhatsApp__SharedSecret fehlt. WhatsApp ist aktiviert, aber ohne Shared-Secret " +
            "wäre der Sidecar ungeschützt. Bitte WHATSAPP_SHARED_SECRET setzen (z.B. `openssl rand -hex 24`).");
    }

    builder.Services.AddHttpClient("WhatsApp", client =>
    {
        client.BaseAddress = new Uri(whatsAppOptions.SidecarBaseUrl.TrimEnd('/') + "/");
        if (!string.IsNullOrEmpty(whatsAppOptions.SharedSecret))
        {
            client.DefaultRequestHeaders.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", whatsAppOptions.SharedSecret);
        }
    });
    builder.Services.AddScoped<IWhatsAppSidecarClient, WhatsAppSidecarClient>();
    builder.Services.AddScoped<ISourceObserver, WhatsAppObserver>();
    builder.Services.AddScoped<ISourceSender, WhatsAppSender>();
    builder.Services.AddScoped<IChatSearchSource, WhatsAppChatSearch>();
}

// Chat-Suche: ein Tool über alle angebundenen Chat-Dienste — nur, wenn es mindestens einen gibt.
if (builder.Services.Any(s => s.ServiceType == typeof(IChatSearchSource)))
{
    builder.Services.AddScoped<ITool, SearchChatsTool>();
    builder.Services.AddScoped<ITool, ViewChatPhotoTool>();
}

builder.Services.AddScoped<IntentClassifier>();
builder.Services.AddScoped<MessageContextFinder>();
builder.Services.AddScoped<DraftReplyGenerator>();
builder.Services.AddScoped<AutonomousReasoner>();
builder.Services.AddScoped<PushSubscriptionRepository>();
// Push-Endpoints kommen vom Browser und sind damit untrusted ⇒ SSRF-gehärteter Client.
builder.Services.AddHttpClient(WebPushSender.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(15))
    .ConfigurePrimaryHttpMessageHandler(SsrfGuard.CreateGuardedHandler);
builder.Services.AddScoped<WebPushSender>();
builder.Services.AddScoped<VapidBootstrapper>();
builder.Services.AddSingleton<AutonomousAgentScheduler>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<AutonomousAgentScheduler>());

// Watch-Jobs (opt-in). Options + Bausteine werden immer registriert (Capabilities/Endpoint-Gating,
// einfache Tests); Scheduler und Chat-Tools nur, wenn das Feature aktiv ist.
builder.Services.Configure<WatchJobOptions>(
    builder.Configuration.GetSection("AutonomousAgent:WatchJobs"));
builder.Services.Configure<WebOptions>(
    builder.Configuration.GetSection("Web"));
var watchJobOptions = builder.Configuration
    .GetSection("AutonomousAgent:WatchJobs").Get<WatchJobOptions>() ?? new WatchJobOptions();

// Web-Suche: direkter HTTP-Aufruf an DuckDuckGo (kein Key, kein Zusatzdienst).
builder.Services.AddHttpClient(DuckDuckGoWebSearch.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        // Sendet Accept-Encoding wie ein Browser und entpackt die Antwort.
        AutomaticDecompression = System.Net.DecompressionMethods.All,
    });
// Fetch beliebiger Ziel-URLs läuft über einen SSRF-gehärteten Client (blockt interne/
// private Adressen, auch über Redirects).
builder.Services.AddHttpClient(HttpWebFetch.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(SsrfGuard.CreateGuardedHandler);
builder.Services.AddScoped<IWebSearch, DuckDuckGoWebSearch>();
builder.Services.AddScoped<IWebFetch, HttpWebFetch>();

// Die Suche braucht keine Einrichtung mehr ⇒ die Web-Chat-Tools sind immer dabei.
builder.Services.AddScoped<ITool, WebSearchTool>();
builder.Services.AddScoped<ITool, FetchWebpageTool>();

builder.Services.AddScoped<WatchJobRepository>();
builder.Services.AddScoped<WatchJudge>();
builder.Services.AddScoped<WatchJobExecutor>();
builder.Services.AddScoped<WatchJobNotifier>();
builder.Services.AddScoped<INotificationChannel, WebPushChannel>();
builder.Services.AddHttpClient(PushoverChannel.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(15));
builder.Services.AddScoped<INotificationChannel, PushoverChannel>();

if (watchJobOptions.Enabled)
{
    builder.Services.AddScoped<ITool, CreateWatchJobTool>();
    builder.Services.AddScoped<ITool, ListWatchJobsTool>();
    builder.Services.AddScoped<ITool, CancelWatchJobTool>();
    builder.Services.AddSingleton<WatchJobScheduler>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<WatchJobScheduler>());
}

// Mail-Assistent (opt-in): Postfach-Spiegel, Einstufung, Hinweise auf unbeantwortete Mails.
// Bausteine werden immer registriert (Capabilities, Tests); der Abgleich im Tick und die
// Chat-Tools nur, wenn das Feature aktiv ist.
builder.Services.Configure<MailOptions>(builder.Configuration.GetSection("AutonomousAgent:Mail"));
var mailOptions = builder.Configuration.GetSection("AutonomousAgent:Mail").Get<MailOptions>() ?? new MailOptions();
builder.Services.AddScoped<IMailGateway, ImapMailGateway>();
builder.Services.AddScoped<MailRepository>();
builder.Services.AddScoped<MailDeletionRepository>();
builder.Services.AddScoped<MailRuleRepository>();
builder.Services.AddScoped<MailRuleEngine>();
builder.Services.AddScoped<MailTriageClassifier>();
builder.Services.AddScoped<UnansweredMailNudger>();
builder.Services.AddScoped<MailAssistant>();
// Mail-Client (Oberfläche): braucht nur ein eingerichtetes Postfach, nicht den Assistenten-Schalter.
builder.Services.AddSingleton<ImapConnectionPool>();
builder.Services.AddScoped<IMailClientGateway, ImapMailClientGateway>();
builder.Services.AddScoped<IMailSender, SmtpMailSender>();
builder.Services.AddSingleton<MicrosoftMailSender>();
builder.Services.AddScoped<MailDraftRepository>();
builder.Services.AddScoped<MailDispatcher>();
builder.Services.AddScoped<MailAiWriter>();
builder.Services.AddScoped<ChatViewBuilder>();
builder.Services.AddScoped<MailAddressBook>();
builder.Services.AddSingleton<MailOutbox>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<MailOutbox>());
// Bild-Adressen stammen aus fremden Mails ⇒ SSRF-gehärteter Client.
builder.Services.AddHttpClient(MailEndpoints.ImageClientName, c => c.Timeout = TimeSpan.FromSeconds(15))
    .ConfigurePrimaryHttpMessageHandler(SsrfGuard.CreateGuardedHandler);
// Newsletter abbestellen: Adressen aus fremden Mails ⇒ SSRF-gehärtet; RFC 8058 sieht weder Weiterleitungen noch Cookies vor.
builder.Services.AddScoped<UnsubscribedSenders>();
builder.Services.AddScoped<NewsletterService>();
builder.Services.AddHttpClient(NewsletterService.HttpClientName, c =>
    {
        c.Timeout = TimeSpan.FromSeconds(20);
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible; List-Unsubscribe)");
    })
    .ConfigurePrimaryHttpMessageHandler(() => SsrfGuard.CreateGuardedHandler(followRedirects: false, useCookies: false));
// Benachrichtigungen: neue Mails und Terminerinnerungen, einstellbar je Nutzer.
builder.Services.AddScoped<NotificationPreferencesRepository>();
builder.Services.AddScoped<UserNotifier>();
builder.Services.AddScoped<NewMailNotifier>();
builder.Services.AddScoped<EventReminder>();
builder.Services.AddSingleton<NotificationScheduler>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<NotificationScheduler>());

if (mailOptions.Enabled)
{
    builder.Services.AddScoped<ITool, ListUnansweredMailsTool>();
    builder.Services.AddScoped<ITool, SearchMailTool>();
    builder.Services.AddScoped<ITool, ReadMailTool>();
    builder.Services.AddScoped<ITool, ListMailFoldersTool>();
    builder.Services.AddScoped<ITool, MoveMailTool>();
    builder.Services.AddScoped<ITool, DismissMailReminderTool>();
    builder.Services.AddScoped<ITool, ProposeMailDeletionTool>();
    builder.Services.AddScoped<ITool, ExecuteMailDeletionTool>();
    builder.Services.AddScoped<ITool, RestoreMailTool>();
    builder.Services.AddScoped<ITool, ShowNewslettersTool>();
    builder.Services.AddScoped<ITool, ListMailRulesTool>();
    builder.Services.AddScoped<ITool, CreateMailRuleTool>();
    builder.Services.AddScoped<ITool, UpdateMailRuleTool>();
    builder.Services.AddScoped<ITool, DeleteMailRuleTool>();
    builder.Services.AddScoped<ITool, ConfirmMailRuleProposalTool>();
}

builder.Services.AddMediator(options =>
{
    options.ServiceLifetime = ServiceLifetime.Scoped;
});

var app = builder.Build();

// Migrationen beim Startup
using (var scope = app.Services.CreateScope())
{
    var initializer = scope.ServiceProvider.GetRequiredService<DbInitializer>();
    initializer.Initialize();

    // Klartext-Bestand (Passwörter, Tokens, API-Keys) nachverschlüsseln — idempotent.
    scope.ServiceProvider.GetRequiredService<SecretMigrator>().EncryptExisting();

    var vapid = scope.ServiceProvider.GetRequiredService<VapidBootstrapper>();
    await vapid.EnsureKeysAsync(CancellationToken.None);
}

// Sub-Command "auth"
if (args.Contains("auth"))
{
    return await GoogleAuthCommand.RunAsync(app.Services, CancellationToken.None);
}

if (!authOptions.Enabled && !app.Environment.IsDevelopment() && !app.Environment.IsEnvironment("Testing"))
{
    app.Logger.LogWarning(
        "Auth ist DEAKTIVIERT (Auth__Enabled=false): die gesamte API ist ohne Login erreichbar. " +
        "Den Port nur an localhost binden oder hinter einem Proxy mit Zugriffsschutz betreiben — " +
        "oder Auth aktivieren (siehe README, Abschnitt Multi-User).");
}

app.UseSecurityHardening();

app.UseDefaultFiles();
app.UseStaticFiles();

if (authOptions.Enabled)
{
    app.UseBffAuth();
    app.MapAuthEndpoints();
}

// Nach der Authentifizierung, damit pro User (statt nur pro IP) limitiert wird.
app.UseRateLimiter();
app.UseMiddleware<LlmNotConfiguredMiddleware>();

app.MapHealthEndpoints();
app.MapRulesEndpoints();
app.MapChatEndpoints();
app.MapSetupEndpoints();
app.MapSettingsEndpoints();
app.MapCalendarAuthEndpoints();
app.MapCalendarEndpoints();
app.MapSuggestionsEndpoints();
app.MapSourceAccountsEndpoints();
app.MapMailEndpoints();
app.MapMicrosoftMailEndpoints();
app.MapMailRulesEndpoints();
app.MapPushEndpoints();
app.MapCapabilitiesEndpoints();
app.MapEventsEndpoints();
if (whatsAppOptions.Enabled)
{
    app.MapWhatsAppSourceEndpoints();
}
if (watchJobOptions.Enabled)
{
    app.MapWatchJobsEndpoints();
}

// Frontend muss vor dem Login laden — es stößt den Redirect zu Keycloak selbst an.
app.MapFallbackToFile("index.html").AllowAnonymous();

await app.RunAsync();
return 0;

// Für WebApplicationFactory<Program>
public partial class Program;
