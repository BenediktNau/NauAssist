using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using NauAssist.Backend.Features.Infrastructure.Auth;

namespace NauAssist.Backend.Features.Infrastructure.Persistence;

/// <summary>
/// Das eine Datenmodell von NauAssist. Tabellen- und Spaltennamen entsprechen dem bisherigen
/// SQLite-Schema (snake_case), damit bestehende Datenbanken ohne Datenumzug weiterlaufen.
/// Pro Datenbank-Provider gibt es eine abgeleitete Klasse mit eigenem Migrations-Satz.
/// </summary>
public abstract class NauAssistDbContext : DbContext
{
    protected NauAssistDbContext(DbContextOptions options) : base(options) { }

    public DbSet<AppSettingRow> AppSettings => Set<AppSettingRow>();
    public DbSet<UserSettingRow> UserSettings => Set<UserSettingRow>();
    public DbSet<UserRow> Users => Set<UserRow>();
    public DbSet<MessageRow> Messages => Set<MessageRow>();
    public DbSet<MessageImageRow> MessageImages => Set<MessageImageRow>();
    public DbSet<ChatClearMarkerRow> ChatClearMarkers => Set<ChatClearMarkerRow>();
    public DbSet<AuditLogRow> AuditLog => Set<AuditLogRow>();
    public DbSet<RuleRow> Rules => Set<RuleRow>();
    public DbSet<GoogleOAuthRow> GoogleOAuth => Set<GoogleOAuthRow>();
    public DbSet<SuggestionRow> Suggestions => Set<SuggestionRow>();
    public DbSet<SourceAccountRow> SourceAccounts => Set<SourceAccountRow>();
    public DbSet<SourceCursorRow> SourceCursors => Set<SourceCursorRow>();
    public DbSet<PushSubscriptionRow> PushSubscriptions => Set<PushSubscriptionRow>();
    public DbSet<WatchJobRow> WatchJobs => Set<WatchJobRow>();
    public DbSet<MailMessageRow> MailMessages => Set<MailMessageRow>();
    public DbSet<MailDeletionRequestRow> MailDeletionRequests => Set<MailDeletionRequestRow>();
    public DbSet<MailTrashLogRow> MailTrashLog => Set<MailTrashLogRow>();
    public DbSet<MailRuleRow> MailRules => Set<MailRuleRow>();
    public DbSet<MailDraftRow> MailDrafts => Set<MailDraftRow>();
    public DbSet<MailRuleLogRow> MailRuleLog => Set<MailRuleLogRow>();
    public DbSet<MailRuleProposalRow> MailRuleProposals => Set<MailRuleProposalRow>();
    public DbSet<WhatsAppSessionRow> WhatsAppSessions => Set<WhatsAppSessionRow>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<AppSettingRow>(e =>
        {
            e.ToTable("app_settings");
            e.HasKey(x => x.Key);
            e.HasData(DefaultAppSettings.Select(kv => new AppSettingRow { Key = kv.Key, Value = kv.Value }));
        });

        b.Entity<UserSettingRow>(e =>
        {
            e.ToTable("user_settings");
            e.HasKey(x => new { x.UserId, x.Key });
        });

        b.Entity<UserRow>(e =>
        {
            e.ToTable("users");
            e.HasKey(x => x.Id);
            e.HasData(new UserRow
            {
                Id = DefaultUser.Id,
                Username = "default",
                CreatedAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            });
        });

        b.Entity<MessageRow>(e =>
        {
            e.ToTable("messages");
            e.HasIndex(x => new { x.UserId, x.SessionId, x.CreatedAt }).HasDatabaseName("idx_messages_session_created");
        });

