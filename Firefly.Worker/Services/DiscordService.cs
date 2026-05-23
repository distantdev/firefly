using Discord;
using Discord.WebSocket;
using Firefly.Core.Data;
using Firefly.Core.Models;
using Firefly.Worker.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Firefly.Worker.Services;

public class DiscordService : IHostedService
{
    private readonly ILogger<DiscordService> _logger;
    private readonly IServiceProvider _services;
    private readonly DiscordSocketClient _client;
    private readonly StatusState _status;
    private string _botToken;
    private readonly TaskCompletionSource _readySource = new();

    public Task ReadyTask => _readySource.Task;

    public DiscordService(ILogger<DiscordService> logger, Microsoft.Extensions.Configuration.IConfiguration config, StatusState status, IServiceProvider services)
    {
        _logger = logger;
        _status = status;
        _services = services;
        _client = new DiscordSocketClient(new DiscordSocketConfig
        {
            GatewayIntents = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.MessageContent
        });
        _botToken = config["DISCORD_BOT_TOKEN"] ?? "";
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation(">>> Firefly Discord Service v2.2 Starting <<<");

        if (string.IsNullOrEmpty(_botToken))
        {
            _logger.LogInformation("No startup token found. Checking database...");
            using var scope = _services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<FireflyContext>();
            var dbToken = await db.SystemSettings.FindAsync("DiscordBotToken");
            if (dbToken != null && !string.IsNullOrEmpty(dbToken.Value))
            {
                _botToken = dbToken.Value;
                _logger.LogInformation("Discord Token sourced from DATABASE (Length: {Length})", _botToken.Trim().Length);
            }
            else
            {
                _logger.LogWarning("No Discord Token found in database.");
            }
        }
        else
        {
            _logger.LogInformation("Discord Token sourced from STARTUP CONFIG (Length: {Length})", _botToken.Trim().Length);
        }

        if (string.IsNullOrEmpty(_botToken.Trim()))
        {
            _logger.LogCritical("CANNOT CONNECT: Discord Token is empty. Please set it in the Monitor.");
            return;
        }

        _client.Log += LogAsync;
        _client.Ready += ReadyAsync;
        _client.SlashCommandExecuted += SlashCommandHandler;

        await ConnectAsync();
    }

    private async Task ConnectAsync()
    {
        try
        {
            var trimmedToken = _botToken.Trim();
            _logger.LogInformation("Attempting Discord connection (Token Length: {Length})", trimmedToken.Length);
            await _client.LoginAsync(TokenType.Bot, trimmedToken);
            await _client.StartAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to connect to Discord. Retrying in background...");
        }
    }

