using Firefly.Core.Models;

namespace Firefly.Core.Heuristics;

public abstract class BaseConsecutiveNightsRule : ILevelRule
{
    public abstract EvaluationResult Evaluate(string campsiteId, string campsiteName, List<DateTime> availableDates, TargetWindow window, MissionConfig config);

    protected (int maxConsecutive, int weekdaysInMax, DateTime? start, DateTime? end) GetConsecutiveStats(List<DateTime> availableDates, TargetWindow window)
    {
        // Intersection First
        // User intent: Window.End is the last night they want to SLEEP there (staying THROUGH that day).
        // Therefore, we include dates through Window.End.Date inclusive.
        var targetDates = availableDates
            .Where(d => d.Date >= window.Start.Date && d.Date <= window.End.Date)
            .OrderBy(d => d)
            .ToList();

        if (!targetDates.Any()) return (0, 0, null, null);

        int maxConsecutive = 0;
        int currentConsecutive = 1;
        int weekdaysInCurrent = IsWeekday(targetDates[0]) ? 1 : 0;
        int weekdaysInMax = 0;
        
        DateTime? bestStart = targetDates[0];
        DateTime? currentStart = targetDates[0];

        for (int i = 1; i < targetDates.Count; i++)
        {
            if (targetDates[i] == targetDates[i - 1].AddDays(1))
            {
                currentConsecutive++;
                if (IsWeekday(targetDates[i])) weekdaysInCurrent++;
            }
            else
            {
                if (currentConsecutive > maxConsecutive || (currentConsecutive == maxConsecutive && weekdaysInCurrent > weekdaysInMax))
                {
                    maxConsecutive = currentConsecutive;
                    weekdaysInMax = weekdaysInCurrent;
                    bestStart = currentStart;
                }

                currentConsecutive = 1;
                weekdaysInCurrent = IsWeekday(targetDates[i]) ? 1 : 0;
                currentStart = targetDates[i];
            }
        }

        if (currentConsecutive > maxConsecutive || (currentConsecutive == maxConsecutive && weekdaysInCurrent > weekdaysInMax))
        {
            maxConsecutive = currentConsecutive;
            weekdaysInMax = weekdaysInCurrent;
            bestStart = currentStart;
        }

        DateTime? bestEnd = bestStart?.AddDays(maxConsecutive); // End date is usually day of checkout (start + nights)
        return (maxConsecutive, weekdaysInMax, bestStart, bestEnd);
    }

    protected bool IsWeekday(DateTime date)
    {
        return date.DayOfWeek != DayOfWeek.Friday && 
               date.DayOfWeek != DayOfWeek.Saturday && 
               date.DayOfWeek != DayOfWeek.Sunday;
    }
}

public class DynamicLevelRule : BaseConsecutiveNightsRule
{
    private readonly string _levelKey;
    private readonly int _levelValue;

    public DynamicLevelRule(string levelKey, int levelValue)
    {
        _levelKey = levelKey;
        _levelValue = levelValue;
    }

    public override EvaluationResult Evaluate(string campsiteId, string campsiteName, List<DateTime> availableDates, TargetWindow window, MissionConfig config)
    {
        if (!config.LevelRequirements.TryGetValue(_levelKey, out var req)) 
            return new EvaluationResult("None", 0, 0, 0, campsiteId, campsiteName);
        
        var stats = GetConsecutiveStats(availableDates, window);
        if (stats.maxConsecutive >= req.MinNights && stats.weekdaysInMax >= req.RequireWeekdays)
        {
            return new EvaluationResult(_levelKey, _levelValue, stats.maxConsecutive, stats.weekdaysInMax, campsiteId, campsiteName, stats.start, stats.end);
        }
        return new EvaluationResult("None", 0, 0, 0, campsiteId, campsiteName);
    }
}