        b.Entity<MessageImageRow>(e =>
        {
            e.ToTable("message_images");
            e.HasIndex(x => new { x.UserId, x.MessageId }).HasDatabaseName("idx_message_images_user_message");
            e.HasIndex(x => x.CreatedAt).HasDatabaseName("idx_message_images_created");
            e.HasOne<MessageRow>().WithMany().HasForeignKey(x => x.MessageId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ChatClearMarkerRow>(e =>
        {
            e.ToTable("chat_clear_markers");
            e.HasIndex(x => new { x.UserId, x.SessionId, x.CreatedAt }).HasDatabaseName("idx_clear_markers_session_created");
        });

        b.Entity<AuditLogRow>(e =>
        {
            e.ToTable("audit_log");
            e.HasIndex(x => new { x.UserId, x.CreatedAt }).HasDatabaseName("idx_audit_created");
            e.HasIndex(x => x.TriggeringMessageId).HasDatabaseName("ix_audit_log_message");
            e.HasOne<MessageRow>().WithMany().HasForeignKey(x => x.TriggeringMessageId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<RuleRow>(e =>
        {
            e.ToTable("rules");
            e.Property(x => x.UserId).HasDefaultValue(DefaultUser.Id);
            e.HasIndex(x => x.CreatedAt).HasDatabaseName("idx_rules_created_at");
            e.HasIndex(x => new { x.UserId, x.CreatedAt }).HasDatabaseName("idx_rules_user_created");
        });

        b.Entity<GoogleOAuthRow>(e =>
        {
            e.ToTable("google_oauth");
            e.HasKey(x => x.Key);
        });

        b.Entity<SuggestionRow>(e =>
        {
            e.ToTable("suggestions");
            e.HasIndex(x => new { x.UserId, x.Source, x.SourceRef }).HasDatabaseName("idx_suggestions_source_ref");
            e.HasIndex(x => new { x.UserId, x.Status, x.CreatedAt })
                .IsDescending(false, false, true)
                .HasDatabaseName("idx_suggestions_status_created");
        });

        b.Entity<SourceAccountRow>(e =>
        {
            e.ToTable("source_accounts");
            e.HasIndex(x => new { x.UserId, x.Kind, x.Enabled }).HasDatabaseName("idx_source_accounts_kind");
        });

        b.Entity<SourceCursorRow>(e =>
        {
            e.ToTable("source_cursors");
            e.HasKey(x => new { x.UserId, x.Source, x.AccountId });
            e.Property(x => x.AccountId).ValueGeneratedNever();
        });

        b.Entity<PushSubscriptionRow>(e =>
        {
            e.ToTable("web_push_subscriptions");
            e.HasIndex(x => x.Endpoint).IsUnique().HasDatabaseName("ux_web_push_endpoint");
            e.HasIndex(x => x.UserId).HasDatabaseName("idx_web_push_user");
        });

        b.Entity<WatchJobRow>(e =>
        {
            e.ToTable("watch_jobs");
            e.HasIndex(x => new { x.UserId, x.Status, x.NextDueAt }).HasDatabaseName("ix_watch_jobs_due");
        });

        b.Entity<MailMessageRow>(e =>
        {
            e.ToTable("mail_messages");
            e.HasIndex(x => new { x.UserId, x.AccountId, x.Folder, x.UidValidity, x.Uid })
                .IsUnique().HasDatabaseName("ux_mail_messages_key");
            e.HasIndex(x => new { x.UserId, x.Direction, x.NeedsReply, x.RepliedAt }).HasDatabaseName("ix_mail_messages_open");
            e.HasIndex(x => new { x.UserId, x.MessageId }).HasDatabaseName("ix_mail_messages_msgid");
            e.HasIndex(x => new { x.UserId, x.Direction, x.RulesCheckedAt }).HasDatabaseName("ix_mail_messages_rules");
        });

        b.Entity<MailRuleRow>(e =>
        {
            e.ToTable("mail_rules");
            e.HasIndex(x => x.UserId).HasDatabaseName("ix_mail_rules_user");
        });

        b.Entity<MailDraftRow>(e =>
        {
            e.ToTable("mail_drafts");
            e.HasIndex(x => x.UserId).HasDatabaseName("ix_mail_drafts_user");
            e.HasIndex(x => x.Status).HasDatabaseName("ix_mail_drafts_status");
        });

        b.Entity<MailRuleLogRow>(e =>
        {
            e.ToTable("mail_rule_log");
            e.HasIndex(x => new { x.UserId, x.RuleId, x.AccountId, x.MailKey }).HasDatabaseName("ix_mail_rule_log_key");
        });

        b.Entity<MailRuleProposalRow>(e => e.ToTable("mail_rule_proposals"));

        b.Entity<MailDeletionRequestRow>(e => e.ToTable("mail_deletion_requests"));

        b.Entity<MailTrashLogRow>(e =>
        {
            e.ToTable("mail_trash_log");
            e.HasIndex(x => new { x.UserId, x.AccountId, x.MessageId }).HasDatabaseName("ix_mail_trash_log_msgid");
        });

        b.Entity<WhatsAppSessionRow>(e =>
        {
            e.ToTable("whatsapp_sessions");
            e.HasKey(x => x.SessionId);
            e.HasIndex(x => x.UserId).HasDatabaseName("idx_whatsapp_sessions_user");
        });

        // Spaltennamen einheitlich snake_case (UserId -> user_id), passend zum bisherigen Schema.
        foreach (var entity in b.Model.GetEntityTypes())
        {
            foreach (var property in entity.GetProperties())
            {
                property.SetColumnName(ToSnakeCase(property.Name));
            }
        }
    }

    /// <summary>Werte, die das bisherige Schema per Migration vorbelegt hat.</summary>
    internal static readonly IReadOnlyList<KeyValuePair<string, string>> DefaultAppSettings =
    [
        new("llm.ollama.model", "gemma4:26b"),
        new("ollama.host", "http://localhost:11434"),
        new("ollama.api_key", ""),
        new("ollama.num_ctx", "16384"),
        new("ollama.temperature", "0.3"),
        new("calendar.google.client_id", ""),
        new("calendar.google.client_secret", ""),
        new("calendar.google.calendar_id", "primary"),
        new("calendar.working_hours_start", "09:00"),
        new("calendar.working_hours_end", "18:00"),
        new("calendar.default_duration_min", "60"),
        new("calendar.search_horizon_days", "14"),
        new("llm.system_prompt", ""),
        new("push.vapid_public_key", ""),
        new("push.vapid_private_key", ""),
        new("push.vapid_subject", "mailto:agent@nauassist.local"),
    ];

    internal static string ToSnakeCase(string name)
    {
        var sb = new StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (char.IsUpper(c))
            {
                // Neue Wortgrenze nur vor einem Großbuchstaben, dem ein Kleinbuchstabe/Ziffer vorausgeht
                // (P256dh -> p256dh, UserId -> user_id).
                if (i > 0 && char.IsLower(name[i - 1])) sb.Append('_');
                sb.Append(char.ToLowerInvariant(c));
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }
}

/// <summary>
/// SQLite-Variante. Zeitstempel liegen wie bisher als ISO-8601-Text in UTC vor — so bleiben
/// bestehende Daten lesbar und Vergleiche/Sortierungen funktionieren als Textvergleich.
/// </summary>
public sealed class SqliteNauAssistDbContext : NauAssistDbContext
{
    public SqliteNauAssistDbContext(DbContextOptions<SqliteNauAssistDbContext> options) : base(options) { }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<IsoUtcTextConverter>();
    }

    private sealed class IsoUtcTextConverter : ValueConverter<DateTimeOffset, string>
    {
        public IsoUtcTextConverter() : base(
            v => v.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            s => Parse(s))
        {
        }

        private static DateTimeOffset Parse(string s) =>
            DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var v)
                ? v
                : DateTimeOffset.MinValue;
    }
}

/// <summary>PostgreSQL-Variante. Zeitstempel sind echte <c>timestamptz</c>-Spalten (immer UTC).</summary>
public sealed class PostgresNauAssistDbContext : NauAssistDbContext
{
    public PostgresNauAssistDbContext(DbContextOptions<PostgresNauAssistDbContext> options) : base(options) { }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcConverter>();
    }

    // Npgsql akzeptiert für timestamptz nur Offset 0.
    private sealed class UtcConverter : ValueConverter<DateTimeOffset, DateTimeOffset>
    {
        public UtcConverter() : base(v => v.ToUniversalTime(), v => v)
        {
        }
    }
}
