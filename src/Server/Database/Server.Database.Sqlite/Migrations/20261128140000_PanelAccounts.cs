using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Server.Database.Sqlite.Migrations
{
    /// <summary>
    /// Control panel accounts and their signed-in browsers, and the orchestrator setting that makes one-time codes
    /// required for all of them. Written by hand, with no target model: the model snapshot is updated alongside.
    /// </summary>
    [DbContext(typeof(ServerDbContext))]
    [Migration("20261128140000_PanelAccounts")]
    public partial class PanelAccounts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "PanelRequiresTwoFactor",
                table: "OrchestratorInstance",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "PanelAccounts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Username = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    NormalizedUsername = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    PasswordHash = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    TwoFactorSecret = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    PendingTwoFactorSecret = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    LastTwoFactorStep = table.Column<long>(type: "INTEGER", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LastLoginAt = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PanelAccounts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PanelSessions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    AccountId = table.Column<Guid>(type: "TEXT", nullable: false),
                    TokenHash = table.Column<byte[]>(type: "BLOB", maxLength: 32, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LastUsedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Address = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    UserAgent = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PanelSessions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PanelSessions_PanelAccounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "PanelAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PanelAccounts_NormalizedUsername",
                table: "PanelAccounts",
                column: "NormalizedUsername",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PanelSessions_AccountId",
                table: "PanelSessions",
                column: "AccountId");

            migrationBuilder.CreateIndex(
                name: "IX_PanelSessions_TokenHash",
                table: "PanelSessions",
                column: "TokenHash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "PanelSessions");
            migrationBuilder.DropTable(name: "PanelAccounts");
            // Plain SQL, as EF refuses to drop columns of SQLite without a target model
            migrationBuilder.Sql("ALTER TABLE \"OrchestratorInstance\" DROP COLUMN \"PanelRequiresTwoFactor\";");
        }
    }
}
