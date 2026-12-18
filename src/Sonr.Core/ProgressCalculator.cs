namespace Sonr.Core;

public static class ProgressCalculator
{
    private static readonly double[] FlowA = [5, 7, 88, 0, 0, 0];
    private static readonly double[] FlowBWithDiagram = [0, 0, 0, 55, 35, 10];
    private static readonly double[] FlowBWithoutDiagram = [0, 0, 0, 85, 0, 15];

    public static int Weight(ProcessingStage stage, bool includeAnalysis, bool isFlowA)
    {
        double[] weights;
        if (isFlowA)
            weights = FlowA;
        else
            weights = includeAnalysis ? FlowBWithDiagram : FlowBWithoutDiagram;
        return (int)Math.Round(weights[(int)stage]);
    }

    public static double VideoPercent(ProcessingStage stage, double stageFraction, bool includeAnalysis, bool isFlowA)
    {
        stageFraction = Math.Clamp(stageFraction, 0, 1);
        double[] weights;
        if (isFlowA)
            weights = FlowA;
        else
            weights = includeAnalysis ? FlowBWithDiagram : FlowBWithoutDiagram;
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
