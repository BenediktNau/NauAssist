using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NauAssist.Backend.Features.Infrastructure.Persistence.EfMigrations.Sqlite;

/// <inheritdoc />
public partial class _20261219131806_MailRules : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "rule_attempts",
            table: "mail_messages",
            type: "INTEGER",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<string>(
            name: "rule_importance",
            table: "mail_messages",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "rules_checked_at",
            table: "mail_messages",
            type: "TEXT",
            nullable: true);

        // Bestand gilt als geprüft: Regeln greifen nur für Mails, die nach der Einführung gespiegelt werden.
        migrationBuilder.Sql(
            "UPDATE mail_messages SET rules_checked_at = '2026-12-19T00:00:00+00:00' WHERE rules_checked_at IS NULL;");

        migrationBuilder.CreateTable(
            name: "mail_rule_log",
            columns: table => new
            {
                id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                user_id = table.Column<string>(type: "TEXT", nullable: false),
                rule_id = table.Column<long>(type: "INTEGER", nullable: false),
                rule_name = table.Column<string>(type: "TEXT", nullable: false),
                account_id = table.Column<long>(type: "INTEGER", nullable: false),
                mail_key = table.Column<string>(type: "TEXT", nullable: false),
                message_id = table.Column<string>(type: "TEXT", nullable: true),
                subject = table.Column<string>(type: "TEXT", nullable: false),
                from_address = table.Column<string>(type: "TEXT", nullable: false),
                actions = table.Column<string>(type: "TEXT", nullable: false),
                source_folder = table.Column<string>(type: "TEXT", nullable: false),
                target_folder = table.Column<string>(type: "TEXT", nullable: true),
                applied_at = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_mail_rule_log", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "mail_rule_proposals",
            columns: table => new
            {
                id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                user_id = table.Column<string>(type: "TEXT", nullable: false),
                kind = table.Column<string>(type: "TEXT", nullable: false),
                rule_id = table.Column<long>(type: "INTEGER", nullable: true),
                payload_json = table.Column<string>(type: "TEXT", nullable: false),
                status = table.Column<string>(type: "TEXT", nullable: false),
                created_at = table.Column<string>(type: "TEXT", nullable: false),
                executed_at = table.Column<string>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_mail_rule_proposals", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "mail_rules",
            columns: table => new
            {
                id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                user_id = table.Column<string>(type: "TEXT", nullable: false),
                name = table.Column<string>(type: "TEXT", nullable: false),
                account_id = table.Column<long>(type: "INTEGER", nullable: true),
                priority = table.Column<int>(type: "INTEGER", nullable: false),
                enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                from_address = table.Column<string>(type: "TEXT", nullable: true),
                from_domain = table.Column<string>(type: "TEXT", nullable: true),
                to_contains = table.Column<string>(type: "TEXT", nullable: true),
                subject_contains = table.Column<string>(type: "TEXT", nullable: true),
                move_to_folder = table.Column<string>(type: "TEXT", nullable: true),
                mark_seen = table.Column<bool>(type: "INTEGER", nullable: false),
                set_importance = table.Column<string>(type: "TEXT", nullable: true),
                effective_from = table.Column<string>(type: "TEXT", nullable: false),
                created_at = table.Column<string>(type: "TEXT", nullable: false),
                updated_at = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_mail_rules", x => x.id);
            });

        migrationBuilder.CreateIndex(
            name: "ix_mail_messages_rules",
            table: "mail_messages",
            columns: new[] { "user_id", "direction", "rules_checked_at" });

        migrationBuilder.CreateIndex(
            name: "ix_mail_rule_log_key",
            table: "mail_rule_log",
            columns: new[] { "user_id", "rule_id", "account_id", "mail_key" });

        migrationBuilder.CreateIndex(
            name: "ix_mail_rules_user",
            table: "mail_rules",
            column: "user_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "mail_rule_log");

        migrationBuilder.DropTable(
            name: "mail_rule_proposals");

        migrationBuilder.DropTable(
            name: "mail_rules");

        migrationBuilder.DropIndex(
            name: "ix_mail_messages_rules",
            table: "mail_messages");

        migrationBuilder.DropColumn(
            name: "rule_attempts",
            table: "mail_messages");

        migrationBuilder.DropColumn(
            name: "rule_importance",
            table: "mail_messages");

        migrationBuilder.DropColumn(
            name: "rules_checked_at",
            table: "mail_messages");
    }
}
