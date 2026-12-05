using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Server.Database.Sqlite.Migrations
{
    /// <summary>
    /// Freezing for a while: when the freeze of a user ends by itself, null for a freeze until reinstated. Written by
    /// hand, with no target model: the model snapshot is updated alongside.
    /// </summary>
    [DbContext(typeof(ServerDbContext))]
    [Migration("20261205120000_FreezeUntil")]
    public partial class FreezeUntil : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "FrozenUntil",
                table: "UserEntities",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Plain SQL, as EF refuses to drop columns of SQLite without a target model
            migrationBuilder.Sql("ALTER TABLE \"UserEntities\" DROP COLUMN \"FrozenUntil\";");
        }
    }
}
