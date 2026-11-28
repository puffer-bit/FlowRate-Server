using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Server.Database.PostgreSql.Migrations
{
    /// <summary>
    /// Link previews can be turned off per coordinator (on to start with), and a SOCKS5 proxy for outgoing
    /// requests with the route of every service through it (0 = straight). Written by hand, with no target model:
    /// the model snapshot is updated alongside.
    /// </summary>
    [DbContext(typeof(ServerDbContext))]
    [Migration("20261128130010_CoordinatorProxy")]
    public partial class CoordinatorProxy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AreLinkPreviewsEnabled",
                table: "CoordinatorInstances",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "ProxyHost",
                table: "CoordinatorInstances",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ProxyPort",
                table: "CoordinatorInstances",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "ProxyUsername",
                table: "CoordinatorInstances",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProxyPassword",
                table: "CoordinatorInstances",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ProxyRemoteDns",
                table: "CoordinatorInstances",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "ProxyLinkPreviews",
                table: "CoordinatorInstances",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "ProxyPushFcm",
                table: "CoordinatorInstances",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "ProxyPushRelay",
                table: "CoordinatorInstances",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "AreLinkPreviewsEnabled", table: "CoordinatorInstances");
            migrationBuilder.DropColumn(name: "ProxyHost", table: "CoordinatorInstances");
            migrationBuilder.DropColumn(name: "ProxyPort", table: "CoordinatorInstances");
            migrationBuilder.DropColumn(name: "ProxyUsername", table: "CoordinatorInstances");
            migrationBuilder.DropColumn(name: "ProxyPassword", table: "CoordinatorInstances");
            migrationBuilder.DropColumn(name: "ProxyRemoteDns", table: "CoordinatorInstances");
            migrationBuilder.DropColumn(name: "ProxyLinkPreviews", table: "CoordinatorInstances");
            migrationBuilder.DropColumn(name: "ProxyPushFcm", table: "CoordinatorInstances");
            migrationBuilder.DropColumn(name: "ProxyPushRelay", table: "CoordinatorInstances");
        }
    }
}
