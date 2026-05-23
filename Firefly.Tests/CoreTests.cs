using Firefly.Core.Heuristics;
using Firefly.Core.Models;
using Firefly.Core.Stealth;
using Xunit;

namespace Firefly.Tests;

public class CoreTests
{
    private (MissionConfig config, TargetWindow window) CreateMockSetup()
    {
        var window = new TargetWindow { Start = new DateTime(2026, 5, 20), End = new DateTime(2026, 5, 27) };
        var config = new MissionConfig
        {
            LevelRequirements = new Dictionary<string, LevelRequirement>
            {
                { "Level10", new LevelRequirement { MinNights = 4, RequireWeekdays = 2, Description = "Dream" } },
                { "Level5", new LevelRequirement { MinNights = 2, RequireWeekdays = 0, Description = "Solid" } },
                { "Level1", new LevelRequirement { MinNights = 1, RequireWeekdays = 0, Description = "Scrappy" } }
            }
        };
        return (config, window);
    }

    [Fact]
    public void DynamicLevelRule_Should_Match_HighLevel()
    {
        var (config, window) = CreateMockSetup();
        var rule = new DynamicLevelRule("Level10", 10);
        var dates = new List<DateTime>
        {
            new(2026, 5, 20), new(2026, 5, 21), new(2026, 5, 22), new(2026, 5, 23) // Wed, Thu, Fri, Sat
        };

        var result = rule.Evaluate("site1", "Site 001", dates, window, config);

        Assert.Equal("Level10", result.Level);
        Assert.Equal(10, result.Value);
        Assert.Equal(4, result.ConsecutiveNights);
    }

    [Fact]
    public void LevelEvaluator_Should_Prioritize_HigherLevel()
    {
        var (config, window) = CreateMockSetup();
        var evaluator = new LevelEvaluator(new List<ILevelRule>
        {
            new DynamicLevelRule("Level1", 1),
            new DynamicLevelRule("Level5", 5),
            new DynamicLevelRule("Level10", 10)
        });

        var dates = new List<DateTime>
        {
            new(2026, 5, 20), new(2026, 5, 21), new(2026, 5, 22), new(2026, 5, 23) 
        };

        var result = evaluator.GetBestResult("site1", "Site 001", dates, window, config);

        Assert.Equal("Level10", result.Level);
        Assert.Equal(10, result.Value);
    }

    [Fact]
    public void GaussianJitter_Should_Respect_MinWait()
    {
        for (int i = 0; i < 100; i++)
        {
            var wait = GaussianJitter.CalculateWait(100, 50, 200);
            Assert.True(wait >= 200);
        }
    }
}
