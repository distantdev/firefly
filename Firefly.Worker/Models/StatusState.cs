namespace Firefly.Worker.Models;

public class StatusState
{
    public DateTime? LastCheckTime { get; set; }
    public int TotalChecks { get; set; }
    public double AvgRTT { get; set; }
    public string FacilityName { get; set; } = "Unknown";
    public int ActiveMissions { get; set; }
    public int UniqueFacilities { get; set; }
    public int? RateLimitLimit { get; set; }
    public int? RateLimitRemaining { get; set; }
    public bool CircuitBroken { get; set; }
    public int TotalMatchesFound { get; set; }
    public DateTime StartupTime { get; } = DateTime.UtcNow;
}
