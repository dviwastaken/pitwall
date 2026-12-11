using System.Windows.Media;
using PitWall.Models;

namespace PitWall.Services.Live;

/// <summary>Ekranda gösterilecek bayrak: kısa etiket + renk.</summary>
public sealed record FlagDisplay(string Label, Color Color)
{
    /// <summary>Açık renkli zeminde koyu yazı gerekir mi.</summary>
    public bool DarkText => (0.299 * Color.R + 0.587 * Color.G + 0.114 * Color.B) > 150;
}

/// <summary>SessionFlags bitlerinden gösterilecek tek bayrağı seçer. Yeşil yalnızca belirdikten sonra 5 sn gösterilir.</summary>
public sealed class FlagDecoder
{
    public const double GreenSeconds = 5;

    private static readonly FlagDisplay RedFlag = new("KIRMIZI", Color.FromRgb(0xD3, 0x2F, 0x2F));
    private static readonly FlagDisplay BlackFlag = new("SİYAH", Color.FromRgb(0x24, 0x24, 0x24));
    private static readonly FlagDisplay RepairFlag = new("TAMİR", Color.FromRgb(0xD9, 0x59, 0x26));
    private static readonly FlagDisplay CheckeredFlag = new("DAMA", Color.FromRgb(0xE8, 0xE8, 0xE8));
    private static readonly FlagDisplay WhiteFlag = new("BEYAZ", Color.FromRgb(0xF5, 0xF5, 0xF0));
    private static readonly FlagDisplay YellowFlag = new("SARI", Color.FromRgb(0xE5, 0xB8, 0x20));
    private static readonly FlagDisplay BlueFlag = new("MAVİ", Color.FromRgb(0x39, 0x87, 0xE5));
    private static readonly FlagDisplay GreenFlag = new("YEŞİL", Color.FromRgb(0x19, 0x9E, 0x70));
    private static readonly FlagDisplay DebrisFlag = new("DEBRİS", Color.FromRgb(0xC9, 0x85, 0x00));

    private const int YellowMask = FlagBits.Yellow | FlagBits.YellowWaving | FlagBits.Caution | FlagBits.CautionWaving;

    private bool _greenWas;
    private double _greenSince = double.NegativeInfinity;

    /// <summary>Her karede çağrılır; <paramref name="nowSeconds"/> monoton bir saniye sayacı olmalı (SessionTime ya da zaman damgası).</summary>
    public FlagDisplay? Update(int flags, double nowSeconds)
    {
        var green = (flags & FlagBits.Green) != 0;
        if (green && !_greenWas) _greenSince = nowSeconds;
        _greenWas = green;
        var fresh = green && nowSeconds - _greenSince >= 0 && nowSeconds - _greenSince < GreenSeconds;
        return Pick(flags, fresh);
    }

    /// <summary>Öncelik: kırmızı > siyah/diskalifiye > tamir > dama > beyaz > sarı > mavi > yeşil (taze) > debris.</summary>
    public static FlagDisplay? Pick(int flags, bool greenFresh)
    {
        if ((flags & FlagBits.Red) != 0) return RedFlag;
        if ((flags & (FlagBits.Black | FlagBits.Disqualify)) != 0) return BlackFlag;
        if ((flags & FlagBits.Repair) != 0) return RepairFlag;
        if ((flags & FlagBits.Checkered) != 0) return CheckeredFlag;
        if ((flags & FlagBits.White) != 0) return WhiteFlag;
        if ((flags & YellowMask) != 0) return YellowFlag;
        if ((flags & FlagBits.Blue) != 0) return BlueFlag;
        if (greenFresh && (flags & FlagBits.Green) != 0) return GreenFlag;
        if ((flags & FlagBits.Debris) != 0) return DebrisFlag;
        return null;
    }
}
