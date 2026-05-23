using Firefly.Core.Data;
using Firefly.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Firefly.CLI;

class Program
{
    static async Task Main(string[] args)
    {
        var services = new ServiceCollection();
        services.AddDbContext<FireflyContext>();
        var serviceProvider = services.BuildServiceProvider();

        using (var scope = serviceProvider.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<FireflyContext>();
            await context.InitializeAsync();
        }

        await RunDashboard(serviceProvider);
    }

    static async Task RunDashboard(IServiceProvider services)
    {
        AnsiConsole.MarkupLine("[yellow]Initializing Firefly Dashboard...[/]");

        var layout = new Layout("Root")
            .SplitColumns(
                new Layout("Left"),
                new Layout("Right")
            );

        bool exitRequested = false;
        while (!exitRequested)
        {
            bool openSettings = false;

            await AnsiConsole.Live(layout)
                .StartAsync(async ctx =>
                {
                    while (true)
                    {
                        using var scope = services.CreateScope();
                        var db = scope.ServiceProvider.GetRequiredService<FireflyContext>();

                        var activeMissionsCount = await db.UserMissions.CountAsync();
                        var facilityIds = await db.UserMissions.Select(m => m.FacilityId).Distinct().ToListAsync();
                        var uniqueFacilityCount = facilityIds.Count;

                        var matchesFoundCount = await db.SystemLogs.CountAsync(l => l.Message.Contains("MATCH FOUND!"));

                        var firstLog = await db.SystemLogs.OrderBy(l => l.Timestamp).FirstOrDefaultAsync();
                        var uptime = firstLog != null ? DateTime.UtcNow - firstLog.Timestamp : TimeSpan.Zero;
                        
                        var totalChecksLogCount = await db.SystemLogs.CountAsync(l => l.Message.Contains("API Check"));

                        var tenMinutesAgo = DateTime.UtcNow.AddMinutes(-10);
                        var checksLast10Min = await db.SystemLogs.CountAsync(l => l.Timestamp >= tenMinutesAgo && l.Message.Contains("API Check"));
                        var rpmPace = checksLast10Min / 10.0;

                        var recentApiLogs = await db.SystemLogs
                            .Where(l => l.Message.Contains("API Check"))
                            .OrderByDescending(l => l.Timestamp)
                            .Take(10)
                            .ToListAsync();

                        double avgRtt = 0;
                        if (recentApiLogs.Any())
                        {
                            var rtts = recentApiLogs.Select(l => 
                            {
                                var m = System.Text.RegularExpressions.Regex.Match(l.Message, @"\((\d+)ms\)");
                                return m.Success ? int.Parse(m.Groups[1].Value) : 0;
                            }).Where(v => v > 0).ToList();
                            if (rtts.Any()) avgRtt = rtts.Average();
                        }

                        var lastJitterLog = await db.SystemLogs
                            .Where(l => l.Message.Contains("Waiting") && l.Message.Contains("Jitter"))
                            .OrderByDescending(l => l.Timestamp)
                            .FirstOrDefaultAsync();
                        
                        var lastJitter = "N/A";
                        if (lastJitterLog != null)
                        {
                            var m = System.Text.RegularExpressions.Regex.Match(lastJitterLog.Message, @"Waiting (\d+)ms");
                            if (m.Success) lastJitter = $"{m.Groups[1].Value} ms";
                        }

                        var errorCount = await db.SystemLogs
                            .CountAsync(l => l.Message.Contains("API ERROR") || l.Message.Contains("TooManyRequests") || l.Message.Contains("SOFT-BLOCK") || l.Message.Contains("TARPIT"));

                        var bestLevelLog = await db.SystemLogs
                            .Where(l => l.Message.Contains("MATCH FOUND!"))
                            .OrderByDescending(l => l.Timestamp)
                            .FirstOrDefaultAsync();
                        
                        var bestLevel = "[grey]None[/]";
                        if (bestLevelLog != null)
                        {
                            var match = System.Text.RegularExpressions.Regex.Match(bestLevelLog.Message, @"Level(\d+)");
                            if (match.Success)
                            {
                                var levelNum = int.Parse(match.Groups[1].Value);
                                var color = levelNum switch
                                {
                                    1 => "gold1",
                                    2 => "green",
                                    3 => "blue",
                                    _ => "cyan"
                                };
                                bestLevel = $"[bold {color}]Level {levelNum}[/]";
                            }
                            else
                            {
                                bestLevel = $"[bold cyan]{bestLevelLog.Message.Split(' ')[2]}[/]";
                            }
                        }

                        var logLimit = Math.Max(25, AnsiConsole.Profile.Height - 10);
                        var logs = await db.SystemLogs
                            .OrderByDescending(l => l.Timestamp)
                            .Take(logLimit)
                            .ToListAsync();

                        IRenderable logPanelBody;
                        if (logs.Count == 0)
                        {
                            logPanelBody = new Markup(
                                "[grey]No log entries yet. Start the worker to stream API checks here.[/]");
                        }
                        else
                        {
                            var logContent = string.Join("\n", logs.Select(l => 
                            {
                                var color = l.Level == "Critical" || l.Level == "Error" ? "red" : (l.Message.Contains("MATCH") ? "green" : "grey");
                                var escapedMessage = Markup.Escape(l.Message);
                                var timestamp = l.Timestamp.ToString("HH:mm:ss");
                                return $"[[{timestamp}]] [{color}]{escapedMessage}[/]";
                            }));
                            logPanelBody = new Markup(logContent);
                        }

                    var table = new Table().Border(TableBorder.Rounded).Expand();
                    table.AddColumn("Metric");
                    table.AddColumn("Value");

                    table.AddRow("[grey]-- Monitor Overview --[/]", "");
                    table.AddRow("Active Missions", $"[bold white]{activeMissionsCount}[/]");
                    table.AddRow("Unique Facilities", $"[bold white]{uniqueFacilityCount} / 8[/]");
                    table.AddRow("Matches Revealed", $"[bold gold3]{matchesFoundCount}[/]");
                    table.AddRow("Best Level", bestLevel);
                    
                    var ctrl = await db.SystemControls.FindAsync("default");
                    var isPaused = ctrl?.IsPaused ?? false;
                    table.AddRow("System Status", isPaused ? "[bold red]PAUSED (Circuit Breaker)[/]" : "[bold green]ACTIVE[/]");
                    table.AddRow("Total Uptime", $"[white]{uptime.Days}d {uptime.Hours}h {uptime.Minutes}m[/]");

                    table.AddEmptyRow();
                    table.AddRow("[grey]-- API & Rate Limits --[/]", "");
                    table.AddRow("Total API Polls", $"[white]{totalChecksLogCount}[/]");
                    table.AddRow("Current Pace (RPM)", $"[yellow]{rpmPace:F2} req/min[/]");
                    
                    var rlDisplay = (ctrl?.RateLimitRemaining.HasValue == true && ctrl?.RateLimitLimit.HasValue == true)
                        ? $"[green]{ctrl.RateLimitRemaining}[/] / {ctrl.RateLimitLimit}"
                        : "[grey]N/A (Anonymous)[/]";
                    table.AddRow("API Budget (Rem/Total)", rlDisplay);

                    table.AddRow("Rolling Avg RTT", avgRtt > 3500 ? $"[bold red]{avgRtt:F0} ms (TARPIT!)[/]" : $"[green]{avgRtt:F0} ms[/]");
                    table.AddRow("Last Jitter Delay", $"[cyan]{lastJitter}[/]");
                    table.AddRow("Total API Errors", errorCount > 0 ? $"[bold red]{errorCount}[/]" : $"[green]0[/]");

                    table.AddEmptyRow();
                    table.AddRow("[yellow]Shortcuts[/]", "");
                    table.AddRow("[white][[T]][/] Force Poll", "[white][[S]][/] Settings");
                    if (isPaused) table.AddRow("[white][[R]][/] [bold green]Resume[/]", "");
                    table.AddRow("[white][[Q]][/] Exit", "");

                    layout["Left"].Update(new Panel(table).Header("System Status").Expand());
                    layout["Right"].Update(new Panel(logPanelBody).Header("Real-time Logs").Expand());

                    ctx.Refresh();

                        if (Console.KeyAvailable)
                        {
                            var key = Console.ReadKey(true);
                            if (key.Key == ConsoleKey.T)
                            {
                                await RequestManualTrigger(services);
                            }
                            else if (key.Key == ConsoleKey.R && isPaused)
                            {
                                await RequestResume(services);
                            }
                            else if (key.Key == ConsoleKey.S)
                            {
                                openSettings = true;
                                break; 
                            }
                            else if (key.Key == ConsoleKey.Escape || key.Key == ConsoleKey.Q)
                            {
                                exitRequested = true;
                                break;
                            }
                        }

                        await Task.Delay(1000);
                        }
                        });

                        if (openSettings)
                        {
                            AnsiConsole.Clear();
                            await ManageSettings(services);
                            AnsiConsole.Clear();
                        }
                    }
                }

