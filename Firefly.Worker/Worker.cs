using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using Firefly.Core.Data;
using Firefly.Core.Heuristics;
using Firefly.Core.Models;
using Firefly.Core.Stealth;
using Firefly.Worker.Services;
using Firefly.Worker.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Firefly.Worker;

public class Worker : BackgroundService
{
    private readonly ILogger<Worker> _logger;
    private readonly IServiceProvider _serviceProvider;
    private readonly HttpClient _httpClient;
    private readonly LevelEvaluator _levelEvaluator;
    private readonly DiscordService _discord;
    private readonly StatusState _status;
    private MissionConfig _config = null!;
    private readonly List<long> _rttHistory = new();
    private bool _circuitBroken = false;
    private DateTime? _lastSettingsUpdate;
    private const int MaxUniqueFacilities = 8;

    public Worker(ILogger<Worker> logger, IServiceProvider serviceProvider, DiscordService discord, StatusState status)
    {
        _logger = logger;
        _serviceProvider = serviceProvider;
        _discord = discord;
        _status = status;
        _httpClient = Ja4HttpClientFactory.CreateClient();
        
        _levelEvaluator = new LevelEvaluator(new List<ILevelRule>());
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try 
        {
            await InitializeAsync(stoppingToken);
            
            while (!stoppingToken.IsCancellationRequested)
            {
                using var scope = _serviceProvider.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<FireflyContext>();
                
                var ctrl = await db.SystemControls.FindAsync(new object[] { "default" }, stoppingToken);
                if (ctrl?.IsPaused == true)
                {
                    _status.CircuitBroken = true;
                    await Task.Delay(5000, stoppingToken);
                    continue;
                }
                
                _status.CircuitBroken = false;

                if (ctrl?.SettingsUpdatedAt != null && ctrl.SettingsUpdatedAt > _lastSettingsUpdate)
                {
                    await LogToDatabase("Settings change detected. Reloading config...");
                    await LoadConfigFromDbAsync(stoppingToken);
                    _lastSettingsUpdate = ctrl.SettingsUpdatedAt;
                }

                var allMissions = await db.UserMissions.ToListAsync(stoppingToken);
                _status.ActiveMissions = allMissions.Count;
                _status.UniqueFacilities = allMissions.Select(m => m.FacilityId).Distinct().Count();

                if (!allMissions.Any())
                {
                    _logger.LogInformation("No active missions found. Waiting...");
                    await Task.Delay(5000, stoppingToken);
                    continue;
                }

                var facilityGroups = allMissions.GroupBy(m => m.FacilityId)
                                              .Take(MaxUniqueFacilities)
                                              .ToList();

                if (allMissions.GroupBy(m => m.FacilityId).Count() > MaxUniqueFacilities)
                {
                    _logger.LogWarning("System limit reached! Only monitoring first {Max} unique facilities.", MaxUniqueFacilities);
                }

                foreach (var group in facilityGroups)
                {
                    if (stoppingToken.IsCancellationRequested || _circuitBroken) break;

                    var facilityId = group.Key;
                    
                    await ResolveFacilityNameAsync(facilityId, stoppingToken);

                    var requiredMonths = group
                        .SelectMany(m => Enumerable.Range(0, ((m.EndDate.Year - m.StartDate.Year) * 12) + m.EndDate.Month - m.StartDate.Month + 1)
                            .Select(offset => new DateTime(m.StartDate.Year, m.StartDate.Month, 1).AddMonths(offset)))
                        .Distinct()
                        .OrderBy(d => d)
                        .ToList();

                    var currentMonth = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1);
                    if (!requiredMonths.Contains(currentMonth)) requiredMonths.Add(currentMonth);

                    var mergedData = new Dictionary<string, (string siteName, Dictionary<DateTime, string> availabilities)>();

                    foreach (var monthDate in requiredMonths.OrderBy(d => d))
                    {
                        var data = await FetchAvailabilityAsync(facilityId, monthDate, stoppingToken);
                        if (data.HasValue && data.Value.TryGetProperty("campsites", out var campsites))
                        {
                            foreach (var campsiteProperty in campsites.EnumerateObject())
                            {
                                var campsiteId = campsiteProperty.Name;
                                var campsiteValue = campsiteProperty.Value;
                                
                                if (!mergedData.ContainsKey(campsiteId))
                                {
                                    var siteName = campsiteId;
                                    if (campsiteValue.TryGetProperty("site", out var siteProp)) siteName = siteProp.GetString() ?? campsiteId;
                                    mergedData[campsiteId] = (siteName, new Dictionary<DateTime, string>());
                                }

                                var availabilities = campsiteValue.GetProperty("availabilities");
                                foreach (var dateProperty in availabilities.EnumerateObject())
                                {
                                    if (DateTime.TryParse(dateProperty.Name, out var date))
                                    {
                                        mergedData[campsiteId].availabilities[date.Date] = dateProperty.Value.GetString() ?? "Unknown";
                                    }
                                }
                            }
                        }
                    }

                    if (mergedData.Any())
                    {
                        foreach (var mission in group)
                        {
                            await EvaluateMissionForUser(mission, mergedData, stoppingToken);
                        }
                    }

                    if (facilityGroups.Count > 1)
                    {
                         int interJitter = GaussianJitter.CalculateWait(
                            _config.Settings.MeanMs / 4,
                            _config.Settings.StdDevMs / 4,
                            5000);
                         await Task.Delay(interJitter, stoppingToken);
                    }
                }

                int waitMs = GaussianJitter.CalculateWait(
                    _config.Settings.MeanMs,
                    _config.Settings.StdDevMs,
                    _config.Settings.MinWaitMs);
                
                await LogToDatabase($"Waiting {waitMs}ms (Global Jitter)...");
                
                var waitRemaining = waitMs;
                while (waitRemaining > 0 && !stoppingToken.IsCancellationRequested && !_circuitBroken)
                {
                    var checkInterval = Math.Min(waitRemaining, 2000);
                    await Task.Delay(checkInterval, stoppingToken);
                    waitRemaining -= checkInterval;

                    if (await CheckForManualTrigger(stoppingToken))
                    {
                        await LogToDatabase("Manual trigger detected! Breaking wait.");
                        break; 
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogCritical(ex, "FATAL ERROR in Worker loop.");
            await TripCircuitBreaker("FATAL UNHANDLED EXCEPTION");
        }
        finally
        {
            await CleanupAsync();
        }
    }

    private async Task LogToDatabase(string message, string level = "Info")
    {
        _logger.LogInformation("[DB LOG] {Message}", message);
        try
        {
            using var scope = _serviceProvider.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<FireflyContext>();
            context.SystemLogs.Add(new SystemLog { Message = message, Level = level });
            await context.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to log to database: {Message}", message);
        }
    }

    private async Task InitializeAsync(CancellationToken ct)
    {
        _logger.LogInformation("Initializing Firefly Worker...");
        
        using var scope = _serviceProvider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<FireflyContext>();
        await context.InitializeAsync();

        await LogToDatabase("System Initializing...");

        var startupToken = _serviceProvider.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["DISCORD_BOT_TOKEN"];
        if (!string.IsNullOrEmpty(startupToken))
        {
            var dbToken = await context.SystemSettings.FindAsync(new object[] { "DiscordBotToken" }, ct);
            var trimmedStartup = startupToken.Trim();

            if (dbToken == null)
            {
                context.SystemSettings.Add(new SystemSetting { Key = "DiscordBotToken", Value = trimmedStartup });
                await context.SaveChangesAsync(ct);
            }
            else if (dbToken.Value.Trim() != trimmedStartup)
            {
                dbToken.Value = trimmedStartup;
                await context.SaveChangesAsync(ct);
            }
            var ctrl = await context.SystemControls.FindAsync(new object[] { "default" }, ct);
            if (ctrl != null) _lastSettingsUpdate = ctrl.SettingsUpdatedAt;
        }

        await LoadConfigFromDbAsync(ct);
    }

    private async Task LoadConfigFromDbAsync(CancellationToken ct)
    {
        using var scope = _serviceProvider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<FireflyContext>();
        
        var settings = await context.SystemSettings.ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        var rules = await context.LevelRules.ToListAsync(ct);

        var dbToken = settings.GetValueOrDefault("DiscordBotToken", "");
        await _discord.UpdateTokenAndRestartAsync(dbToken);

        _config = new MissionConfig
        {
            Settings = new MissionSettings
            {
                MeanMs = int.Parse(settings.GetValueOrDefault("MeanMs", "270000")),
                StdDevMs = int.Parse(settings.GetValueOrDefault("StdDevMs", "60000")),
                MinWaitMs = int.Parse(settings.GetValueOrDefault("MinWaitMs", "60000"))
            },
            DiscordConfig = new DiscordConfig
            {
                AlertRoleId = settings.GetValueOrDefault("AlertRoleId", ""),
                ChannelId = settings.GetValueOrDefault("ChannelId", "")
            },
            LevelRequirements = rules.ToDictionary(r => r.Name, r => new LevelRequirement
            {
                MinNights = r.MinNights,
                RequireWeekdays = r.RequireWeekdays,
                Description = r.Description
            })
        };

        var ruleList = rules.Select(r => (ILevelRule)new DynamicLevelRule(r.Name, r.Value)).ToList();
        _levelEvaluator.UpdateRules(ruleList);

        _logger.LogInformation("Configuration loaded from database. Rules: {Count}", rules.Count);
    }

    private async Task ResolveFacilityNameAsync(string facilityId, CancellationToken ct)
    {
        try
        {
            using var scope = _serviceProvider.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<FireflyContext>();
            var existing = await context.FacilityInfos.FindAsync(new object[] { facilityId }, ct);
            
            if (existing != null && existing.LastUpdated > DateTime.UtcNow.AddDays(-1) && existing.Name != "Unknown Facility")
            {
                if (string.IsNullOrEmpty(_status.FacilityName) || _status.FacilityName == "Unknown Facility")
                {
                    _status.FacilityName = existing.Name;
                }
                return;
            }

            _logger.LogInformation("Resolving facility name for {FacilityId}...", facilityId);
            
            var landingPageUrl = $"https://www.recreation.gov/camping/campgrounds/{facilityId}";
            var response = await _httpClient.GetAsync(landingPageUrl, ct);
            
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Facility name resolution: Landing page unreachable for {FacilityId}. Status: {Status}", facilityId, response.StatusCode);
                return;
            }

            var html = await response.Content.ReadAsStringAsync(ct);
            var titleMatch = System.Text.RegularExpressions.Regex.Match(html, "<title>(.*?)</title>");
            if (titleMatch.Success)
            {
                var fullTitle = titleMatch.Groups[1].Value;
                var resolvedName = fullTitle.Split(',')[0].Replace(" - Recreation.gov", "").Trim();

                if (!string.IsNullOrEmpty(resolvedName))
                {
                    if (string.IsNullOrEmpty(_status.FacilityName) || _status.FacilityName == "Unknown Facility")
                    {
                        _status.FacilityName = resolvedName;
                    }

                    if (existing == null)
                    {
                        context.FacilityInfos.Add(new FacilityInfo { FacilityId = facilityId, Name = resolvedName });
                    }
                    else
                    {
                        existing.Name = resolvedName;
                        existing.LastUpdated = DateTime.UtcNow;
                    }
                    await context.SaveChangesAsync();
                    _logger.LogInformation("Facility resolved via DOM: {Name} ({FacilityId})", resolvedName, facilityId);
                    await LogToDatabase($"Facility Resolved: {resolvedName}");
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to resolve facility name for {FacilityId}", facilityId);
        }
    }

    private async Task<bool> CheckForManualTrigger(CancellationToken ct)
    {
        try
        {
            using var scope = _serviceProvider.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<FireflyContext>();
            var ctrl = await context.SystemControls.FindAsync(new object[] { "default" }, ct);
            
            if (ctrl?.ManualTriggerRequestAt != null)
            {
                ctrl.ManualTriggerRequestAt = null;
                await context.SaveChangesAsync(ct);
                return true;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to check for manual trigger.");
        }
        return false;
    }

    private async Task<JsonElement?> FetchAvailabilityAsync(string facilityId, DateTime monthDate, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            _status.TotalChecks++;
            _status.LastCheckTime = DateTime.UtcNow;

            var startDate = monthDate.ToString("yyyy-MM-01T00:00:00.000Z");
            var encodedDate = Uri.EscapeDataString(startDate);
            var url = $"https://www.recreation.gov/api/camps/availability/campground/{facilityId}/month?start_date={encodedDate}";
            
            var request = new HttpRequestMessage(HttpMethod.Get, url);

            using (var scope = _serviceProvider.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<FireflyContext>();
                var apiKey = await db.SystemSettings.FindAsync("ApiKey");
                var useApiKey = await db.SystemSettings.FindAsync("UseApiKey");

                bool shouldInclude = useApiKey != null && useApiKey.Value.Equals("true", StringComparison.OrdinalIgnoreCase);

                if (shouldInclude && apiKey != null && !string.IsNullOrEmpty(apiKey.Value))
                {
                    request.Headers.Add("apikey", apiKey.Value);
                }
            }

            var response = await _httpClient.SendAsync(request, ct);
            stopwatch.Stop();

            try
            {
                using var scope = _serviceProvider.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<FireflyContext>();
                db.ApiRequestLogs.Add(new ApiRequestLog { FacilityId = facilityId, StatusCode = (int)response.StatusCode });
                await db.SaveChangesAsync(ct);
            }
            catch { }

            if (response.Headers.TryGetValues("X-RateLimit-Limit", out var limitVals))
            {
                if (int.TryParse(limitVals.FirstOrDefault(), out var limit)) _status.RateLimitLimit = limit;
            }
            if (response.Headers.TryGetValues("X-RateLimit-Remaining", out var remVals))
            {
                if (int.TryParse(remVals.FirstOrDefault(), out var remaining)) _status.RateLimitRemaining = remaining;
            }

            using (var scope = _serviceProvider.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<FireflyContext>();
                var ctrl = await db.SystemControls.FindAsync("default");
                if (ctrl != null)
                {
                    ctrl.RateLimitLimit = _status.RateLimitLimit;
                    ctrl.RateLimitRemaining = _status.RateLimitRemaining;
                    await db.SaveChangesAsync(ct);
                }
            }

            TrackRTT(stopwatch.ElapsedMilliseconds);
            await LogToDatabase($"API Check {facilityId}: {response.StatusCode} ({stopwatch.ElapsedMilliseconds}ms)");

            if (response.StatusCode == (System.Net.HttpStatusCode)429)
            {
                _logger.LogWarning("429 Too Many Requests detected. Entering soft-pause for 60s...");
                await LogToDatabase("429 TOO MANY REQUESTS - Soft Pause (60s)", "Warning");
                await LogRateTelemetry(ct);
                await Task.Delay(60000, ct);
                return await FetchAvailabilityAsync(facilityId, monthDate, ct);
            }

            if (response.Content.Headers.ContentType?.MediaType != "application/json")
            {
                _logger.LogWarning("Soft-block detected! Content-Type: {Type}", response.Content.Headers.ContentType?.MediaType);
                await TripCircuitBreaker("SOFT-BLOCK / WAF INTERCEPTION");
                return null;
            }

            if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized || 
                response.StatusCode == System.Net.HttpStatusCode.Forbidden ||
                response.StatusCode == (System.Net.HttpStatusCode)429)
            {
                await TripCircuitBreaker($"API ERROR: {response.StatusCode}");
                return null;
            }

            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Error fetching availability for {FacilityId}", facilityId);
            return null;
        }
    }

    private async Task EvaluateMissionForUser(UserMission mission, Dictionary<string, (string siteName, Dictionary<DateTime, string> availabilities)> mergedData, CancellationToken ct)
    {
        var matches = new List<EvaluationResult>();
        var targetWindow = new TargetWindow { Start = mission.StartDate, End = mission.EndDate };

        foreach (var kvp in mergedData)
        {
            var campsiteId = kvp.Key;
            var siteName = kvp.Value.siteName;
            var availabilities = kvp.Value.availabilities;
            
            var availableDates = availabilities
                .Where(a => a.Value == "Available")
                .Select(a => a.Key)
                .ToList();

            var result = _levelEvaluator.GetBestResult(campsiteId, siteName, availableDates, targetWindow, _config);
            if (result.Value > 0 && result.ConsecutiveNights >= mission.MinNights)
            {
                matches.Add(result);
            }
        }

        if (matches.Any())
        {
            var bestResult = matches.OrderByDescending(m => m.Value).First();
            if (mission.LastAlertSentAt == null || DateTime.UtcNow - mission.LastAlertSentAt > TimeSpan.FromHours(4) || bestResult.Value >= 10)
            {
                _status.TotalMatchesFound += matches.Count;
                await NotifyUserMatch(mission, bestResult, matches.Count, ct);
                
                using var scope = _serviceProvider.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<FireflyContext>();
                var dbMission = await db.UserMissions.FindAsync(new object[] { mission.DiscordUserId }, ct);
                if (dbMission != null)
                {
                    dbMission.LastAlertSentAt = DateTime.UtcNow;
                    await db.SaveChangesAsync(ct);
                }
            }
        }
    }

    private async Task NotifyUserMatch(UserMission mission, EvaluationResult best, int totalMatches, CancellationToken ct)
    {
        string facilityDisplayName = mission.FacilityId;
        using (var scope = _serviceProvider.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<FireflyContext>();
            var fac = await context.FacilityInfos.FindAsync(mission.FacilityId);
            if (fac != null && !string.IsNullOrEmpty(fac.Name))
            {
                facilityDisplayName = fac.Name;
            }
        }

        var facilityUrl = $"https://www.recreation.gov/camping/campgrounds/{mission.FacilityId}";
        var campsiteUrl = $"https://www.recreation.gov/camping/campsites/{best.CampsiteId}";

        var description = $"### 🏕️ {totalMatches} Matches @ [{facilityDisplayName}]({facilityUrl})\n\n" +
                          $"<@{mission.DiscordUserId}>, I found a match for you!\n\n" +
                          $"**Best Match:** {best.CampsiteName} (Site {best.CampsiteId})\n" +
                          $"**Stay:** {best.StartDate:MMM dd} - {best.EndDate:MMM dd} ({best.ConsecutiveNights} nights)\n" +
                          $"**Heuristic:** {best.Level}" +
                          $"\n\n[👉 Reserve Now]({campsiteUrl})";

        var color = best.Value switch
        {
            >= 3 => Discord.Color.Gold,
            2 => Discord.Color.Green,
            1 => Discord.Color.Blue,
            _ => Discord.Color.Default
        };

        await _discord.SendAlertAsync(
            _config.DiscordConfig.ChannelId,
            $"✨ Match Alert: {facilityDisplayName}",
            description,
            color
        );

        await LogToDatabase($"MATCH FOUND! {best.Level} @ {facilityDisplayName} | Site: {best.CampsiteName} | Dates: {best.StartDate:MMM dd} - {best.EndDate:MMM dd} | User: {mission.DiscordUserId}");
    }

    private void TrackRTT(long rtt)
    {
        _rttHistory.Add(rtt);
        if (_rttHistory.Count > 3) _rttHistory.RemoveAt(0);
        
        _status.AvgRTT = _rttHistory.Average();

        if (_rttHistory.Count == 3)
        {
            var avg = _rttHistory.Average();
            if (avg > 3500)
            {
                _logger.LogCritical("TARPIT DETECTED! Rolling avg RTT: {Avg}ms", avg);
                Task.Run(() => TripCircuitBreaker("TARPIT BREAKER TRIPPED"));
            }
        }
    }

    private async Task LogRateTelemetry(CancellationToken ct)
    {
        try
        {
            using var scope = _serviceProvider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<FireflyContext>();
            
            var now = DateTime.UtcNow;
            var oneMin = now.AddMinutes(-1);
            var oneHour = now.AddHours(-1);
            var oneDay = now.AddDays(-1);

            var reqsMin = await db.ApiRequestLogs.CountAsync(l => l.Timestamp >= oneMin, ct);
            var reqsHour = await db.ApiRequestLogs.CountAsync(l => l.Timestamp >= oneHour, ct);
            var reqsDay = await db.ApiRequestLogs.CountAsync(l => l.Timestamp >= oneDay, ct);

            var telemetryMsg = $"RATE ANALYSIS @ 429: Last Minute: {reqsMin} | Last Hour: {reqsHour} | Last Day: {reqsDay}";
            await LogToDatabase(telemetryMsg, "Warning");
            _logger.LogWarning(telemetryMsg);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to calculate rate telemetry.");
        }
    }

    private async Task TripCircuitBreaker(string reason)
    {
        _logger.LogCritical("CIRCUIT BREAKER TRIPPED: {Reason}", reason);
        
        using (var scope = _serviceProvider.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<FireflyContext>();
            var ctrl = await context.SystemControls.FindAsync("default") ?? new SystemControl { Key = "default" };
            ctrl.IsPaused = true;
            if (context.Entry(ctrl).State == EntityState.Detached) context.SystemControls.Add(ctrl);
            await context.SaveChangesAsync();
        }

        if (!string.IsNullOrEmpty(_config?.DiscordConfig?.ChannelId))
        {
            await _discord.SendAlertAsync(
                _config.DiscordConfig.ChannelId,
                "🚨 CIRCUIT BREAKER TRIPPED",
                $"**Reason:** {reason}\n**Monitoring is PAUSED. Use `/resume` or the Monitor to restart.**",
                Discord.Color.Red,
                _config.DiscordConfig.AlertRoleId
            );
        }
        
        _httpClient.CancelPendingRequests();
    }

    private async Task CleanupAsync()
    {
        _logger.LogInformation("Cleaning up resources...");
        _httpClient.Dispose();
        await Task.CompletedTask;
    }
}
