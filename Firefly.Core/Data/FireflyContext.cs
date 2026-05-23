using Firefly.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;

namespace Firefly.Core.Data;

public class FireflyContext : DbContext
{
    public DbSet<SystemControl> SystemControls => Set<SystemControl>();
    public DbSet<FacilityInfo> FacilityInfos => Set<FacilityInfo>();
    public DbSet<CampsiteAvailability> AvailabilityPool => Set<CampsiteAvailability>();
    public DbSet<SystemLog> SystemLogs => Set<SystemLog>();
    public DbSet<ApiRequestLog> ApiRequestLogs => Set<ApiRequestLog>();
    public DbSet<UserMission> UserMissions => Set<UserMission>();
    public DbSet<SystemSetting> SystemSettings => Set<SystemSetting>();
    public DbSet<LevelRuleConfig> LevelRules => Set<LevelRuleConfig>();

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        var dbPath = Environment.GetEnvironmentVariable("FIREFLY_DB_PATH");
        if (string.IsNullOrEmpty(dbPath))
        {
            dbPath = "firefly.db";
            var current = AppContext.BaseDirectory;

            while (!string.IsNullOrEmpty(current))
            {
                if (File.Exists(Path.Combine(current, "Firefly.slnx")))
                {
                    dbPath = Path.Combine(current, "firefly.db");
                    break;
                }
                current = Path.GetDirectoryName(current);
            }
        }

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            DefaultTimeout = 30
        }.ToString();

        optionsBuilder.UseSqlite(connectionString);
    }

    public async Task InitializeAsync()
    {
        await Database.EnsureCreatedAsync();

        using var connection = Database.GetDbConnection();
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = @"
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS ""SystemLogs"" (
                ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_SystemLogs"" PRIMARY KEY AUTOINCREMENT,
                ""Message"" TEXT NOT NULL,
                ""Level"" TEXT NOT NULL,
                ""Timestamp"" TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS ""SystemControls"" (
                ""Key"" TEXT NOT NULL CONSTRAINT ""PK_SystemControls"" PRIMARY KEY,
                ""ManualTriggerRequestAt"" TEXT,
                ""SettingsUpdatedAt"" TEXT,
                ""IsPaused"" INTEGER NOT NULL DEFAULT 0,
                ""RateLimitLimit"" INTEGER,
                ""RateLimitRemaining"" INTEGER
            );
            CREATE TABLE IF NOT EXISTS ""FacilityInfos"" (
                ""FacilityId"" TEXT NOT NULL CONSTRAINT ""PK_FacilityInfos"" PRIMARY KEY,
                ""Name"" TEXT NOT NULL,
                ""LastUpdated"" TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS ""AvailabilityPool"" (
                ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_AvailabilityPool"" PRIMARY KEY AUTOINCREMENT,
                ""CampsiteId"" TEXT NOT NULL,
                ""SiteName"" TEXT NOT NULL,
                ""FacilityId"" TEXT NOT NULL,
                ""Date"" TEXT NOT NULL,
                ""IsAvailable"" INTEGER NOT NULL,
                ""LastChecked"" TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS ""UserMissions"" (
                ""DiscordUserId"" INTEGER NOT NULL CONSTRAINT ""PK_UserMissions"" PRIMARY KEY,
                ""FacilityId"" TEXT NOT NULL,
                ""StartDate"" TEXT NOT NULL,
                ""EndDate"" TEXT NOT NULL,
                ""MinNights"" INTEGER NOT NULL,
                ""LastAlertSentAt"" TEXT,
                ""CreatedAt"" TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS ""SystemSettings"" (
                ""Key"" TEXT NOT NULL CONSTRAINT ""PK_SystemSettings"" PRIMARY KEY,
                ""Value"" TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS ""LevelRules"" (
                ""Name"" TEXT NOT NULL CONSTRAINT ""PK_LevelRules"" PRIMARY KEY,
                ""Value"" INTEGER NOT NULL,
                ""MinNights"" INTEGER NOT NULL,
                ""RequireWeekdays"" INTEGER NOT NULL,
                ""Description"" TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS ""ApiRequestLogs"" (
                ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_ApiRequestLogs"" PRIMARY KEY AUTOINCREMENT,
                ""FacilityId"" TEXT NOT NULL,
                ""Timestamp"" TEXT NOT NULL,
                ""StatusCode"" INTEGER NOT NULL
            );";
        await command.ExecuteNonQueryAsync();

        // Manual migrations for existing databases
        try { using var c = connection.CreateCommand(); c.CommandText = "ALTER TABLE SystemControls ADD COLUMN SettingsUpdatedAt TEXT;"; await c.ExecuteNonQueryAsync(); } catch { }
        try { using var c = connection.CreateCommand(); c.CommandText = "ALTER TABLE SystemControls ADD COLUMN IsPaused INTEGER NOT NULL DEFAULT 0;"; await c.ExecuteNonQueryAsync(); } catch { }
        try { using var c = connection.CreateCommand(); c.CommandText = "ALTER TABLE SystemControls ADD COLUMN RateLimitLimit INTEGER;"; await c.ExecuteNonQueryAsync(); } catch { }
        try { using var c = connection.CreateCommand(); c.CommandText = "ALTER TABLE SystemControls ADD COLUMN RateLimitRemaining INTEGER;"; await c.ExecuteNonQueryAsync(); } catch { }
        try { using var c = connection.CreateCommand(); c.CommandText = @"
            CREATE TABLE IF NOT EXISTS ""ApiRequestLogs"" (
                ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_ApiRequestLogs"" PRIMARY KEY AUTOINCREMENT,
                ""FacilityId"" TEXT NOT NULL,
                ""Timestamp"" TEXT NOT NULL,
                ""StatusCode"" INTEGER NOT NULL
            );"; await c.ExecuteNonQueryAsync(); } catch { }
        // Seed Defaults
        if (!await SystemSettings.AnyAsync())
        {
            SystemSettings.AddRange(new[]
            {
                new SystemSetting { Key = "MeanMs", Value = "270000" },
                new SystemSetting { Key = "StdDevMs", Value = "60000" },
                new SystemSetting { Key = "MinWaitMs", Value = "60000" },
                new SystemSetting { Key = "DiscordBotToken", Value = "" },
                new SystemSetting { Key = "ChannelId", Value = "" },
                new SystemSetting { Key = "AlertRoleId", Value = "" },
                new SystemSetting { Key = "ApiKey", Value = "" },
                new SystemSetting { Key = "UseApiKey", Value = "false" }
            });
        }
        else
        {
            var keys = new[] { "DiscordBotToken", "ChannelId", "AlertRoleId", "ApiKey", "UseApiKey" };
            foreach (var key in keys)
            {
                if (!await SystemSettings.AnyAsync(s => s.Key == key))
                {
                    var defaultValue = key == "UseApiKey" ? "false" : "";
                    SystemSettings.Add(new SystemSetting { Key = key, Value = defaultValue });
                }
            }
        }

        if (!await LevelRules.AnyAsync())
        {
            LevelRules.AddRange(new[]
            {
                new LevelRuleConfig { Name = "Level1", Value = 10, MinNights = 4, RequireWeekdays = 2, Description = "Dream Stay (4+ Nights, 2+ Weekdays)" },
                new LevelRuleConfig { Name = "Level2", Value = 5, MinNights = 2, RequireWeekdays = 0, Description = "Solid Block (2+ Nights)" },
                new LevelRuleConfig { Name = "Level3", Value = 1, MinNights = 1, RequireWeekdays = 0, Description = "Scrappy Survival (1 Night)" }
            });
        }

        await SaveChangesAsync();
    }
}
