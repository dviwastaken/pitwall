using PitWall.Models;

namespace PitWall.Services;

/// <summary>Görünümlere verilen ortak servisler ve paylaşılan UI durumu. Tüm üyeler UI thread'inde kullanılır.</summary>
public sealed class AppServices
{
    public required LiveHub Hub { get; init; }
    public required LapDatabaseService Database { get; init; }
    public required SessionTracker Tracker { get; init; }
    public required AppSettings Settings { get; init; }
    public bool IsDemo { get; set; }

    /// <summary>Aynı pist+araçtaki en iyi kayıtlı turun örnekleri (yoksa boş).</summary>
    public IReadOnlyList<LapSamplePoint> ReferenceSamples { get; private set; } = [];

    /// <summary>Referans turdan çıkarılan virajlar.</summary>
    public IReadOnlyList<Corner> Corners { get; private set; } = [];

    public event Action? ReferenceChanged;

    public void SetReference(IReadOnlyList<LapSamplePoint>? samples)
    {
        ReferenceSamples = samples ?? [];
        Corners = CornerAnalysis.Detect(ReferenceSamples);
        ReferenceChanged?.Invoke();
    }

    private int? _selectedSessionId;

    /// <summary>Gelişim ve AI Koç sekmelerinde seçili oturum (Sessions.Id).</summary>
    public int? SelectedSessionId
    {
        get => _selectedSessionId;
        set
        {
            if (_selectedSessionId == value) return;
            _selectedSessionId = value;
            SelectedSessionChanged?.Invoke();
        }
    }

    public event Action? SelectedSessionChanged;

    /// <summary>Veritabanına yeni tur/oturum yazıldı.</summary>
    public event Action? HistoryChanged;

    public void NotifyHistoryChanged() => HistoryChanged?.Invoke();
}
