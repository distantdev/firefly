using Firefly.Core.Data;
using Firefly.Worker;
using Firefly.Worker.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);

var token = args.Length > 0 ? args[0] : Environment.GetEnvironmentVariable("DISCORD_BOT_TOKEN");
if (!string.IsNullOrEmpty(token))
{
    builder.Configuration["DISCORD_BOT_TOKEN"] = token;
}

builder.Services.AddSingleton<Firefly.Worker.Models.StatusState>();
builder.Services.AddSingleton<DiscordService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<DiscordService>());
builder.Services.AddDbContext<FireflyContext>();
builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();
