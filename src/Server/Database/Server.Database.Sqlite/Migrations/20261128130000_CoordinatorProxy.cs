using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Server.Database.Sqlite.Migrations
{
    /// <summary>
    /// Link previews can be turned off per coordinator (on to start with), and a SOCKS5 proxy for outgoing
    /// requests with the route of every service through it (0 = straight). Written by hand, with no target model:
    /// the model snapshot is updated alongside.
    /// </summary>
    [DbContext(typeof(ServerDbContext))]
    [Migration("20261128130000_CoordinatorProxy")]
    public partial class CoordinatorProxy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AreLinkPreviewsEnabled",
                table: "CoordinatorInstances",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "ProxyHost",
                table: "CoordinatorInstances",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ProxyPort",
                table: "CoordinatorInstances",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "ProxyUsername",
                table: "CoordinatorInstances",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProxyPassword",
                table: "CoordinatorInstances",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ProxyRemoteDns",
                table: "CoordinatorInstances",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "ProxyLinkPreviews",
                table: "CoordinatorInstances",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "ProxyPushFcm",
                table: "CoordinatorInstances",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "ProxyPushRelay",
                table: "CoordinatorInstances",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Plain SQL, as EF refuses to drop columns of SQLite without a target model
            migrationBuilder.Sql("ALTER TABLE \"CoordinatorInstances\" DROP COLUMN \"AreLinkPreviewsEnabled\";");
            migrationBuilder.Sql("ALTER TABLE \"CoordinatorInstances\" DROP COLUMN \"ProxyHost\";");
            migrationBuilder.Sql("ALTER TABLE \"CoordinatorInstances\" DROP COLUMN \"ProxyPort\";");
            migrationBuilder.Sql("ALTER TABLE \"CoordinatorInstances\" DROP COLUMN \"ProxyUsername\";");
            migrationBuilder.Sql("ALTER TABLE \"CoordinatorInstances\" DROP COLUMN \"ProxyPassword\";");
            migrationBuilder.Sql("ALTER TABLE \"CoordinatorInstances\" DROP COLUMN \"ProxyRemoteDns\";");
            migrationBuilder.Sql("ALTER TABLE \"CoordinatorInstances\" DROP COLUMN \"ProxyLinkPreviews\";");
            migrationBuilder.Sql("ALTER TABLE \"CoordinatorInstances\" DROP COLUMN \"ProxyPushFcm\";");
            migrationBuilder.Sql("ALTER TABLE \"CoordinatorInstances\" DROP COLUMN \"ProxyPushRelay\";");
        }
    }
}
