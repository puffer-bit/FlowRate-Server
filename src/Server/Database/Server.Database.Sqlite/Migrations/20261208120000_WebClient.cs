using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Server.Database.Sqlite.Migrations
{
    /// <summary>
    /// A coordinator serves the browser client at /app, off for every coordinator there is. Written by hand, with no
    /// target model: the model snapshot is updated alongside.
    /// </summary>
    [DbContext(typeof(ServerDbContext))]
    [Migration("20261208120000_WebClient")]
    public partial class WebClient : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsWebClientEnabled",
                table: "CoordinatorInstances",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Plain SQL, as EF refuses to drop columns of SQLite without a target model
            migrationBuilder.Sql("ALTER TABLE \"CoordinatorInstances\" DROP COLUMN \"IsWebClientEnabled\";");
        }
    }
}
