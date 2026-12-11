using System.Globalization;
using System.Windows.Media;
using PitWall.Models;

namespace PitWall.Services.Live;

public readonly record struct EngineWarningState(bool Water, bool FuelPressure, bool OilPressure, bool Stalled, bool OilTemp)
{
    public bool Any => Water || FuelPressure || OilPressure || Stalled || OilTemp;
}

public static class EngineWarningDecoder
{
    public static EngineWarningState Decode(int bits) => new(
        (bits & 0x01) != 0, (bits & 0x02) != 0, (bits & 0x04) != 0, (bits & 0x08) != 0, (bits & 0x40) != 0);
}

public static class WetnessText
{
    /// <summary>irsdk_TrackWetness → kısa etiket.</summary>
    public static string Of(int wetness) => wetness switch
    {
        1 or 2 => "KURU",
        3 or 4 => "NEMLİ",
        5 => "ISLAK",
        6 => "ÇOK ISLAK",
        7 => "SU",
        _ => "—",
    };
}

public static class TireColor
{
    private static readonly Color Blue = Color.FromRgb(0x39, 0x87, 0xE5);
    private static readonly Color Green = Color.FromRgb(0x19, 0x9E, 0x70);
    private static readonly Color Red = Color.FromRgb(0xE6, 0x67, 0x67);
    private static readonly Color Amber = Color.FromRgb(0xE5, 0xA9, 0x39);
    public static readonly Color NoData = Color.FromRgb(0x2C, 0x2C, 0x2A);

    /// <summary>Soğuk (&lt;60) mavi, 75–95 yeşil, &gt;105 kırmızı; arası geçiş. 0/NaN = veri yok.</summary>
    public static Color Temp(double c)
    {
        if (double.IsNaN(c) || c <= 0) return NoData;
        if (c <= 60) return Blue;
        if (c < 75) return Lerp(Blue, Green, (c - 60) / 15);
        if (c <= 95) return Green;
        if (c < 105) return Lerp(Green, Red, (c - 95) / 10);
        return Red;
    }

    /// <summary>Aşınma 0..1 (1 = yeni): yeşil → amber → kırmızı.</summary>
    public static Color Wear(double w) => w switch
    {
        <= 0 or double.NaN => NoData,
        > 0.6 => Green,
        > 0.3 => Amber,
        _ => Red,
    };

    public static Color Lerp(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
    }
}

public readonly record struct RadarBlip(int CarIdx, double Meters)
{
    /// <summary>Çok yakın = çakışma bölgesi.</summary>
    public bool Overlap => Math.Abs(Meters) < 5;
}

public static class RadarLogic
{
    public const double RangeM = 40;

    /// <summary>Menzil içindeki araçlar; Meters &gt; 0 = önde. Pit yolundaki/pistte olmayan ve oyuncu hariç.</summary>
    public static void Blips(IReadOnlyList<CarState> cars, double playerPct, double trackLengthM, List<RadarBlip> into, double rangeM = RangeM)
    {
        into.Clear();
        if (trackLengthM <= 0 || double.IsNaN(playerPct)) return;
        foreach (var c in cars)
        {
            if (c.IsPlayer || c.OnPitRoad || !c.OnTrack) continue;
            var m = Standings.RelativePct(playerPct, c.LapDistPct) * trackLengthM;
            if (Math.Abs(m) <= rangeM) into.Add(new RadarBlip(c.CarIdx, m));
        }
    }

    /// <summary>CarLeftRight: 2/4/5 solda, 3/4/6 sağda araç var.</summary>
    public static (bool Left, bool Right) Sides(int carLeftRight) =>
        (carLeftRight is 2 or 4 or 5, carLeftRight is 3 or 4 or 6);
}

public enum SectorState { Pending, Purple, Green, Amber }

public static class SectorLogic
{
    public const double GreenTolerance = 0.15;

    /// <summary>≤ en iyi → mor, +0.15 s içinde → yeşil, yavaş → amber. Veri yoksa Pending.</summary>
    public static SectorState Classify(double time, double best)
    {
        if (double.IsNaN(time) || time <= 0) return SectorState.Pending;
        if (double.IsNaN(best) || best <= 0) return SectorState.Purple;
        if (time <= best + 1e-6) return SectorState.Purple;
        return time <= best + GreenTolerance ? SectorState.Green : SectorState.Amber;
    }

    public static SectorState[] States(int count, IReadOnlyList<double> completed, IReadOnlyList<double> best)
    {
        var r = new SectorState[Math.Max(0, count)];
        for (var i = 0; i < r.Length; i++)
            r[i] = i < completed.Count ? Classify(completed[i], i < best.Count ? best[i] : double.NaN) : SectorState.Pending;
        return r;
    }
}

public static class DashboardFormat
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string SessionType(string? type)
    {
        if (string.IsNullOrEmpty(type)) return "—";
        if (type.Contains("Race", StringComparison.OrdinalIgnoreCase)) return "YARIŞ";
        if (type.Contains("Qual", StringComparison.OrdinalIgnoreCase)) return "SIRALAMA";
        if (type.Contains("Warm", StringComparison.OrdinalIgnoreCase)) return "ISINMA";
        return "ANTRENMAN";
    }

    public static string SessionState(int state) => state switch
    {
        1 => "HAZIR",
        2 => "ISINMA",
        3 => "TÖREN",
        4 => "YARIŞ",
        5 => "DAMA",
        6 => "SOĞUMA",
        _ => "—",
    };

    /// <summary>Kalan süre h:mm:ss / m:ss; sınırsızsa null.</summary>
    public static string? Remaining(double seconds)
    {
        if (double.IsNaN(seconds) || seconds < 0 || seconds > 1e6) return null;
        var t = TimeSpan.FromSeconds(seconds);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    /// <summary>Kalan tur; sınırsızsa (≥ 32767) null.</summary>
    public static string? LapsRemaining(int laps) => laps is < 0 or >= 32767 ? null : laps.ToString(Inv);

    /// <summary>0 = yeşil (&lt;%50), 1 = amber (&lt;%80), 2 = kırmızı; limit yoksa -1.</summary>
    public static int IncidentLevel(int count, int limit)
    {
        if (limit <= 0) return -1;
        var f = count / (double)limit;
        return f < 0.5 ? 0 : f < 0.8 ? 1 : 2;
    }

    public static string Incidents(int count, int limit) => limit > 0 ? $"{count}x / {limit}" : $"{count}x";

    public static string Delta(double d) =>
        double.IsNaN(d) ? "—" : (d >= 0 ? "+" : "−") + Math.Abs(d).ToString("0.000", Inv);

    public static string Lap(double seconds)
    {
        if (double.IsNaN(seconds) || seconds <= 0) return "—";
        var m = (int)(seconds / 60);
        return $"{m}:{(seconds - m * 60).ToString("00.000", Inv)}";
    }
}
