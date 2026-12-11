namespace PitWall.Services.Demo;

/// <summary>Hafif fizik: ivme/fren sınırları ve ileri-geri geçişle hız profili.</summary>
public static class DemoDynamics
{
    public const double G = 9.80665;
    public const double VTop = 73.6;   // 265 km/s
    public const double Mu = 1.7;

    public static double Thrust(double v) => 6.2 * (1 - 0.35 * v / VTop);
    public static double Drag(double v) { var r = v / VTop; return 6.2 * 0.65 * r * r; }
    public static double BrakeDecel(double v) { var r = v / VTop; return 1.5 * G * (1 + 0.3 * r * r); }
    public static double MaxAccel(double v) => 1.1 * Thrust(v);

    /// <summary>Viraj tutuş sınırı (m/s) tablosu.</summary>
    public static double[] GripCap(DemoTrack t)
    {
        var cap = new double[t.N];
        for (var i = 0; i < t.N; i++)
        {
            var k = Math.Abs(t.Kappa[i]);
            cap[i] = k < 1e-6 ? VTop : Math.Min(VTop, Math.Sqrt(Mu * G / k));
        }
        return cap;
    }

    /// <summary>Üst sınır tablosu <paramref name="cap"/>'tan, ileri (gaz) ve geri (fren) geçişle kapalı devre hız profili (m/s).</summary>
    public static double[] Solve(DemoTrack t, double[] cap, double[] brakeFactor)
    {
        var n = t.N; var ds = t.Ds;
        var v = (double[])cap.Clone();
        for (var pass = 0; pass < 2; pass++)
        {
            for (var k = 0; k < 2 * n; k++)
            {
                var i = k % n; var j = (i + 1) % n;
                var a = Math.Max(Thrust(v[i]) - Drag(v[i]), 0);
                var v2 = v[i] * v[i] + 2 * a * ds;
                if (v2 < v[j] * v[j]) v[j] = Math.Sqrt(v2);
            }
            for (var k = 2 * n - 1; k >= 0; k--)
            {
                var i = k % n; var j = (i - 1 + n) % n;
                var d = BrakeDecel(v[i]) * brakeFactor[j];
                var v2 = v[i] * v[i] + 2 * d * ds;
                if (v2 < v[j] * v[j]) v[j] = Math.Sqrt(v2);
            }
        }
        return v;
    }

    public static double LapTime(DemoTrack t, double[] v)
    {
        double sum = 0;
        for (var i = 0; i < t.N; i++) sum += t.Ds / Math.Max(v[i], 1);
        return sum;
    }
}
