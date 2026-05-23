# Firefly: Multi-Tenant Availability Monitor (v2.0.0)

## 1. Project Overview
Firefly is a high-stealth, autonomous reservation engine developed in .NET 10. It operates as a **multi-tenant service** where individual Discord users manage their own campsite search criteria via slash commands. The system utilizes grouped API batching and residential-IP safe rate limiting.

---

## 2. System Architecture
- **Language:** C# / .NET 10
- **Platform:** Linux-ARM64 (Raspberry Pi 5)
- **Projects:**
  - `Firefly.Core`: Shared entities (`UserMission`), heuristic evaluation engine, and JA4 TLS configuration.
  - `Firefly.Worker`: Persistent 24/7 daemon hosting the multi-tenant monitoring loop, Discord slash commands, and circuit breaker watchdog.
  - `Firefly.CLI`: TUI via `Spectre.Console` for real-time monitoring of all active missions and system telemetry.
- **Data Store:** SQLite (EF Core) with Write-Ahead Logging (WAL) for multi-process concurrency.

---

## 3. Multi-Tenancy & Batching
### 3.1 Mission Management
- **One Mission Per User:** Enforced using `DiscordUserId` as the Primary Key in the `UserMissions` table.
- **Commands:**
    - `/monitor <facility_id> <start_date> <end_date> <min_nights>`: UPSERT mission.
    - `/cancel`: Stop active monitoring.
    - `/status`: View system health and personal mission status.

### 3.2 Facility Batching & Fan-Out
- **Grouping:** All active missions are grouped by `FacilityId`.
- **Optimization:** The worker makes exactly **one API call per facility**, then evaluates the results against every user's specific date range and night requirements.
- **Limit:** The system enforces a hard cap of **8 unique facilities** per loop cycle.

---

## 4. Heuristic Level Engine
The engine evaluates availability blocks against a user's specific `TargetWindow` and `MinNights`.

### 4.1 Constraints & Tie-Breakers
1. **Intersection:** Availability is only counted if it falls within the user's `TargetWindow`.
2. **Priority:** Resolved by: Highest consecutive nights > Most weekdays (M-Th) > Lowest alphanumeric Campsite ID.

### 4.2 Dynamic Level Rules
Defined in `settings.json`, mapped to levels 1-3 based on user-defined criteria for nights and weekdays.

---

## 5. Stealth & Safety Layer
### 5.1 JA4 TLS & Header Ordering
- **TLS Fingerprinting:** Custom `SocketsHttpHandler` to match **Chrome on Linux**.
- **Header Protocol:** Outbound HTTP/2 requests maintain a rigid, immutable header order.

### 5.2 Global & Inter-Facility Jitter
- **Inter-Facility:** A secondary Gaussian delay (Mean/4) is applied between different facility polls within a single loop.
- **Global Loop Jitter:** A primary Gaussian delay is applied after all facilities have been polled.

### 5.3 Safety Circuit Breakers
- **Auth/WAF Breaker:** Shutdown on `401`, `403`, `429`, or non-JSON responses.
- **Tarpit Breaker:** Shutdown if rolling average RTT (last 3 requests) exceeds **3,500ms**.

---

## 6. API Protocol & Rate Limits
### 6.1 Endpoints
- **Availability:** `GET https://www.recreation.gov/api/camps/availability/campground/{id}/month?start_date={ISO_DATE}`
- **Authentication:** Optional `apikey` header for RIDB registered accounts.

### 6.2 Rate Limit Tiers (RIDB Baseline)
| Tier | Hourly Limit | Daily Limit | Minute Limit |
| :--- | :--- | :--- | :--- |
| **Standard (API Key)** | 1,000 requests | N/A | 50 requests |
| **Anonymous/Demo** | 30 requests | 50 requests | N/A |

### 6.3 Usage Monitoring
The system monitors real-time usage via HTTP response headers:
- `X-RateLimit-Limit`: Total allowed requests in the rolling window.
- `X-RateLimit-Remaining`: Remaining request budget.
- **Validation:** Response must have `Content-Type: application/json`.
