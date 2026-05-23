# Firefly

Autonomous Recreation.gov campsite monitor built on .NET 10. Users set search missions via Discord; the worker polls the public availability API, evaluates matches with configurable heuristics, and sends alerts when sites open up.

## Projects

| Project | Role |
|---------|------|
| `Firefly.Core` | Domain models, heuristic engine, SQLite context, HTTP stealth helpers |
| `Firefly.Worker` | 24/7 background service: API polling, Discord bot, circuit breaker |
| `Firefly.CLI` | Terminal dashboard for live logs, settings, and manual poll triggers |
| `Firefly.Tests` | Unit tests for core heuristics and jitter |

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- A Discord bot token with slash commands enabled

## Quick start

```bash
# Terminal 1: run the worker (token via env or first CLI arg)
export DISCORD_BOT_TOKEN=your_token_here
dotnet run --project Firefly.Worker

# Terminal 2: open the monitor dashboard
dotnet run --project Firefly.CLI
```

On first launch the worker seeds default settings and level rules into SQLite (`firefly.db` at the repo root, or `FIREFLY_DB_PATH` if set).

Configure Discord channel and jitter settings from the CLI (`S` for settings) or via `/settings` in Discord.

## Discord commands

| Command | Description |
|---------|-------------|
| `/monitor` | Start or update your campsite search |
| `/cancel` | Stop your active mission |
| `/status` | System health and your mission |
| `/resume` | Resume after a circuit-breaker pause |
| `/settings` | View or update global settings |
| `/levels` | View or edit heuristic level rules |
| `/history` | Recent match log |
| `/stop_bot` | Shut down the worker process |

## CLI shortcuts

| Key | Action |
|-----|--------|
| `T` | Force an immediate API poll |
| `S` | Edit system settings |
| `R` | Resume when paused |
| `Q` | Exit dashboard |

## Build and test

```bash
dotnet test
dotnet build
./build-all.ps1   # self-contained binaries for Windows, Pi, macOS
```

## Docker

```bash
echo "DISCORD_BOT_TOKEN=your_token" > .env
docker compose up -d --build
```

The database is persisted in `./data` on the host.

## Safety

Firefly uses Gaussian jitter between polls, tracks API rate-limit headers, and pauses on auth errors, soft-blocks, or high latency (tarpit detection). See `spec.md` for full design notes.

## License

Private project. All rights reserved unless otherwise noted by the repository owner.
