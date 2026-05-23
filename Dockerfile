# Build Stage
FROM mcr.microsoft.com/dotnet/sdk:10.0-preview AS build
WORKDIR /source

# Copy solution and project files
COPY Firefly.slnx .
COPY Firefly.Core/Firefly.Core.csproj Firefly.Core/
COPY Firefly.Worker/Firefly.Worker.csproj Firefly.Worker/
COPY Firefly.CLI/Firefly.CLI.csproj Firefly.CLI/
COPY Firefly.Tests/Firefly.Tests.csproj Firefly.Tests/

# Restore dependencies
RUN dotnet restore

# Copy everything else and build
COPY . .
WORKDIR /source/Firefly.Worker
RUN dotnet publish -c Release -o /app --no-restore

# Runtime Stage
FROM mcr.microsoft.com/dotnet/runtime:10.0-preview AS runtime
WORKDIR /app
COPY --from=build /app .

# Create data directory for SQLite
RUN mkdir -p /app/data

# Entry point
ENTRYPOINT ["dotnet", "Firefly.Worker.dll"]
