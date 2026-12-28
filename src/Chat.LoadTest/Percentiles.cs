namespace Chat.LoadTest;

public static class Percentiles
{
    /// <summary>
    /// Nearest-rank percentile: the smallest sample that at least <paramref name="percent"/> % of the
    /// samples do not exceed. <paramref name="sorted"/> must be in ascending order. 0 without samples.
    /// </summary>
    public static double Of(IReadOnlyList<double> sorted, double percent)
    {
        if (sorted.Count == 0)
        {
            return 0;
        }

        int rank = (int)Math.Ceiling(percent / 100 * sorted.Count);
        return sorted[Math.Clamp(rank, 1, sorted.Count) - 1];
    }
}
