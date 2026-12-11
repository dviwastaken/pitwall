namespace PitWall.Services.Demo;

/// <summary>Oyuncunun bir turluk hız profili ve sonraki apex hızı tablosu.</summary>
public sealed class DemoLapProfile
{
    public double[] V = [];
    /// <summary>Fren bölgesindeki her nokta için önümüzdeki virajın apex hızı; diğer yerlerde büyük değer.</summary>
    public double[] ApexAhead = [];
    public double[] BrakeBias = [];
}

/// <summary>Sürücü değişkenliği: viraj başına fren noktası, kronik erken fren, erken gaz kesme, tur temposu.</summary>
public sealed class DemoDriver
{
    private readonly DemoTrack _t;
    private readonly double[] _cap;
    private readonly double[] _ones;
    public double[] BaseV { get; }
    public double IdealLapTime { get; }
    /// <summary>Kronik olarak 15 m erken fren yapılan viraj (koç bunu bulmalı), 0 tabanlı.</summary>
    public int ChronicCorner { get; }

    public DemoDriver(DemoTrack t)
    {
        _t = t;
        _cap = DemoDynamics.GripCap(t);
        _ones = new double[t.N];
        Array.Fill(_ones, 1.0);
        BaseV = DemoDynamics.Solve(t, _cap, _ones);
        IdealLapTime = DemoDynamics.LapTime(t, BaseV);

        foreach (var c in t.Corners)
        {
            var i = c.StartIdx;
            while (i > 0 && BaseV[i - 1] > BaseV[i] + 1e-6) i--;
            c.BrakeStartIdx = i;
            c.BrakeLenM = (c.StartIdx - i) * t.Ds;
            if (c.BrakeLenM < 25) { c.BrakeStartIdx = c.ApexIdx; c.BrakeLenM = 0; }
        }
        // En uzun düzlükten sonra gelen, fren gerektiren orta hızlı viraj.
        ChronicCorner = 3;
    }

    public DemoLapProfile BuildLap(Random rng, int lapNo, double paceScale)
    {
        var t = _t; var n = t.N; var ds = t.Ds;
        var cap = (double[])_cap.Clone();
        var bf = (double[])_ones.Clone();

        for (var ci = 0; ci < t.Corners.Count; ci++)
        {
            var c = t.Corners[ci];
            var grip = 1 + Gauss(rng) * 0.008;
            var d = (rng.NextDouble() * 2 - 1) * 12;
            if (ci == ChronicCorner) { grip *= 0.955; d += 15; }
            for (var i = c.StartIdx; i <= c.EndIdx; i++) cap[i] *= grip;
            if (c.BrakeLenM > 0)
            {
                var f = Math.Clamp(c.BrakeLenM / (c.BrakeLenM + d), 0.7, 1.4);
                for (var i = c.BrakeStartIdx - (int)(40 / ds); i <= c.ApexIdx; i++) bf[(i + n) % n] = f;
            }
        }

        // Ara sıra erken gaz kesme / kayma: bir düzlüğün sonunda ~60 m hafif yavaşlama, fren yok.
        if (rng.NextDouble() < 0.3)
        {
            var braking = t.Corners.Where(c => c.BrakeLenM > 0).ToList();
            var c = braking[rng.Next(braking.Count)];
            var a = c.BrakeStartIdx - (int)((120 + rng.Next(60)) / ds);
            for (var i = a; i < a + (int)(60 / ds); i++) cap[(i + n) % n] *= 0.96;
            for (var i = a - (int)(90 / ds); i < a + (int)(60 / ds); i++) bf[(i + n) % n] = 0.18;
        }

        var v = DemoDynamics.Solve(t, cap, bf);
        // Tur temposu: zaman ölçeklemesi (üstüne lastik aşınması).
        var k = paceScale * (1 + Gauss(rng) * 0.0035) / (1 + 0.03 * lapNo / 105.0);
        for (var i = 0; i < n; i++) v[i] *= k;

        var apex = new double[n];
        Array.Fill(apex, 1e3);
        foreach (var c in t.Corners)
        {
            if (c.BrakeLenM <= 0) continue;
            var va = v[c.ApexIdx];
            var from = c.BrakeStartIdx - (int)(80 / ds);
            for (var i = from; i <= c.ApexIdx; i++) apex[(i + n) % n] = va;
        }
        return new DemoLapProfile { V = v, ApexAhead = apex };
    }

    public static double Gauss(Random rng)
    {
        var u1 = 1.0 - rng.NextDouble(); var u2 = rng.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }
}

/// <summary>Pit yolu durum makinesi: yaklaşma (hız sınırlama + duruş), servis, çıkış.</summary>
public struct DemoPit
{
    public int Phase;          // 0 yok, 1 yaklaşıyor, 2 serviste, 3 çıkış
    public double Timer;
    public double ExitDist;
    public bool Done;
    public bool OnRoad;
    public bool InStall => Phase == 2;

    public const double EntryPct = 0.96, StallPct = 0.985, ExitPct = 0.04, SpeedMs = 60 / 3.6;

    /// <summary>İstenen hızı (<paramref name="v"/>) pit kuralına göre sınırlar. <paramref name="sLap"/> turdaki mesafe (m).</summary>
    public double Apply(bool wantsPit, double dist, double sLap, double len, int lapIdx, double v, double dt, double serviceS)
    {
        var entry = EntryPct * len; var stall = StallPct * len;
        if (Phase == 0 && !Done && wantsPit && sLap >= 0.88 * len && sLap < stall) { Phase = 1; Done = true; }

        switch (Phase)
        {
            case 1:
            {
                var cap = sLap < entry ? Math.Sqrt(SpeedMs * SpeedMs + 2 * 10 * (entry - sLap)) : SpeedMs;
                v = Math.Min(v, cap);
                var d = stall - sLap;
                if (d <= 0.004) { Phase = 2; Timer = 0; ExitDist = (lapIdx + 1) * len + ExitPct * len; v = 0; }
                else v = Math.Min(v, Math.Sqrt(6 * d) + 0.2);
                break;
            }
            case 2:
                v = 0; Timer += dt;
                if (Timer >= serviceS) Phase = 3;
                break;
            case 3:
                v = Math.Min(v, SpeedMs);
                if (dist >= ExitDist) Phase = 0;
                break;
        }
        OnRoad = Phase == 2 || Phase == 3 || (Phase == 1 && sLap >= entry);
        return v;
    }

    public void Reset() { this = default; }
}
