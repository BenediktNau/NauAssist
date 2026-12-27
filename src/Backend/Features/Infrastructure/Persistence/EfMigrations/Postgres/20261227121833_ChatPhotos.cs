using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace NauAssist.Backend.Features.Infrastructure.Persistence.EfMigrations.Postgres;

/// <inheritdoc />
public partial class _20261227121833_ChatPhotos : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "message_images",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                user_id = table.Column<string>(type: "text", nullable: false),
                message_id = table.Column<long>(type: "bigint", nullable: false),
                content_type = table.Column<string>(type: "text", nullable: false),
                data = table.Column<byte[]>(type: "bytea", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_message_images", x => x.id);
                table.ForeignKey(
                    name: "FK_message_images_messages_message_id",
                    column: x => x.message_id,
                    principalTable: "messages",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "idx_message_images_created",
            table: "message_images",
            column: "created_at");

        migrationBuilder.CreateIndex(
            name: "idx_message_images_user_message",
            table: "message_images",
            columns: new[] { "user_id", "message_id" });

        migrationBuilder.CreateIndex(
            name: "IX_message_images_message_id",
            table: "message_images",
            column: "message_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "message_images");
    }
}
