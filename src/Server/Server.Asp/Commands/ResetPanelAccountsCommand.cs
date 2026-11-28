using Microsoft.EntityFrameworkCore;
using Server.Database;
using Server.Database.PostgreSql;
using Server.Database.Sqlite;
using Server.Infrastructure.Database;
using Server.Infrastructure.Options;

namespace Server.Asp.Commands;

/// <summary>
/// Removes every control panel administrator and session, for when nobody can log in any more. The next start writes
/// a new setup code to the log. Coordinators and their users are not touched.
/// </summary>
public static class ResetPanelAccountsCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        if (args is ["--help"] or ["-h"])
        {
            Console.WriteLine("Usage: Server.Asp reset-panel-accounts --yes");
            Console.WriteLine("Removes every control panel administrator and signs out every panel browser.");
            Console.WriteLine("Start the server afterwards and create a new administrator with the setup code from its log.");
            return 0;
        }
        if (args is not ["--yes"])
        {
            Console.Error.WriteLine("This removes every control panel administrator. Run it with --yes to confirm.");
            return 2;
        }

        try
        {
            var configuration = WebApplication.CreateBuilder(Array.Empty<string>()).Configuration;
            var database = configuration.GetSection(DatabaseOptions.SectionName).Get<DatabaseOptions>() ?? new();
            var storage = configuration.GetSection(StorageOptions.SectionName).Get<StorageOptions>() ?? new();
            var options = new DbContextOptionsBuilder<ServerDbContext>();
            options.UseServerDatabase(database, storage);
            await using var context = new ServerDbContext(options.Options);
            if (context.Database.IsSqlite())
                await SqliteDatabase.MigrateAsync(context);
            else
                await PostgreSqlDatabase.MigrateAsync(context);

            var sessions = await context.PanelSessions.ExecuteDeleteAsync();
            var accounts = await context.PanelAccounts.ExecuteDeleteAsync();
            Console.WriteLine($"Removed {accounts} panel administrators and {sessions} sessions. " +
                "Start the server and use the setup code from its log to create a new administrator.");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Reset failed: {exception.Message}");
            return 1;
        }
    }
}
