using System.Windows;
using System.Windows.Media;

namespace PitWall.Services.Race;

/// <summary>Görünümler arası küçük UI yardımcıları: önbellekli donmuş fırçalar.</summary>
public static class RaceUi
{
    private static readonly Dictionary<int, Brush> Cache = [];

    /// <summary>0xRRGGBB → donmuş fırça (önbellekli, aynı renk aynı nesne).</summary>
    public static Brush Rgb(int rgb)
    {
        rgb &= 0xFFFFFF;
        if (Cache.TryGetValue(rgb, out var b)) return b;
        b = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        b.Freeze();
        return Cache[rgb] = b;
    }

    /// <summary>Tema fırçası (Brush.Green...). Bulunamazsa beyaz.</summary>
    public static Brush Theme(string key) =>
        Application.Current?.TryFindResource(key) as Brush ?? Brushes.White;

    /// <summary>Lisans sınıfı rengi (iRacing LicenseColor yoksa harfe göre).</summary>
    public static Brush License(int licenseColor, string license)
    {
        if (licenseColor > 0) return Rgb(licenseColor);
        return (license.Length > 0 ? char.ToUpperInvariant(license[0]) : '?') switch
        {
            'A' => Rgb(0x0153DB), 'B' => Rgb(0x00C702), 'C' => Rgb(0xFEEC04), 'D' => Rgb(0xFC8A27), 'R' => Rgb(0xFC0706),
            _ => Rgb(0x6B6B66),
        };
    }

    /// <summary>Okunur metin rengi: açık lisans renklerinde koyu yazı.</summary>
    public static Brush OnLicense(string license) =>
        license.Length > 0 && char.ToUpperInvariant(license[0]) is 'C' ? Brushes.Black : Brushes.White;

    public static string Lap(double seconds) =>
        seconds > 0 && !double.IsNaN(seconds) ? Standings.FormatLap(seconds) : "—";

    /// <summary>İşaretli saniye: +1.2 / −0.8; geçersizse "—".</summary>
    public static string Signed(double seconds, string format = "F1") =>
        double.IsNaN(seconds) || double.IsInfinity(seconds) ? "—"
        : (seconds >= 0 ? "+" : "−") + Math.Abs(seconds).ToString(format, System.Globalization.CultureInfo.InvariantCulture);
}
