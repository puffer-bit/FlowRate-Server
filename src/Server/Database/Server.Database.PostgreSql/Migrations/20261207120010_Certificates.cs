using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Server.Database.PostgreSql.Migrations
{
    /// <summary>
    /// Certificates and domains: the public host of a coordinator, the certificate choice of the panel and of each
    /// coordinator, and the ACME account. Written by hand, with no target model: the model snapshot is updated
    /// alongside.
    /// </summary>
    [DbContext(typeof(ServerDbContext))]
    [Migration("20261207120010_Certificates")]
    public partial class Certificates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PublicHost",
                table: "CoordinatorInstances",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CertificateSettings",
                columns: table => new
                {
                    Owner = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Source = table.Column<int>(type: "integer", nullable: false),
                    CertificatePath = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
                    KeyPath = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
                    Domain = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: true),
                    AcmeLastAttemptAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    AcmeLastError = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CertificateSettings", x => x.Owner);
                });

            migrationBuilder.CreateTable(
                name: "AcmeSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    Email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                    UseStaging = table.Column<bool>(type: "boolean", nullable: false),
                    ChallengePort = table.Column<int>(type: "integer", nullable: false),
                    TermsAccepted = table.Column<bool>(type: "boolean", nullable: false)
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
            migrationBuilder.DropColumn(name: "PublicHost", table: "CoordinatorInstances");
        }
    }
}
