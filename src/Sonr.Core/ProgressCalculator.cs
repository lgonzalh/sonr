namespace Sonr.Core;

public static class ProgressCalculator
{
    private static readonly double[] WithDiagram = [4, 6, 52, 20, 12, 6];
    private static readonly double[] WithoutDiagram = [4, 6, 64, 20, 0, 6];

    public static int Weight(ProcessingStage stage, bool includeAnalysis)
    {
        var weights = includeAnalysis ? WithDiagram : WithoutDiagram;
        return (int)Math.Round(weights[(int)stage]);
    }

    public static double VideoPercent(ProcessingStage stage, double stageFraction, bool includeAnalysis)
    {
        stageFraction = Math.Clamp(stageFraction, 0, 1);
        var weights = includeAnalysis ? WithDiagram : WithoutDiagram;
        var completed = 0d;
        for (var i = 0; i < (int)stage; i++) completed += weights[i];
        completed += weights[(int)stage] * stageFraction;
        return Math.Clamp(completed, 0, 100);
    }

    public static double QueuePercent(IEnumerable<(double Percent, double DurationSeconds)> jobs)
    {
        var items = jobs.Where(j => j.DurationSeconds > 0).ToArray();
        if (items.Length == 0) return 0;
        return Math.Clamp(items.Sum(j => j.Percent * j.DurationSeconds) / items.Sum(j => j.DurationSeconds), 0, 100);
    }

    public static int Threads(int logicalProcessors, string useCpu) =>
        Math.Max(1, useCpu switch
        {
            "Suave" => logicalProcessors / 3,
            "Máximo" => logicalProcessors - 2,
            _ => logicalProcessors / 2
        });

    public static int AutomaticThreads(int logicalProcessors) => Math.Max(1, logicalProcessors / 2);

    public static TimeSpan EstimateRemaining(double durationSeconds, double percent, double speed)
    {
        if (durationSeconds <= 0 || percent >= 100) return TimeSpan.Zero;
        speed = speed > 0 ? speed : 1;
        var remainingMedia = durationSeconds * (1 - Math.Clamp(percent / 100d, 0, 1));
        return TimeSpan.FromSeconds(remainingMedia / speed);
    }
}
