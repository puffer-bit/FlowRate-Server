using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Server.Database.Sqlite.Migrations
{
    /// <summary>
    /// The id the author's client gives a message, unique per chat and author, so a message sent again is
    /// found instead of stored twice. Older messages keep NULL. Written by hand, with no target model: the
    /// model snapshot is updated alongside.
    /// </summary>
    [DbContext(typeof(ServerDbContext))]
    [Migration("20261128120000_ClientMessageIds")]
    public partial class ClientMessageIds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ClientMessageId",
                table: "ChatMessages",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ChatMessages_ChatId_SenderUserId_ClientMessageId",
                table: "ChatMessages",
                columns: new[] { "ChatId", "SenderUserId", "ClientMessageId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Plain SQL: with no target model EF can neither rebuild the table nor tell that the dropped index was
            // the last one on the column, and refuses the drop; SQLite drops a column no index uses by itself
            migrationBuilder.Sql("DROP INDEX \"IX_ChatMessages_ChatId_SenderUserId_ClientMessageId\";");
            migrationBuilder.Sql("ALTER TABLE \"ChatMessages\" DROP COLUMN \"ClientMessageId\";");
        }
    }
}
