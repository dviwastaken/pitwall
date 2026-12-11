namespace PitWall.Services.Race;

public static class IRatingCalculator
{
    private static readonly double Br1 = 1600.0 / Math.Log(2);

    /// <summary>Yarış sonucuna göre tahmini iRating değişimi. Girdi sırası korunur; pozisyonlar 1 tabanlıdır.</summary>
    public static double[] EstimateChanges(IReadOnlyList<(int iRating, int position)> field)
    {
        var n = field.Count;
        var result = new double[n];
        if (n < 2) return result;

        var e = new double[n];
        for (var i = 0; i < n; i++) e[i] = Math.Exp(-field[i].iRating / Br1);

        for (var i = 0; i < n; i++)
        {
            var expected = 0.0;
            for (var j = 0; j < n; j++)
            {
                if (j == i) continue;
                expected += (1 - e[i]) * e[j] / ((1 - e[j]) * e[i] + (1 - e[i]) * e[j]);
            }
            var fudge = (n / 2.0 - field[i].position) / 100.0;
            result[i] = (n - field[i].position - expected - fudge) * 200.0 / n;
        }
        return result;
    }
}

public static class Sof
{
    private static readonly double Br1 = 1600.0 / Math.Log(2);

    /// <summary>Alan gücü: BR1 · ln(N / Σ exp(−iR/BR1)). Boş girdi → 0.</summary>
    public static double Compute(IEnumerable<int> iRatings)
    {
        var n = 0;
        var sum = 0.0;
        foreach (var r in iRatings) { n++; sum += Math.Exp(-r / Br1); }
        return n == 0 || sum <= 0 ? 0 : Br1 * Math.Log(n / sum);
    }
}
