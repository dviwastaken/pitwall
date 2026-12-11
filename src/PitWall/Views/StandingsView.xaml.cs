using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PitWall.Services;
using PitWall.Services.Race;

namespace PitWall.Views;

/// <summary>Sıralama satırı: FullRow + önbellekli fırçalar. Kayıt eşitliği değişmeyen satırı atlatır.</summary>
public sealed record StandRow(FullRow R, Brush Stripe, Brush LicBack, Brush LicFore, Brush BestFore, FontWeight BestWeight,
    Brush DeltaFore, Brush Fore, Brush Back, FontWeight Weight, Brush StatusBack)
{
    public Visibility LicVis => R.License.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility StatusVis => R.Status.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
}

public partial class StandingsView : UserControl, IPitWallView
{
    private AppServices? _services;
    private readonly ObservableCollection<StandRow> _rows = [];

    public StandingsView()
    {
        InitializeComponent();
        Grid.ItemsSource = _rows;
        IsVisibleChanged += (_, _) => { if (IsVisible) Refresh(); };
    }

    public void Attach(AppServices services)
    {
        _services = services;
        services.Hub.SlowFrame += _ => { if (IsVisible) Refresh(); };
        services.Hub.SessionChanged += _ => _rows.Clear();
    }

    private void Refresh()
    {
        if (_services == null) return;
        var hub = _services.Hub;
        var table = StandingsTable.Build(hub.Cars, hub.Session, _services.Tracker.Cars, hub.Session?.IsRace == true);

        ClassPosCol.Visibility = table.Any(r => r.ClassStart) ? Visibility.Visible : Visibility.Collapsed;

        for (var i = 0; i < table.Count; i++)
        {
            var row = Make(table[i]);
            if (i < _rows.Count) { if (!_rows[i].Equals(row)) _rows[i] = row; }
            else _rows.Add(row);
        }
        while (_rows.Count > table.Count) _rows.RemoveAt(_rows.Count - 1);
    }

    private static StandRow Make(FullRow r)
    {
        var text = RaceUi.Theme("Brush.Text");
        var fore = r.OnPitRoad ? RaceUi.Theme("Brush.Amber") : text;
        var back = r.IsPlayer ? RaceUi.Theme("Brush.Player") : Brushes.Transparent;
        var bestFore = r.BestKind == 2 ? RaceUi.Theme("Brush.Purple") : r.BestKind == 1 ? RaceUi.Theme("Brush.Green") : fore;
        var deltaFore = RaceUi.Theme(r.PosDelta > 0 ? "Brush.Green" : r.PosDelta < 0 ? "Brush.Red" : "Brush.Muted");
        var statusBack = RaceUi.Theme(r.Status == "PIT" ? "Brush.Orange" : "Brush.Red");
        return new StandRow(r, RaceUi.Rgb(r.ClassColor), RaceUi.License(r.LicenseColor, r.License), RaceUi.OnLicense(r.License),
            bestFore, r.BestKind > 0 ? FontWeights.Bold : FontWeights.Normal, deltaFore, fore, back,
            r.IsPlayer ? FontWeights.Bold : FontWeights.Normal, statusBack);
    }
}
