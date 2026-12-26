using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace NauAssist.Backend.Features.Infrastructure.Persistence.EfMigrations.Postgres;

/// <inheritdoc />
public partial class _20261225233023_MailClient : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "color",
            table: "source_accounts",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "forward_confirmed_at",
            table: "mail_rules",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "forward_to",
            table: "mail_rules",
            type: "text",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "mail_drafts",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                user_id = table.Column<string>(type: "text", nullable: false),
                account_id = table.Column<long>(type: "bigint", nullable: false),
                status = table.Column<string>(type: "text", nullable: false),
                content_json = table.Column<string>(type: "text", nullable: false),
                send_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                error = table.Column<string>(type: "text", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_mail_drafts", x => x.id);
            });

        migrationBuilder.CreateIndex(
            name: "ix_mail_drafts_status",
            table: "mail_drafts",
            column: "status");

        migrationBuilder.CreateIndex(
            name: "ix_mail_drafts_user",
            table: "mail_drafts",
            column: "user_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "mail_drafts");

        migrationBuilder.DropColumn(
            name: "color",
            table: "source_accounts");

        migrationBuilder.DropColumn(
            name: "forward_confirmed_at",
            table: "mail_rules");

        migrationBuilder.DropColumn(
            name: "forward_to",
            table: "mail_rules");
    }
}
