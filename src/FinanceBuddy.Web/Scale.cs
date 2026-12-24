namespace FinanceBuddy.Web;

/// <summary>Achse eines Diagramms mit runden Schritten.</summary>
public sealed record Scale(long Min, long Max, IReadOnlyList<long> Ticks)
{
    /// <summary>Abstand von oben in Prozent.</summary>
    public double Top(long value) => 100.0 * (Max - value) / (Max - Min);

    public static Scale Around(long lowest, long highest, int steps = 4)
    {
        var range = Math.Max(highest - lowest, 100);
        var rough = (double)range / steps;
        var power = Math.Pow(10, Math.Floor(Math.Log10(rough)));
        var step = (long)Math.Max(1, new[] { 1, 2, 2.5, 5, 10 }.First(f => f * power >= rough * 0.999) * power);

        var min = (long)Math.Floor((double)lowest / step) * step;
        var max = (long)Math.Ceiling((double)highest / step) * step;
        if (max == min)
            max += step;

        return new Scale(min, max, [.. Enumerable.Range(0, (int)((max - min) / step) + 1).Select(i => min + i * step)]);
    }
}