    static async Task RequestResume(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FireflyContext>();
        var ctrl = await db.SystemControls.FindAsync("default") ?? new SystemControl { Key = "default" };
        ctrl.IsPaused = false;
        if (db.Entry(ctrl).State == EntityState.Detached) db.SystemControls.Add(ctrl);
        await db.SaveChangesAsync();
        AnsiConsole.MarkupLine("[bold green]Monitoring resumed.[/]");
    }

    static async Task ManageSettings(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FireflyContext>();

        while (true)
        {
            AnsiConsole.Clear();
            var settings = await db.SystemSettings.ToListAsync();
            var choices = settings.Select(s => {
                var val = s.Value;
                bool isSecret = (s.Key.Contains("Token", StringComparison.OrdinalIgnoreCase) || s.Key.Contains("Key", StringComparison.OrdinalIgnoreCase)) 
                                && s.Key != "UseApiKey";
                
                if (isSecret)
                {
                    val = val.Length > 0 ? new string('*', 15) : "[grey]Not Set[/]";
                }
                return $"[cyan]{s.Key}[/]: {val}";
            }).ToList();
            
            choices.Insert(0, "[yellow]Back to Dashboard[/]");
            choices.Add("[grey]--- Manage Level Rules ---[/]");
            choices.Add("[blue]Edit Level Rules[/]");

            var selection = AnsiConsole.Prompt(
                new SelectionPrompt<string>()
                    .Title("[bold yellow]System Settings[/]\n[grey](Use arrows to navigate, Enter to edit)[/]")
                    .PageSize(15)
                    .AddChoices(choices));

            if (selection == "[yellow]Back to Dashboard[/]") break;
            if (selection == "[grey]--- Manage Level Rules ---[/]") continue;
            
            if (selection == "[blue]Edit Level Rules[/]")
            {
                await ManageLevelRules(db);
                continue;
            }

            var key = selection.Split(':')[0].Replace("[cyan]", "").Replace("[/]", "").Trim();
            var currentSetting = settings.First(s => s.Key == key);
            
            AnsiConsole.MarkupLine($"\nEditing [bold yellow]{key}[/]");
            string newVal;
            if (key.Contains("Token", StringComparison.OrdinalIgnoreCase))
            {
                 newVal = AnsiConsole.Prompt(
                    new TextPrompt<string>("Enter new token:")
                        .PromptStyle("red")
                        .Secret()).Trim();
            }
            else
            {
                newVal = AnsiConsole.Ask<string>($"Enter new value for [cyan]{key}[/]:", currentSetting.Value).Trim();
            }
            
            currentSetting.Value = newVal;
            db.Update(currentSetting);

            var ctrl = await db.SystemControls.FindAsync("default") ?? new SystemControl { Key = "default" };
            ctrl.SettingsUpdatedAt = DateTime.UtcNow;
            if (db.Entry(ctrl).State == EntityState.Detached) db.SystemControls.Add(ctrl);
            
            await db.SaveChangesAsync();
            AnsiConsole.MarkupLine("[green]Setting updated successfully![/]");
            await Task.Delay(800);
        }
    }

