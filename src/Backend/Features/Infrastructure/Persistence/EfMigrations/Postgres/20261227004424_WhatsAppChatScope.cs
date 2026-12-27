using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NauAssist.Backend.Features.Infrastructure.Persistence.EfMigrations.Postgres;

/// <inheritdoc />
public partial class _20261227004424_WhatsAppChatScope : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "all_direct_chats",
            table: "source_accounts",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "blocklist_json",
            table: "source_accounts",
            type: "text",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "all_direct_chats",
            table: "source_accounts");

        migrationBuilder.DropColumn(
            name: "blocklist_json",
            table: "source_accounts");
    }
}
