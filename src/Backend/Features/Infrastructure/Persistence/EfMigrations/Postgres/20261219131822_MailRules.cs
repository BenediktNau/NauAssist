using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace NauAssist.Backend.Features.Infrastructure.Persistence.EfMigrations.Postgres;

/// <inheritdoc />
public partial class _20261219131822_MailRules : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "rule_attempts",
            table: "mail_messages",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<string>(
            name: "rule_importance",
            table: "mail_messages",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "rules_checked_at",
            table: "mail_messages",
            type: "timestamp with time zone",
            nullable: true);

        // Bestand gilt als geprüft: Regeln greifen nur für Mails, die nach der Einführung gespiegelt werden.
        migrationBuilder.Sql(
            "UPDATE mail_messages SET rules_checked_at = '2026-12-19T00:00:00+00:00' WHERE rules_checked_at IS NULL;");

        migrationBuilder.CreateTable(
            name: "mail_rule_log",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                user_id = table.Column<string>(type: "text", nullable: false),
                rule_id = table.Column<long>(type: "bigint", nullable: false),
                rule_name = table.Column<string>(type: "text", nullable: false),
                account_id = table.Column<long>(type: "bigint", nullable: false),
                mail_key = table.Column<string>(type: "text", nullable: false),
                message_id = table.Column<string>(type: "text", nullable: true),
                subject = table.Column<string>(type: "text", nullable: false),
                from_address = table.Column<string>(type: "text", nullable: false),
                actions = table.Column<string>(type: "text", nullable: false),
                source_folder = table.Column<string>(type: "text", nullable: false),
                target_folder = table.Column<string>(type: "text", nullable: true),
                applied_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_mail_rule_log", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "mail_rule_proposals",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                user_id = table.Column<string>(type: "text", nullable: false),
                kind = table.Column<string>(type: "text", nullable: false),
                rule_id = table.Column<long>(type: "bigint", nullable: true),
                payload_json = table.Column<string>(type: "text", nullable: false),
                status = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                executed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_mail_rule_proposals", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "mail_rules",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                user_id = table.Column<string>(type: "text", nullable: false),
                name = table.Column<string>(type: "text", nullable: false),
                account_id = table.Column<long>(type: "bigint", nullable: true),
                priority = table.Column<int>(type: "integer", nullable: false),
                enabled = table.Column<bool>(type: "boolean", nullable: false),
                from_address = table.Column<string>(type: "text", nullable: true),
                from_domain = table.Column<string>(type: "text", nullable: true),
                to_contains = table.Column<string>(type: "text", nullable: true),
                subject_contains = table.Column<string>(type: "text", nullable: true),
                move_to_folder = table.Column<string>(type: "text", nullable: true),
                mark_seen = table.Column<bool>(type: "boolean", nullable: false),
                set_importance = table.Column<string>(type: "text", nullable: true),
                effective_from = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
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
