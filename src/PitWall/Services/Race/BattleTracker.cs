namespace PitWall.Services.Race;

/// <summary>Önümüzdeki ya da arkamızdaki aracın aralık geçmişi. Oyuncunun her turunda bir örnek alınır; komşu değişince sıfırlanır.</summary>
public sealed class BattleSide
{
    private const int MaxSamples = 8;
    private readonly List<(int lap, double gap)> _samples = [];

    public int CarIdx { get; private set; } = -1;
    /// <summary>Güncel mutlak aralık (s); yoksa NaN.</summary>
    public double Gap { get; private set; } = double.NaN;
    public int SampleCount => _samples.Count;

    /// <summary>Tur başına aralık değişimi (s/tur, − = yaklaşıyor). 2'den az örnekte NaN.</summary>
    public double TrendPerLap
    {
        get
        {
            var n = _samples.Count;
            if (n < 2) return double.NaN;
            double sx = 0, sy = 0, sxx = 0, sxy = 0;
            foreach (var (lap, gap) in _samples) { sx += lap; sy += gap; sxx += (double)lap * lap; sxy += lap * gap; }
            var den = n * sxx - sx * sx;
            return Math.Abs(den) < 1e-9 ? double.NaN : (n * sxy - sx * sy) / den;
        }
    }

    /// <summary>Yaklaşıyorsa gap / hız kaç turda kapanır; yaklaşmıyorsa NaN.</summary>
    public double LapsToClose
    {
        get
        {
            var t = TrendPerLap;
            return double.IsNaN(t) || t > -0.02 || double.IsNaN(Gap) ? double.NaN : Gap / -t;
        }
    }

    public void Update(int carIdx, int playerLap, double absGapSeconds)
    {
        if (carIdx != CarIdx) { _samples.Clear(); CarIdx = carIdx; }
        Gap = absGapSeconds;
        if (carIdx < 0 || double.IsNaN(absGapSeconds)) return;
        if (_samples.Count > 0 && _samples[^1].lap == playerLap) return;
        _samples.Add((playerLap, absGapSeconds));
        if (_samples.Count > MaxSamples) _samples.RemoveAt(0);
    }

    public void Clear()
    {
        _samples.Clear();
        CarIdx = -1;
        Gap = double.NaN;
    }
}

public sealed class BattleTracker
{
    public BattleSide Ahead { get; } = new();
    public BattleSide Behind { get; } = new();

    public void Reset() { Ahead.Clear(); Behind.Clear(); }
}
