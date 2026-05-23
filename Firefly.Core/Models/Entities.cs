using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Firefly.Core.Models;

public class SystemLog
{
    [Key]
    public int Id { get; set; }
    public string Message { get; set; } = string.Empty;
    public string Level { get; set; } = "Info";
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
}

public class ApiRequestLog
{
    [Key]
    public int Id { get; set; }
    public string FacilityId { get; set; } = string.Empty;
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    public int StatusCode { get; set; }
}

public class SystemControl
{
    [Key]
    public string Key { get; set; } = "default";
    public DateTime? ManualTriggerRequestAt { get; set; }
    public DateTime? SettingsUpdatedAt { get; set; }
    public bool IsPaused { get; set; }
    public int? RateLimitLimit { get; set; }
    public int? RateLimitRemaining { get; set; }
}

public class FacilityInfo
{
    [Key]
    public string FacilityId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public DateTime LastUpdated { get; set; } = DateTime.UtcNow;
}

public class CampsiteAvailability
{
    [Key]
    public int Id { get; set; }
    public string CampsiteId { get; set; } = string.Empty;
    public string SiteName { get; set; } = string.Empty;
    public string FacilityId { get; set; } = string.Empty;
    public DateTime Date { get; set; }
    public bool IsAvailable { get; set; }
    public DateTime LastChecked { get; set; }
}

public class UserMission
{
    [Key]
    public ulong DiscordUserId { get; set; }
    public string FacilityId { get; set; } = string.Empty;
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
    public int MinNights { get; set; }
    public DateTime? LastAlertSentAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class SystemSetting
{
    [Key]
    public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
}

public class LevelRuleConfig
{
    [Key]
    public string Name { get; set; } = string.Empty;
    public int Value { get; set; }
    public int MinNights { get; set; }
    public int RequireWeekdays { get; set; }
    public string Description { get; set; } = string.Empty;
}

public class MissionConfig
{
    public MissionSettings Settings { get; set; } = new();
    public DiscordConfig DiscordConfig { get; set; } = new();
    public Dictionary<string, LevelRequirement> LevelRequirements { get; set; } = new();
}

public class LevelRequirement
{
    public int MinNights { get; set; }
    public int RequireWeekdays { get; set; }
    public string Description { get; set; } = string.Empty;
}

public class TargetWindow
{
    public DateTime Start { get; set; }
    public DateTime End { get; set; }
}

public class MissionSettings
{
    public int MeanMs { get; set; }
    public int StdDevMs { get; set; }
    public int MinWaitMs { get; set; }
}

public class DiscordConfig
{
    public string AlertRoleId { get; set; } = string.Empty;
    public string ChannelId { get; set; } = string.Empty;
}
