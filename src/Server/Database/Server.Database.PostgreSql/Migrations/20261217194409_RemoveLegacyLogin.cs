using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Server.Database.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class RemoveLegacyLogin : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Sessions of protocol 3 have a token and no device key: nothing logs in with them any more
            migrationBuilder.Sql("""DELETE FROM "UserSessions" WHERE "PublicKey" IS NULL;""");

            migrationBuilder.DropIndex(
                name: "IX_UserSessions_PreviousTokenHash",
                table: "UserSessions");

            migrationBuilder.DropIndex(
                name: "IX_UserSessions_TokenHash",
                table: "UserSessions");

            migrationBuilder.DropIndex(
                name: "IX_UserEntities_CoordinatorInstanceId_IdentityHash",
                table: "UserEntities");

            migrationBuilder.DropColumn(
                name: "PreviousTokenHash",
                table: "UserSessions");

            migrationBuilder.DropColumn(
                name: "TokenHash",
                table: "UserSessions");

            migrationBuilder.DropColumn(
                name: "IdentityHash",
                table: "UserEntities");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<byte[]>(
                name: "PreviousTokenHash",
                table: "UserSessions",
                type: "bytea",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "TokenHash",
                table: "UserSessions",
                type: "bytea",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "IdentityHash",
                table: "UserEntities",
                type: "bytea",
                maxLength: 32,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_UserSessions_PreviousTokenHash",
                table: "UserSessions",
                column: "PreviousTokenHash");

            migrationBuilder.CreateIndex(
                name: "IX_UserSessions_TokenHash",
                table: "UserSessions",
                column: "TokenHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_UserEntities_CoordinatorInstanceId_IdentityHash",
                table: "UserEntities",
                columns: new[] { "CoordinatorInstanceId", "IdentityHash" });
        }
    }
}
