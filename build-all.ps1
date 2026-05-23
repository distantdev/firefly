# Firefly Multi-Platform Build Script
# Generates self-contained single-file binaries for all target platforms.

$projects = @("Firefly.Worker", "Firefly.CLI")
$platforms = @(
    @{ Name = "windows"; RID = "win-x64" },
    @{ Name = "pi5";     RID = "linux-arm64" },
    @{ Name = "mac";     RID = "osx-arm64" }
)

Write-Host "🚀 Starting Firefly Build Pipeline..." -ForegroundColor Cyan

if (Test-Path "dist") {
    Remove-Item -Recurse -Force "dist"
}

foreach ($plat in $platforms) {
    Write-Host "`n📦 Building for $($plat.Name) ($($plat.RID))..." -ForegroundColor Yellow
    foreach ($proj in $projects) {
        Write-Host "   - Publishing $proj..." -ForegroundColor White
        dotnet publish $proj/$proj.csproj `
            -r $($plat.RID) `
            -c Release `
            --self-contained true `
            -p:PublishSingleFile=true `
            -p:IncludeNativeLibrariesForSelfExtract=true `
            -o "dist/$($plat.Name)/$proj" `
            --nologo
    }
}

Write-Host "`n✅ Build Complete! Binaries are in the /dist folder." -ForegroundColor Green
Write-Host "Note: For Linux/Mac, remember to 'chmod +x' the files after deployment." -ForegroundColor Gray
