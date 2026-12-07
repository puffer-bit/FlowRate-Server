using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Server.Database.Sqlite.Migrations
{
    /// <summary>
    /// Certificates and domains: the public host of a coordinator, the certificate choice of the panel and of each
    /// coordinator, and the ACME account. Written by hand, with no target model: the model snapshot is updated
    /// alongside.
    /// </summary>
    [DbContext(typeof(ServerDbContext))]
    [Migration("20261207120000_Certificates")]
    public partial class Certificates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PublicHost",
                table: "CoordinatorInstances",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CertificateSettings",
                columns: table => new
                {
                    Owner = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Source = table.Column<int>(type: "INTEGER", nullable: false),
                    CertificatePath = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    KeyPath = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    Domain = table.Column<string>(type: "TEXT", maxLength: 253, nullable: true),
                    AcmeLastAttemptAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    AcmeLastError = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CertificateSettings", x => x.Owner);
                });

            migrationBuilder.CreateTable(
                name: "AcmeSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false),
                    Email = table.Column<string>(type: "TEXT", maxLength: 254, nullable: true),
                    UseStaging = table.Column<bool>(type: "INTEGER", nullable: false),
                    ChallengePort = table.Column<int>(type: "INTEGER", nullable: false),
                    TermsAccepted = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AcmeSettings", x => x.Id);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "AcmeSettings");
            migrationBuilder.DropTable(name: "CertificateSettings");
            // Plain SQL, as EF refuses to drop columns of SQLite without a target model
            migrationBuilder.Sql("ALTER TABLE \"CoordinatorInstances\" DROP COLUMN \"PublicHost\";");
        }
    }
}
