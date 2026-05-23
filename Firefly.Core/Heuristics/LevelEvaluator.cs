using Firefly.Core.Models;

namespace Firefly.Core.Heuristics;

public record EvaluationResult(string Level, int Value, int ConsecutiveNights, int Weekdays, string CampsiteId, string CampsiteName, DateTime? StartDate = null, DateTime? EndDate = null);

public interface ILevelRule
{
    EvaluationResult Evaluate(string campsiteId, string campsiteName, List<DateTime> availableDates, TargetWindow window, MissionConfig config);
}

public class LevelEvaluator
{
    private List<ILevelRule> _rules;

    public LevelEvaluator(List<ILevelRule> rules)
    {
        _rules = rules;
    }

    public void UpdateRules(List<ILevelRule> rules)
    {
        _rules = rules;
    }

    public EvaluationResult GetBestResult(string campsiteId, string campsiteName, List<DateTime> availableDates, TargetWindow window, MissionConfig config)
    {
        var results = _rules.Select(r => r.Evaluate(campsiteId, campsiteName, availableDates, window, config))
                           .Where(r => r.Value > 0)
                           .OrderByDescending(r => r.Value) // Higher number is better
                           .ThenByDescending(r => r.ConsecutiveNights)
                           .ThenByDescending(r => r.Weekdays)
                           .ThenBy(r => r.CampsiteId)
                           .ToList();

        return results.FirstOrDefault() ?? new EvaluationResult("None", 0, 0, 0, campsiteId, campsiteName);
    }
}
