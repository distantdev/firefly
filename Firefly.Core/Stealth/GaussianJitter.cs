namespace Firefly.Core.Stealth;

public static class GaussianJitter
{
    private static readonly Random _random = new();

    /// <summary>
    /// Generates a standard normal random variable (Z) using Box-Muller transformation.
    /// Z = sqrt(-2 * ln(U1)) * cos(2 * PI * U2)
    /// </summary>
    public static double GenerateZ()
    {
        double u1 = 1.0 - _random.NextDouble(); // (0, 1]
        double u2 = 1.0 - _random.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }

    /// <summary>
    /// Calculates Wait = Mean + (StdDev * Z), clamped to MinWaitMs.
    /// </summary>
    public static int CalculateWait(int meanMs, int stdDevMs, int minWaitMs)
    {
        double z = GenerateZ();
        double wait = meanMs + (stdDevMs * z);
        return (int)Math.Max(wait, minWaitMs);
    }
}