    public async Task UpdateTokenAndRestartAsync(string newToken)
    {
        var trimmedNew = newToken.Trim();
        bool isSameToken = trimmedNew == _botToken.Trim();
        bool isActive = _client.ConnectionState == ConnectionState.Connected || _client.ConnectionState == ConnectionState.Connecting;

        if (isSameToken && isActive) return;

        _logger.LogInformation("Discord Token change detected (or re-auth required). Restarting gateway connection...");
        _botToken = trimmedNew;

        try
        {
            if (_client.ConnectionState != ConnectionState.Disconnected)
            {
                await _client.StopAsync();
                await _client.LogoutAsync();
            }
            
            await ConnectAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error while restarting Discord connection.");
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _client.StopAsync();
    }

    private Task LogAsync(LogMessage msg)
    {
        _logger.LogInformation(msg.ToString());
        return Task.CompletedTask;
    }

    private async Task ReadyAsync()
    {
        _logger.LogInformation("Discord Bot is connected and ready.");
        
        await _client.SetStatusAsync(UserStatus.Online);
        await _client.SetGameAsync("for campsites", null, ActivityType.Watching);
        
        var commands = new List<SlashCommandProperties>
        {
            new SlashCommandBuilder()
                .WithName("stop_bot")
                .WithDescription("Immediate remote kill signal for the Firefly agent.")
                .Build(),

            new SlashCommandBuilder()
                .WithName("status")
                .WithDescription("View system health and your active monitoring mission.")
                .Build(),

            new SlashCommandBuilder()
                .WithName("monitor")
                .WithDescription("Request a new campsite availability search.")
                .AddOption("facility_id", ApplicationCommandOptionType.String, "The Recreation.gov facility ID (e.g. 232487)", isRequired: true)
                .AddOption("start_date", ApplicationCommandOptionType.String, "The first night you want to stay (YYYY-MM-DD)", isRequired: true)
                .AddOption("end_date", ApplicationCommandOptionType.String, "The last night you want to stay (YYYY-MM-DD)", isRequired: true)
                .AddOption("min_nights", ApplicationCommandOptionType.Integer, "Minimum consecutive nights required", isRequired: true)
                .Build(),

            new SlashCommandBuilder()
                .WithName("cancel")
                .WithDescription("Stop your active monitoring mission.")
                .Build(),

            new SlashCommandBuilder()
                .WithName("history")
                .WithDescription("View the list of campsites I've found for you.")
                .Build(),

            new SlashCommandBuilder()
                .WithName("resume")
                .WithDescription("Restart monitoring after a circuit breaker trip.")
                .Build(),

            new SlashCommandBuilder()
                .WithName("settings")
                .WithDescription("Manage global system settings.")
                .AddOption(new SlashCommandOptionBuilder()
                    .WithName("view")
                    .WithDescription("View current system settings.")
                    .WithType(ApplicationCommandOptionType.SubCommand))
                .AddOption(new SlashCommandOptionBuilder()
                    .WithName("set")
                    .WithDescription("Update a system setting.")
                    .WithType(ApplicationCommandOptionType.SubCommand)
                    .AddOption("key", ApplicationCommandOptionType.String, "The setting key (e.g. MeanMs, ChannelId)", isRequired: true)
                    .AddOption("value", ApplicationCommandOptionType.String, "The new value", isRequired: true))
                .Build(),

            new SlashCommandBuilder()
                .WithName("levels")
                .WithDescription("Manage heuristic level rules.")
                .AddOption(new SlashCommandOptionBuilder()
                    .WithName("list")
                    .WithDescription("List all active level rules.")
                    .WithType(ApplicationCommandOptionType.SubCommand))
                .AddOption(new SlashCommandOptionBuilder()
                    .WithName("set")
                    .WithDescription("Add or update a level rule.")
                    .WithType(ApplicationCommandOptionType.SubCommand)
                    .AddOption("name", ApplicationCommandOptionType.String, "Level name (e.g. Level1)", isRequired: true)
                    .AddOption("priority", ApplicationCommandOptionType.Integer, "Priority value", isRequired: true)
                    .AddOption("nights", ApplicationCommandOptionType.Integer, "Min consecutive nights", isRequired: true)
                    .AddOption("weekdays", ApplicationCommandOptionType.Integer, "Min weekdays required", isRequired: true)
                    .AddOption("desc", ApplicationCommandOptionType.String, "Rule description", isRequired: true))
                .Build()
        };

        try
        {
            await _client.BulkOverwriteGlobalApplicationCommandsAsync(commands.ToArray());
            _readySource.TrySetResult();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error syncing slash commands.");
            _readySource.TrySetResult();
        }
    }

    private async Task SlashCommandHandler(SocketSlashCommand command)
    {
        switch (command.Data.Name)
        {
            case "stop_bot":
                await command.RespondAsync("SHUTDOWN SIGNAL RECEIVED. Terminating Firefly agent...");
                Environment.Exit(0);
                break;
            case "status":
                await HandleStatusCommand(command);
                break;
            case "monitor":
                await HandleMonitorCommand(command);
                break;
            case "cancel":
                await HandleCancelCommand(command);
                break;
            case "history":
                await HandleHistoryCommand(command);
                break;
            case "resume":
                await HandleResumeCommand(command);
                break;
            case "settings":
                await HandleSettingsCommand(command);
                break;
            case "levels":
                await HandleLevelsCommand(command);
                break;
        }
    }

    private async Task HandleResumeCommand(SocketSlashCommand command)
    {
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FireflyContext>();
        var ctrl = await db.SystemControls.FindAsync("default");
        if (ctrl != null)
        {
            ctrl.IsPaused = false;
            await db.SaveChangesAsync();
            await command.RespondAsync("✅ **Monitoring Resumed!** The bot is back in action.", ephemeral: true);
        }
        else
        {
            await command.RespondAsync("❌ System control record not found.", ephemeral: true);
        }
    }

    private async Task HandleSettingsCommand(SocketSlashCommand command)
    {
        var sub = command.Data.Options.First().Name;
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FireflyContext>();

        if (sub == "view")
        {
            var settings = await db.SystemSettings.ToListAsync();
            var embed = new EmbedBuilder()
                .WithTitle("⚙️ System Settings")
                .WithColor(Color.LightGrey);
            
            foreach (var s in settings) embed.AddField(s.Key, s.Value, true);
            await command.RespondAsync(embed: embed.Build(), ephemeral: true);
        }
        else if (sub == "set")
        {
            var key = (string)command.Data.Options.First().Options.First(o => o.Name == "key").Value;
            var val = (string)command.Data.Options.First().Options.First(o => o.Name == "value").Value;

            var setting = await db.SystemSettings.FindAsync(key) ?? new SystemSetting { Key = key };
            setting.Value = val;

            if (db.Entry(setting).State == EntityState.Detached) db.SystemSettings.Add(setting);
            else db.Update(setting);

            await NotifySettingsChanged(db);
            await db.SaveChangesAsync();
            await command.RespondAsync($"✅ Setting **{key}** updated to **{val}**.", ephemeral: true);
        }
    }

    private async Task HandleLevelsCommand(SocketSlashCommand command)
    {
        var sub = command.Data.Options.First().Name;
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FireflyContext>();

        if (sub == "list")
        {
            var levels = await db.LevelRules.OrderByDescending(l => l.Value).ToListAsync();
            var embed = new EmbedBuilder()
                .WithTitle("📊 Heuristic Level Rules")
                .WithColor(Color.Blue);

            foreach (var l in levels)
            {
                embed.AddField($"{l.Name} (Val: {l.Value})", $"Nights: {l.MinNights}+ | Weekdays: {l.RequireWeekdays}+\n_{l.Description}_");
            }
            await command.RespondAsync(embed: embed.Build(), ephemeral: true);
        }
        else if (sub == "set")
        {
            var options = command.Data.Options.First().Options;
            var name = (string)options.First(o => o.Name == "name").Value;
            var val = (long)options.First(o => o.Name == "priority").Value;
            var nights = (long)options.First(o => o.Name == "nights").Value;
            var weekdays = (long)options.First(o => o.Name == "weekdays").Value;
            var desc = (string)options.First(o => o.Name == "desc").Value;

            var rule = await db.LevelRules.FindAsync(name) ?? new LevelRuleConfig { Name = name };
            rule.Value = (int)val;
            rule.MinNights = (int)nights;
            rule.RequireWeekdays = (int)weekdays;
            rule.Description = desc;

            if (db.Entry(rule).State == EntityState.Detached) db.LevelRules.Add(rule);
            else db.Update(rule);

            await NotifySettingsChanged(db);
            await db.SaveChangesAsync();
            await command.RespondAsync($"✅ Level rule **{name}** updated.", ephemeral: true);
        }
    }

    private async Task NotifySettingsChanged(FireflyContext db)
    {
        var ctrl = await db.SystemControls.FindAsync("default") ?? new SystemControl { Key = "default" };
        ctrl.SettingsUpdatedAt = DateTime.UtcNow;
        if (db.Entry(ctrl).State == EntityState.Detached) db.SystemControls.Add(ctrl);
        else db.Update(ctrl);
    }

    private async Task HandleStatusCommand(SocketSlashCommand command)
    {
        var uptime = DateTime.UtcNow - _status.StartupTime;
        var lastCheck = _status.LastCheckTime.HasValue 
            ? $"<t:{((DateTimeOffset)_status.LastCheckTime.Value).ToUnixTimeSeconds()}:R>" 
            : "Never";

        var statusTitle = _status.CircuitBroken ? "🚨 Firefly System Status: STOPPED" : "✨ Firefly System Status: ACTIVE";

        var embed = new EmbedBuilder()
            .WithTitle(statusTitle)
            .WithColor(_status.CircuitBroken ? Color.Red : Color.Green)
            .AddField("Active Missions", _status.ActiveMissions, true)
            .AddField("Unique Facilities", _status.UniqueFacilities, true)
            .AddField("Matches Revealed", _status.TotalMatchesFound, true)
            .AddField("Uptime", $"{uptime.Days}d {uptime.Hours}h {uptime.Minutes}m", true)
            .AddField("Total Checks", _status.TotalChecks, true)
            .AddField("Avg RTT", $"{_status.AvgRTT:F0}ms", true)
            .AddField("Last Check", lastCheck, true)
            .WithFooter(footer => footer.Text = $"Circuit Breaker: {(_status.CircuitBroken ? "TRIPPED" : "NOMINAL")}")
            .WithCurrentTimestamp();

        using (var scope = _services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FireflyContext>();
            var mission = await db.UserMissions.FindAsync(command.User.Id);

            if (mission != null)
            {
                var facInfo = await db.FacilityInfos.FindAsync(mission.FacilityId);
                var facilityDisplay = facInfo != null ? $"**{facInfo.Name}**" : $"**{mission.FacilityId}** (Resolving...)";
                var sinceUnix = new DateTimeOffset(DateTime.SpecifyKind(mission.CreatedAt, DateTimeKind.Utc)).ToUnixTimeSeconds();

                embed.AddField("\u200B", "\u200B");
                embed.AddField("🔍 Your Active Mission", 
                    $"**Facility:** {facilityDisplay}\n" +
                    $"**Stay:** {mission.StartDate:MMM dd} - {mission.EndDate:MMM dd}\n" +
                    $"**Min Nights:** {mission.MinNights}\n" +
                    $"**Monitoring since:** <t:{sinceUnix}:R>");
            }
        }

        await command.RespondAsync(embed: embed.Build());
    }

    private async Task HandleMonitorCommand(SocketSlashCommand command)
    {
        var facilityId = (string)command.Data.Options.First(o => o.Name == "facility_id").Value;
        var startStr = (string)command.Data.Options.First(o => o.Name == "start_date").Value;
        var endStr = (string)command.Data.Options.First(o => o.Name == "end_date").Value;
        var minNights = (long)command.Data.Options.First(o => o.Name == "min_nights").Value;

        if (!DateTime.TryParse(startStr, out var start) || !DateTime.TryParse(endStr, out var end))
        {
            await command.RespondAsync("❌ Invalid date format. Use YYYY-MM-DD.", ephemeral: true);
            return;
        }

        if (start < DateTime.UtcNow.Date)
        {
             await command.RespondAsync("❌ Start date cannot be in the past.", ephemeral: true);
             return;
        }

        if (end <= start)
        {
            await command.RespondAsync("❌ End date must be after start date.", ephemeral: true);
            return;
        }

        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FireflyContext>();
        
        var existingMission = await db.UserMissions.FindAsync(command.User.Id);
        var uniqueFacilities = await db.UserMissions.Select(m => m.FacilityId).Distinct().ToListAsync();

        if (!uniqueFacilities.Contains(facilityId) && uniqueFacilities.Count >= 8)
        {
             bool userIsSoleMonitor = false;
             if (existingMission != null)
             {
                 var othersMonitoringSame = await db.UserMissions.CountAsync(m => m.FacilityId == existingMission.FacilityId && m.DiscordUserId != command.User.Id);
                 if (othersMonitoringSame == 0) userIsSoleMonitor = true;
             }

             if (!userIsSoleMonitor)
             {
                 await command.RespondAsync("❌ **System Limit Reached!** I am already monitoring 8 unique facilities. Please wait for an existing mission to end or contact an administrator.", ephemeral: true);
                 return;
             }
        }

        var mission = existingMission ?? new UserMission { DiscordUserId = command.User.Id };
        mission.FacilityId = facilityId;
        mission.StartDate = start;
        mission.EndDate = end;
        mission.MinNights = (int)minNights;
        mission.LastAlertSentAt = null;

        if (db.Entry(mission).State == EntityState.Detached) db.UserMissions.Add(mission);
        else db.Update(mission);

        await db.SaveChangesAsync();
        await command.RespondAsync($"✅ Mission Set! I am now monitoring facility **{facilityId}** from **{start:MMM dd}** to **{end:MMM dd}** for at least **{minNights}** nights.", ephemeral: true);
    }

    private async Task HandleCancelCommand(SocketSlashCommand command)
    {
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FireflyContext>();
        var mission = await db.UserMissions.FindAsync(command.User.Id);
        
        if (mission != null)
        {
            db.UserMissions.Remove(mission);
            await db.SaveChangesAsync();
            await command.RespondAsync("✅ Your monitoring mission has been cancelled.", ephemeral: true);
        }
        else
        {
            await command.RespondAsync("❌ You don't have an active monitoring mission.", ephemeral: true);
        }
    }

    private async Task HandleHistoryCommand(SocketSlashCommand command)
    {
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FireflyContext>();
        
        var matches = await db.SystemLogs
            .Where(l => l.Message.Contains("MATCH FOUND!"))
            .OrderByDescending(l => l.Timestamp)
            .Take(10)
            .ToListAsync();

        if (!matches.Any())
        {
            await command.RespondAsync("📭 I haven't found any matches for you yet. Keep monitoring!", ephemeral: true);
            return;
        }

        var embed = new EmbedBuilder()
            .WithTitle("🕒 Match History (Last 10)")
            .WithColor(Color.Gold);

        foreach (var m in matches)
        {
            var display = m.Message.Replace("MATCH FOUND! ", "");
            embed.AddField(m.Timestamp.ToString("MMM dd HH:mm"), display);
        }

        await command.RespondAsync(embed: embed.Build());
    }

    public async Task SendAlertAsync(string channelId, string title, string description, Color color, string? roleId = null)
    {
        if (_client.ConnectionState != ConnectionState.Connected) 
        {
            _logger.LogWarning("Cannot send Discord alert: Client not connected.");
            return;
        }

        try
        {
            if (ulong.TryParse(channelId, out var cid))
            {
                var channel = await _client.GetChannelAsync(cid) as IMessageChannel;
                if (channel != null)
                {
                    var embed = new EmbedBuilder()
                        .WithTitle(title)
                        .WithDescription(description)
                        .WithColor(color)
                        .WithCurrentTimestamp()
                        .Build();

                    string text = "";
                    if (!string.IsNullOrEmpty(roleId))
                    {
                        text = $"<@&{roleId}>";
                    }

                    await channel.SendMessageAsync(text, embed: embed);
                    _logger.LogInformation("Discord alert sent to channel {ChannelId}", channelId);
                }
                else
                {
                    _logger.LogWarning("Discord channel {ChannelId} not found or not a message channel.", channelId);
                }
            }
            else
            {
                _logger.LogWarning("Invalid Discord channel ID: {ChannelId}", channelId);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send Discord alert.");
        }
        
        _logger.LogInformation("DISCORD LOG: {Title} - {Description}", title, description);
    }
}
