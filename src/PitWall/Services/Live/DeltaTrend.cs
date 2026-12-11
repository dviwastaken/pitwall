namespace PitWall.Services.Live;

/// <summary>Delta'nın son ~1 sn'deki değişim hızı (s/s). Negatif = zaman kazanıyor. Halka tampon, tahsisat yok.</summary>
public sealed class DeltaTrend
{
    private const int Capacity = 64;
    private readonly double[] _t = new double[Capacity];
    private readonly double[] _d = new double[Capacity];
    private int _head, _count;

    public double WindowSeconds { get; init; } = 1.0;

    public void Reset() { _head = 0; _count = 0; }

    public void Add(double timeSeconds, double delta)
    {
        if (double.IsNaN(delta)) { Reset(); return; }
        // Zaman geriye gittiyse (yeni tur/oturum) tamponu sıfırla.
        if (_count > 0 && timeSeconds < _t[(_head - 1 + Capacity) % Capacity]) Reset();
        _t[_head] = timeSeconds;
        _d[_head] = delta;
        _head = (_head + 1) % Capacity;
        if (_count < Capacity) _count++;
    }

    /// <summary>Pencere içindeki en eski örnek ile en yeni arasındaki eğim; yeterli veri yoksa 0.</summary>
    public double Rate()
    {
        if (_count < 2) return 0;
        var newest = (_head - 1 + Capacity) % Capacity;
        var tn = _t[newest];
        var oldest = newest;
        for (var i = 1; i < _count; i++)
        {
            var idx = (newest - i + Capacity) % Capacity;
            if (tn - _t[idx] > WindowSeconds) break;
            oldest = idx;
        }
        var dt = tn - _t[oldest];
        return dt < 0.2 ? 0 : (_d[newest] - _d[oldest]) / dt;
    }
}
