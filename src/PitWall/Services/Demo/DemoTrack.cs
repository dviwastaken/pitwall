namespace PitWall.Services.Demo;

/// <summary>Demo pistindeki bir viraj (indeksler düzgün aralıklı pist tablosuna göre).</summary>
public sealed class DemoCorner
{
    public int Number;
    public int StartIdx, ApexIdx, EndIdx;
    public double Radius;
    public bool Left;
    /// <summary>İdeal profilde fren başlangıcı; fren gerekmiyorsa (hızlı viraj) ApexIdx'e eşit.</summary>
    public int BrakeStartIdx;
    public double BrakeLenM;
}

/// <summary>
/// Düz ve yaylardan üretilen kapalı demo pisti. Orta çizgi 1 m aralıklı tablolardır (X doğu, Y kuzey, Heading CCW radyan, Kappa sol +).
/// Düzlük uzunlukları, başlangıç ve bitiş noktası çakışacak şekilde en küçük değişiklikle ayarlanır.
/// </summary>
public sealed class DemoTrack
{
    public const double BaseLat = 39.9, BaseLon = 32.8;

    // (önceki düzlük m, açı derece [sol +], yarıçap m). Net dönüş +360°.
    private static readonly (double Straight, double Angle, double Radius)[] Layout =
    [
        (277, +31, 75),
        (365, +89, 110),
        (481, +59, 85),
        (337, -31, 60),
        (291, -35, 280),
        (358, +180, 26),
        (132, -42, 240),
        (240, +94, 55),
        (140, -105, 85),
        (225, +51, 70),
        (332, +69, 150),
    ];
    private const double LastStraight = 211;

    public int N { get; private set; }
    public double Ds { get; private set; }
    public double Length { get; private set; }
    public double[] X { get; private set; } = [];
    public double[] Y { get; private set; } = [];
    public double[] Heading { get; private set; } = [];
    /// <summary>Düzgünleştirilmiş işaretli eğrilik (1/m), sol viraj +.</summary>
    public double[] Kappa { get; private set; } = [];
    public List<DemoCorner> Corners { get; } = [];

    public static DemoTrack Build()
    {
        var t = new DemoTrack();
        var straights = new double[Layout.Length];
        for (var i = 0; i < straights.Length; i++) straights[i] = Layout[i].Straight;
        var last = LastStraight;

        var raw = Integrate(straights, last, out var headBefore);
        // Kapanma: tüm düzlüklerin uzunluğunda en küçük normlu düzeltme (Σ Δi·ui = -E).
        var m = straights.Length + 1;
        double suu = 0, svv = 0, suv = 0;
        for (var i = 0; i < m; i++)
        {
            var th = i < straights.Length ? headBefore[i] : 0.0;
            suu += Math.Cos(th) * Math.Cos(th); svv += Math.Sin(th) * Math.Sin(th); suv += Math.Cos(th) * Math.Sin(th);
        }
        var det = suu * svv - suv * suv;
        var lx = (-raw.EndX * svv + raw.EndY * suv) / det;
        var ly = (raw.EndX * suv - raw.EndY * suu) / det;
        for (var i = 0; i < m; i++)
        {
            var th = i < straights.Length ? headBefore[i] : 0.0;
            var d = Math.Cos(th) * lx + Math.Sin(th) * ly;
            if (i < straights.Length) straights[i] += d; else last += d;
        }
        raw = Integrate(straights, last, out _);
        t.Resample(raw);
        return t;
    }

    private sealed class Raw
    {
        public List<double> Dist = [], X = [], Y = [], Th = [], K = [];
        public List<(double From, double To, double R, bool Left)> Arcs = [];
        public double EndX, EndY, Total;
    }

    private static Raw Integrate(double[] straights, double last, out double[] headBefore)
    {
        var r = new Raw();
        headBefore = new double[straights.Length];
        double x = 0, y = 0, th = 0, dist = 0;

        void Add(double k) { r.Dist.Add(dist); r.X.Add(x); r.Y.Add(y); r.Th.Add(th); r.K.Add(k); }
        void Straight(double len)
        {
            var steps = Math.Max(1, (int)Math.Round(len));
            var d = len / steps;
            for (var i = 0; i < steps; i++) { Add(0); x += Math.Cos(th) * d; y += Math.Sin(th) * d; dist += d; }
        }

        for (var i = 0; i < Layout.Length; i++)
        {
            headBefore[i] = th;
            Straight(straights[i]);
            var (_, ang, rad) = Layout[i];
            var a = ang * Math.PI / 180;
            var len = rad * Math.Abs(a);
            var steps = Math.Max(1, (int)Math.Ceiling(len));
            var d = len / steps;
            var dth = a / steps;
            var from = dist;
            for (var s = 0; s < steps; s++)
            {
                Add(Math.Sign(a) / rad);
                x += Math.Cos(th + dth / 2) * d; y += Math.Sin(th + dth / 2) * d;
                th += dth; dist += d;
            }
            r.Arcs.Add((from, dist, rad, a > 0));
        }
        Straight(last);
        r.EndX = x; r.EndY = y; r.Total = dist;
        return r;
    }

    private void Resample(Raw r)
    {
        Length = r.Total;
        N = (int)Math.Round(Length);
        Ds = Length / N;
        X = new double[N]; Y = new double[N]; Heading = new double[N];
        var k = new double[N];
        var j = 0;
        for (var i = 0; i < N; i++)
        {
            var d = i * Ds;
            while (j < r.Dist.Count - 2 && r.Dist[j + 1] <= d) j++;
            var span = r.Dist[j + 1] - r.Dist[j];
            var f = span > 0 ? Math.Clamp((d - r.Dist[j]) / span, 0, 1) : 0;
            X[i] = r.X[j] + (r.X[j + 1] - r.X[j]) * f;
            Y[i] = r.Y[j] + (r.Y[j + 1] - r.Y[j]) * f;
            Heading[i] = r.Th[j] + (r.Th[j + 1] - r.Th[j]) * f;
            k[i] = r.K[j];
        }

        // Eğriliği ±12 m düzgünleştir (direksiyon ve hız geçişleri yumuşasın).
        Kappa = new double[N];
        const int w = 12;
        for (var i = 0; i < N; i++)
        {
            double sum = 0;
            for (var o = -w; o <= w; o++) sum += k[((i + o) % N + N) % N];
            Kappa[i] = sum / (2 * w + 1);
        }

        var no = 1;
        foreach (var (from, to, rad, left) in r.Arcs)
        {
            var s = (int)Math.Round(from / Ds);
            var e = Math.Min(N - 1, (int)Math.Round(to / Ds));
            Corners.Add(new DemoCorner { Number = no++, StartIdx = s, EndIdx = e, ApexIdx = (s + e) / 2, Radius = rad, Left = left });
        }
    }

    /// <summary>Tablodaki (dairesel) mesafe farkı, metre; [-L/2, L/2].</summary>
    public double Wrap(double meters)
    {
        var m = meters % Length;
        if (m > Length / 2) m -= Length; else if (m < -Length / 2) m += Length;
        return m;
    }

    public void ToLatLon(double x, double y, out double lat, out double lon)
    {
        lat = BaseLat + y / 111_320.0;
        lon = BaseLon + x / (111_320.0 * Math.Cos(BaseLat * Math.PI / 180));
    }
}
