# Firefly: Context & Development Guide

This document provides foundational context, architectural mandates, and operational guidance for the **Firefly** project.

## 1. Project Overview
**Firefly** is a high-stealth, autonomous reservation engine developed in .NET 10. It is a **multi-tenant service** where users manage individual campsite search criteria via Discord slash commands. The system utilizes grouped API batching and residential-IP safe rate limiting.

### Core Projects
- **`Firefly.Core`**: The domain layer. Contains `UserMission` models, the dynamic **Heuristic Level Engine**, and JA4 TLS configuration.
- **`Firefly.Worker`**: The 24/7 background service. Handles Discord commands, facility batching, monitoring loops, and safety circuit breakers.
- **`Firefly.CLI`**: A terminal-based UI (Spectre.Console) for real-time monitoring of all active missions and system telemetry.
- **`Firefly.Tests`**: Unit tests for core logic and heuristic evaluation rules.

### Tech Stack
- **Language**: C# / .NET 10
- **Database**: SQLite (EF Core) with WAL mode for multi-process concurrency.
- **Libraries**: `Spectre.Console` (TUI), `Discord.Net` (Discord integration), `Microsoft.EntityFrameworkCore.Sqlite`.

---

## 2. Key Architectural Mandates

### Multi-Tenant Missions
- **One Mission Per User**: Enforced using `DiscordUserId` as the Primary Key in the `UserMissions` table.
- **Facility Batching**: Missions are grouped by `FacilityId` to ensure only ONE API call is made per facility per loop, even if multiple users are monitoring it.
- **Hard Cap**: The system is limited to monitoring the first **8 unique facilities** detected in the mission pool to ensure loop performance and IP safety.

### Heuristic Level Engine
Evaluates availability against a user's specific `TargetWindow` and `MinNights`:
- **Level 1 (Dream Stay)**: >= 4 consecutive nights AND includes >= 2 weekdays (M-Th).
- **Level 2 (Solid Block)**: 2–3 consecutive nights.
- **Level 3 (Scrappy Survival)**: 1 night.
- **Dynamic Rules**: Level requirements are defined in `settings.json` and matched via Regex (`Level(\d+)`).

### Stealth & Safety
- **JA4 TLS**: The `Ja4HttpClientFactory` must be used for all external API calls.
- **Gaussian Jitter**: Applied globally between different facility polls and at the end of every full mission loop.
- **Absolute Circuit Breaker**: Immediate termination on `401`, `403`, or `429` errors, or if rolling RTT average exceeds **3,500ms**.
- **Alert Cooldown**: 4-hour throttle for repeat notifications per user, bypassed only by Level 1 (Dream) matches.

---

## 3. Discord Management
Users interact with Firefly via global slash commands:
- `/monitor <facility_id> <start_date> <end_date> <min_nights>`: Create or update a mission.
- `/cancel`: Stop your active monitoring mission.
- `/status`: View system health and your personal mission details.

---

## 4. Building and Running

### Prerequisites
- .NET 10 SDK
- `DISCORD_BOT_TOKEN` environment variable OR command-line argument.
- *Note: `settings.json` is no longer required. The system seeds defaults into SQLite on first launch.*

### Key Commands
- **Run Worker**: `dotnet run --project Firefly.Worker -- "YOUR_TOKEN"`
- **Run CLI**: `dotnet run --project Firefly.CLI`
- **Build All Platforms**: `.\build-all.ps1`
- **Test**: `dotnet test`

---

## 5. Dynamic Configuration
Firefly stores all operational parameters in the database. You can manage these in real-time without restarting the bot.

### Discord Management
- `/status`: View system health and your personal mission.
- `/monitor`: Request a new campsite search.
- `/settings view/set`: Manage jitter and Discord notification IDs.
- `/levels list/set`: Configure heuristic evaluation rules.

### CLI Monitor
- Press **`[S]`** on the dashboard to open the terminal-based settings editor.
- Press **`[T]`** to force an immediate API poll across all missions.

---

## 4. Deployment Strategy
Firefly uses a **Self-Contained Single-File** deployment model. This means the executable contains the entire .NET runtime, so you do **not** need to install .NET on your Raspberry Pi or target machine.

### One-Click Build
Run `.\build-all.ps1` to generate binaries for:
- **Windows** (`dist/windows/`)
- **Raspberry Pi 5** (`dist/pi5/`)
- **macOS** (`dist/mac/`)

### Pi 5 Installation
1. Copy the `Firefly.Worker` binary to your Pi.
2. Grant execution permissions: `chmod +x Firefly.Worker`.
3. (Optional) Set up the `systemd` service for 24/7 background persistence (see `spec.md` for template).

### Docker Deployment (Oracle/DigitalOcean)
1. Ensure Docker and Docker Compose are installed.
2. Create a `.env` file in the project root with your token:
   `DISCORD_BOT_TOKEN=your_discord_bot_token_here`
3. Launch the container in detached mode:
   `docker-compose up -d --build`
4. The bot will automatically initialize the database in the `./data` folder on your host.

---

## 5. CI/CD (GitHub Actions)
The project includes a GitHub Action in `.github/workflows/deploy.yml` that automatically builds and deploys to Oracle Cloud on every push to `main`.

### Required GitHub Secrets
To use the automated deployment, you must add the following **Secrets** to your GitHub repository:
- `ORACLE_HOST`: The IP address of your Oracle VM.
- `ORACLE_USER`: The SSH username (usually `ubuntu` or `opc`).
- `ORACLE_SSH_KEY`: Your private SSH key (PEM format).
- `DISCORD_BOT_TOKEN`: The bot token for the production environment.

### Workflow Overview
1. **Build & Push**: Builds a `linux/arm64` Docker image and pushes it to **GitHub Container Registry (GHCR)**.
2. **Deploy**: SSHs into your VM, generates a fresh `docker-compose.yml`, pulls the latest image, and restarts the service.
