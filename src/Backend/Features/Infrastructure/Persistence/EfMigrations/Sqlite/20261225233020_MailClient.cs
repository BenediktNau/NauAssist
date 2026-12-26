using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NauAssist.Backend.Features.Infrastructure.Persistence.EfMigrations.Sqlite;

/// <inheritdoc />
public partial class _20261225233020_MailClient : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "color",
            table: "source_accounts",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "forward_confirmed_at",
            table: "mail_rules",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "forward_to",
            table: "mail_rules",
            type: "TEXT",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "mail_drafts",
            columns: table => new
            {
                id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                user_id = table.Column<string>(type: "TEXT", nullable: false),
                account_id = table.Column<long>(type: "INTEGER", nullable: false),
                status = table.Column<string>(type: "TEXT", nullable: false),
                content_json = table.Column<string>(type: "TEXT", nullable: false),
                send_at = table.Column<string>(type: "TEXT", nullable: true),
                error = table.Column<string>(type: "TEXT", nullable: true),
                created_at = table.Column<string>(type: "TEXT", nullable: false),
                updated_at = table.Column<string>(type: "TEXT", nullable: false)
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