    static async Task ManageLevelRules(FireflyContext db)
    {
        while (true)
        {
            AnsiConsole.Clear();
            var rules = await db.LevelRules.OrderByDescending(r => r.Value).ToListAsync();
            var choices = rules.Select(r => $"[cyan]{r.Name}[/]: {r.Description} (Prio: {r.Value})").ToList();
            choices.Insert(0, "[yellow]Back[/]");

            var selection = AnsiConsole.Prompt(
                new SelectionPrompt<string>()
                    .Title("[bold yellow]Level Rules Management[/]")
                    .AddChoices(choices));

            if (selection == "[yellow]Back[/]") break;

            var name = selection.Split(':')[0].Replace("[cyan]", "").Replace("[/]", "").Trim();
            var rule = rules.First(r => r.Name == name);

            AnsiConsole.MarkupLine($"\nEditing [bold yellow]{name}[/]");
            rule.Value = AnsiConsole.Ask<int>("New Priority:", rule.Value);
            rule.MinNights = AnsiConsole.Ask<int>("New Min Nights:", rule.MinNights);
            rule.RequireWeekdays = AnsiConsole.Ask<int>("New Require Weekdays:", rule.RequireWeekdays);
            rule.Description = AnsiConsole.Ask<string>("New Description:", rule.Description);

            db.Update(rule);
            var ctrl = await db.SystemControls.FindAsync("default") ?? new SystemControl { Key = "default" };
            ctrl.SettingsUpdatedAt = DateTime.UtcNow;
            if (db.Entry(ctrl).State == EntityState.Detached) db.SystemControls.Add(ctrl);
            
            await db.SaveChangesAsync();
            AnsiConsole.MarkupLine("[green]Rule updated![/]");
            await Task.Delay(800);
        }
    }

    static async Task RequestManualTrigger(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FireflyContext>();
        var ctrl = await db.SystemControls.FindAsync("default") ?? new SystemControl { Key = "default" };
        
        ctrl.ManualTriggerRequestAt = DateTime.UtcNow;
        if (db.Entry(ctrl).State == EntityState.Detached) db.SystemControls.Add(ctrl);
        else db.Update(ctrl);
        
        await db.SaveChangesAsync();
        AnsiConsole.MarkupLine("[bold yellow]Manual poll requested...[/]");
    }
}
