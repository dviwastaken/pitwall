using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using PitWall.Models;
using PitWall.Services;
using PitWall.Services.Race;
using SkiaSharp;

namespace PitWall.Views;

public sealed record LapRow(int Lap, string Time, string Delta, string Fuel, string Pos, string Inc,
    bool Valid, bool Pit, bool Yellow, Brush Fore, string[] SecText, Brush[] SecFore)
{
    public Visibility ValidVis => Valid ? Visibility.Visible : Visibility.Collapsed;
    public Visibility InvalidVis => Valid ? Visibility.Collapsed : Visibility.Visible;
    public Visibility PitVis => Pit ? Visibility.Visible : Visibility.Collapsed;
    public Visibility YellowVis => Yellow ? Visibility.Visible : Visibility.Collapsed;
}

public partial class LapsView : UserControl, IPitWallView
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private AppServices? _services;
    private readonly ObservableCollection<LapRow> _rows = [];
    private int _sectorCols;
    private bool _dirty = true;

    public LapsView()
    {
        InitializeComponent();
        Grid.ItemsSource = _rows;
        Chart.XAxes = [new Axis { TextSize = 11, LabelsPaint = new SolidColorPaint(new SKColor(0xC3, 0xC2, 0xB7)), MinStep = 1 }];
        Chart.YAxes = [new Axis { TextSize = 11, LabelsPaint = new SolidColorPaint(new SKColor(0xC3, 0xC2, 0xB7)),
            Labeler = v => v > 0 ? Standings.FormatLap(v) : "", SeparatorsPaint = new SolidColorPaint(new SKColor(0x2C, 0x2C, 0x2A)) }];
        IsVisibleChanged += (_, _) => { if (IsVisible && _dirty) Refresh(); };
    }

    public void Attach(AppServices services)
    {
        _services = services;
        services.Hub.LapCompleted += _ => { _dirty = true; if (IsVisible) Refresh(); };
        services.Hub.SessionChanged += _ => { _dirty = true; if (IsVisible) Refresh(); };
    }

    private void Refresh()
    {
        if (_services == null) return;
        _dirty = false;
        var tracker = _services.Tracker;
        var laps = tracker.Laps;
        var summary = LapStats.Summarize(laps);
        var best = summary.Best;

        TBest.Text = RaceUi.Lap(best);
        TOptimal.Text = RaceUi.Lap(tracker.OptimalLap);
        TAvg.Text = RaceUi.Lap(summary.Average);
        TCons.Text = double.IsNaN(summary.Consistency) ? "—" : "±" + summary.Consistency.ToString("F3", Inv);
        TLast5.Text = RaceUi.Lap(summary.Last5Average);

        var secCount = Math.Max(tracker.BestSectors.Count, laps.Count == 0 ? 0 : laps.Max(l => l.Sectors.Count));
        EnsureSectorColumns(secCount);
        FuelCol.Visibility = laps.Any(l => !double.IsNaN(l.FuelUsedL)) ? Visibility.Visible : Visibility.Collapsed;

        var n = laps.Count;
        for (var i = 0; i < n; i++)
        {
            var row = MakeRow(laps[n - 1 - i], best, tracker.BestSectors, secCount);
            if (i < _rows.Count) _rows[i] = row; else _rows.Add(row);
        }
        while (_rows.Count > n) _rows.RemoveAt(_rows.Count - 1);

        UpdateChart(laps, best);
    }

    private static LapRow MakeRow(LapRecord l, double best, IReadOnlyList<double> bestSectors, int secCount)
    {
        var isBest = l.IsValid && !double.IsNaN(best) && Math.Abs(l.LapTime - best) < 1e-6;
        var fore = RaceUi.Theme(!l.IsValid ? "Brush.Dim" : isBest ? "Brush.Purple" : "Brush.Text");
        var delta = double.IsNaN(best) || isBest ? "" : RaceUi.Signed(l.LapTime - best, "F3");
        var text = new string[secCount];
        var brushes = new Brush[secCount];
        for (var i = 0; i < secCount; i++)
        {
            brushes[i] = fore;
            if (i >= l.Sectors.Count) { text[i] = "—"; continue; }
            var t = l.Sectors[i];
            text[i] = t.ToString("F3", Inv);
            if (!l.IsValid || i >= bestSectors.Count || bestSectors[i] <= 0) continue;
            if (t <= bestSectors[i] + 1e-4) brushes[i] = RaceUi.Theme("Brush.Purple");
            else if (t <= bestSectors[i] + 0.1) brushes[i] = RaceUi.Theme("Brush.Green");
        }
        return new LapRow(l.LapNumber, RaceUi.Lap(l.LapTime), delta,
            double.IsNaN(l.FuelUsedL) ? "" : l.FuelUsedL.ToString("F2", Inv),
            l.Position > 0 ? l.Position.ToString() : "", l.Incidents > 0 ? l.Incidents.ToString() : "",
            l.IsValid, l.HasPit, l.UnderYellow, fore, text, brushes);
    }

    private void EnsureSectorColumns(int count)
    {
        if (count == _sectorCols) return;
        // Sektör sütunları "Δ en iyi"den sonra (indeks 3) eklenir.
        for (var i = 0; i < _sectorCols; i++) Grid.Columns.RemoveAt(3);
        for (var i = 0; i < count; i++)
        {
            var style = new Style(typeof(TextBlock), (Style)FindResource("Mono"));
            style.Setters.Add(new Setter(TextBlock.ForegroundProperty, new Binding($"SecFore[{i}]")));
            Grid.Columns.Insert(3 + i, new DataGridTextColumn
            {
                Header = "S" + (i + 1),
                Binding = new Binding($"SecText[{i}]"),
                Width = new DataGridLength(78),
                ElementStyle = style,
            });
        }
        _sectorCols = count;
    }

    private void UpdateChart(IReadOnlyList<LapRecord> laps, double best)
    {
        var valid = new double?[laps.Count];
        var invalid = new double?[laps.Count];
        var labels = new string[laps.Count];
        for (var i = 0; i < laps.Count; i++)
        {
            var l = laps[i];
            labels[i] = l.LapNumber.ToString();
            if (l.LapTime <= 0) continue;
            if (l.IsValid) valid[i] = l.LapTime; else invalid[i] = l.LapTime;
        }

        Chart.Series =
        [
            new ColumnSeries<double?> { Values = valid, Fill = new SolidColorPaint(new SKColor(0x39, 0x87, 0xE5)), MaxBarWidth = 22, IsHoverable = false },
            new ColumnSeries<double?> { Values = invalid, Fill = new SolidColorPaint(new SKColor(0xE6, 0x67, 0x67)), MaxBarWidth = 22, IsHoverable = false },
        ];
        Chart.XAxes.First().Labels = labels;
        var y = Chart.YAxes.First();
        if (!double.IsNaN(best)) { y.MinLimit = best * 0.985; y.MaxLimit = best * 1.10; }
        else { y.MinLimit = null; y.MaxLimit = null; }
    }
}
