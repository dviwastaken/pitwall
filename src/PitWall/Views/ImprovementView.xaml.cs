using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using PitWall.Models;
using PitWall.Services;
using PitWall.Services.Coaching;

namespace PitWall.Views;

public partial class ImprovementView : UserControl, IPitWallView
{
    private static readonly System.Globalization.CultureInfo Tr = new("tr-TR");

    public sealed record GaugeVm(string Name, int Score, Brush Brush);
    public sealed record KpiVm(string Label, string Value, Brush Brush);
    public sealed record AreaVm(string Icon, Brush Stripe, string Title, string Evidence, string Drill, string GainText, Visibility GainVisibility);
    public sealed record CornerVm(string Label, string Loss, string Dev, string Issue);

    private AppServices? _services;
    private CancellationTokenSource? _cts;
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromSeconds(2) };
    private bool _syncing;
    private CoachReport? _report;
    private List<TrendPoint> _trend = [];

    public ImprovementView()
    {
        InitializeComponent();
        _debounce.Tick += (_, _) => { _debounce.Stop(); Refresh(); };
    }

    public void Attach(AppServices services)
    {
        _services = services;
        services.HistoryChanged += () => Dispatcher.BeginInvoke(OnHistoryChanged);
        services.SelectedSessionChanged += () => Dispatcher.BeginInvoke(SyncSelection);
        services.Hub.LapCompleted += _ => Dispatcher.BeginInvoke(() =>
        {
            if (IsLiveSelected()) { _debounce.Stop(); _debounce.Start(); }
        });
        IsVisibleChanged += (_, e) => { if (e.NewValue is true) OnHistoryChanged(); };
        LoadSessions();
        Refresh();
    }

    private bool IsLiveSelected() =>
        _services != null && _services.SelectedSessionId is int id && id > 0 && _services.Tracker.DbSessionId == id;

    private void OnHistoryChanged()
    {
        LoadSessions();
        Refresh();
    }

    private void LoadSessions()
    {
        if (_services == null) return;
        _syncing = true;
        try
        {
            var sessions = _services.Database.GetSessions().OrderByDescending(s => s.StartedAtUtc).ToList();
            SessionBox.ItemsSource = sessions;
            var sel = sessions.FirstOrDefault(s => s.SessionId == _services.SelectedSessionId) ?? sessions.FirstOrDefault();
            SessionBox.SelectedItem = sel;
            if (sel != null && _services.SelectedSessionId != sel.SessionId) _services.SelectedSessionId = sel.SessionId;
        }
        finally { _syncing = false; }
    }

    private void SyncSelection()
    {
        if (_services == null || _syncing) return;
        if (SessionBox.SelectedItem is SessionListItem cur && cur.SessionId == _services.SelectedSessionId) return;
        _syncing = true;
        try { SessionBox.SelectedItem = (SessionBox.ItemsSource as IEnumerable<SessionListItem>)?.FirstOrDefault(s => s.SessionId == _services.SelectedSessionId); }
        finally { _syncing = false; }
        Refresh();
    }

    private void OnSessionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || _services == null || SessionBox.SelectedItem is not SessionListItem s) return;
        _services.SelectedSessionId = s.SessionId;
        Refresh();
    }

    private void OnRefresh(object sender, RoutedEventArgs e) => Refresh();

    private void Refresh()
    {
        if (_services == null) return;
        LiveBadge.Visibility = IsLiveSelected() ? Visibility.Visible : Visibility.Collapsed;
        if (SessionBox.SelectedItem is not SessionListItem session) { Show(null, []); return; }

        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        var db = _services.Database;
        Task.Run(() =>
        {
            var report = SessionAnalyzer.Analyze(db, session.SessionId);
            var trend = SessionAnalyzer.Trend(db, session.TrackName, session.CarName);
            return (report, trend);
        }).ContinueWith(t =>
        {
            if (cts.IsCancellationRequested || t.IsFaulted) return;
            Dispatcher.BeginInvoke(() => { if (!cts.IsCancellationRequested) Show(t.Result.report, t.Result.trend); });
        });
    }

    private Brush Res(string key) => (Brush)FindResource(key);

    private void Show(CoachReport? r, List<TrendPoint> trend)
    {
        _report = r; _trend = trend;
        if (r == null || r.LapCount < 3)
        {
            MainGrid.Visibility = Visibility.Collapsed;
            EmptyText.Visibility = Visibility.Visible;
            EmptyText.Text = r == null || r.IsEmpty ? "Tur yok" : "Analiz için en az 3 tur";
            SummaryText.Text = r?.Summary ?? "";
            return;
        }
        MainGrid.Visibility = Visibility.Visible;
        EmptyText.Visibility = Visibility.Collapsed;
        SummaryText.Text = r.Summary;

        Gauges.ItemsSource = r.Scores.Select(s => new GaugeVm(s.Name, s.Score, s.Score >= 70 ? Res("Brush.Green") : s.Score >= 45 ? Res("Brush.Amber") : Res("Brush.Red"))).ToList();

        var kpis = new List<KpiVm>
        {
            new("En iyi", Lap(r.BestLap), Res("Brush.Text")),
            new("Optimal", Lap(r.OptimalLap), Res("Brush.Green")),
            new("Ortalama", Lap(r.AverageLap), Res("Brush.Text")),
            new("Tutarlılık", r.ValidLapCount >= 2 ? "%" + r.ConsistencyPct.ToString("0.0", Tr) : "—", Res("Brush.Text")),
            new("Olay", $"{r.Incidents}x", r.Incidents > 0 ? Res("Brush.Amber") : Res("Brush.Text")),
        };
        if (r.StartPosition > 0 && r.FinishPosition > 0)
        {
            var d = r.StartPosition - r.FinishPosition;
            kpis.Add(new KpiVm("Poz", $"P{r.StartPosition}→P{r.FinishPosition} " + (d > 0 ? "▲" : d < 0 ? "▼" : "="),
                d > 0 ? Res("Brush.Green") : d < 0 ? Res("Brush.Red") : Res("Brush.Text")));
        }
        Kpis.ItemsSource = kpis;

        AreaList.ItemsSource = r.Areas.Select(a => new AreaVm(
            Icon(a.Category), a.Severity >= 3 ? Res("Brush.Red") : a.Severity == 2 ? Res("Brush.Amber") : Res("Brush.Blue"),
            a.Title, a.Evidence, a.Drill,
            "−" + a.EstimatedGainS.ToString("0.00", Tr) + " s",
            a.EstimatedGainS >= 0.005 ? Visibility.Visible : Visibility.Collapsed)).ToList();

        CornerGrid.ItemsSource = r.Corners.OrderByDescending(c => c.AvgLossS).Select(c =>
            new CornerVm(c.Label, c.AvgLossS.ToString("0.00", Tr) + " s", c.StdDevS.ToString("0.00", Tr), c.AvgLossS >= 0.05 ? c.MainIssue : "—")).ToList();

        DrawCharts();
    }

    private static string Lap(double s)
    {
        if (s <= 0) return "—";
        var m = (int)(s / 60);
        return m + ":" + (s - m * 60).ToString("00.000", Tr);
    }

    private static string Icon(ImprovementCategory c) => c switch
    {
        ImprovementCategory.Braking => "\uE71A",
        ImprovementCategory.CornerSpeed => "\uEC4A",
        ImprovementCategory.Throttle => "\uE945",
        ImprovementCategory.Coasting => "\uE916",
        ImprovementCategory.Consistency => "\uE9D9",
        ImprovementCategory.Shifting => "\uE713",
        ImprovementCategory.Steering => "\uE72C",
        ImprovementCategory.Safety => "\uE7BA",
        ImprovementCategory.Racecraft => "\uE7C1",
        ImprovementCategory.Strategy => "\uE81C",
        ImprovementCategory.Tires => "\uE895",
        _ => "\uE946",
    };

    private void OnChartSizeChanged(object sender, SizeChangedEventArgs e) => DrawCharts();

    private void DrawCharts()
    {
        LapChart.Children.Clear();
        TrendChart.Children.Clear();
        if (_report == null) return;
        DrawLapChart();
        DrawTrend();
    }

    private void DrawLapChart()
    {
        var r = _report!;
        double w = LapChart.ActualWidth, h = LapChart.ActualHeight;
        if (w < 20 || h < 20 || r.LapTimes.Count == 0) return;

        // Geçerli tur penceresi: en iyi ... en iyi + %7; geçersizler üst kenara sıkıştırılır.
        var lo = r.BestLap > 0 ? r.BestLap : r.LapTimes.Min();
        var hi = Math.Max(lo * 1.07, r.LapTimes.Where(t => t <= lo * 1.07).DefaultIfEmpty(lo).Max());
        var span = Math.Max(0.001, hi - lo);
        lo -= span * 0.1; hi += span * 0.1; span = hi - lo;
        double X(int i) => 8 + (w - 16) * (r.LapTimes.Count == 1 ? 0.5 : i / (double)(r.LapTimes.Count - 1));
        double Y(double t) => 6 + (h - 12) * (1 - Math.Clamp((t - lo) / span, 0, 1));

        if (r.BestLap > 0)
        {
            var y = Y(r.BestLap);
            LapChart.Children.Add(new Line { X1 = 0, X2 = w, Y1 = y, Y2 = y, Stroke = Res("Brush.Green"), StrokeThickness = 1, StrokeDashArray = [3, 3], Opacity = 0.7 });
        }

        var poly = new Polyline { Stroke = Res("Brush.Blue"), StrokeThickness = 1.5, Opacity = 0.6 };
        for (var i = 0; i < r.LapTimes.Count; i++)
        {
            var t = r.LapTimes[i];
            var ok = r.BestLap > 0 && t <= r.BestLap * 1.07;
            if (ok) poly.Points.Add(new Point(X(i), Y(t)));
            var dot = new Ellipse { Width = 7, Height = 7, Fill = ok ? Res("Brush.Blue") : Res("Brush.Red"), ToolTip = Lap(t) };
            Canvas.SetLeft(dot, X(i) - 3.5); Canvas.SetTop(dot, Y(t) - 3.5);
            LapChart.Children.Add(dot);
        }
        LapChart.Children.Insert(r.BestLap > 0 ? 1 : 0, poly);
    }

    private void DrawTrend()
    {
        double w = TrendChart.ActualWidth, h = TrendChart.ActualHeight;
        if (w < 20 || h < 20) return;
        if (_trend.Count < 2)
        {
            TrendChart.Children.Add(new TextBlock { Text = "—", Foreground = Res("Brush.Dim"), Margin = new Thickness(4) });
            return;
        }
        var all = _trend.SelectMany(p => new[] { p.BestLap, p.AverageLap }).ToList();
        double lo = all.Min(), hi = all.Max();
        var span = Math.Max(0.001, hi - lo);
        lo -= span * 0.1; hi += span * 0.1; span = hi - lo;
        double X(int i) => 8 + (w - 16) * i / (_trend.Count - 1);
        double Y(double t) => 6 + (h - 12) * (hi - t) / span;

        void Series(Func<TrendPoint, double> sel, Brush brush)
        {
            var pl = new Polyline { Stroke = brush, StrokeThickness = 2 };
            for (var i = 0; i < _trend.Count; i++)
            {
                pl.Points.Add(new Point(X(i), Y(sel(_trend[i]))));
                var d = new Ellipse { Width = 6, Height = 6, Fill = brush, ToolTip = $"{_trend[i].StartedAtUtc.ToLocalTime():dd.MM} · {Lap(sel(_trend[i]))}" };
                Canvas.SetLeft(d, X(i) - 3); Canvas.SetTop(d, Y(sel(_trend[i])) - 3);
                TrendChart.Children.Add(d);
            }
            TrendChart.Children.Insert(0, pl);
        }
        Series(p => p.AverageLap, Res("Brush.Blue"));
        Series(p => p.BestLap, Res("Brush.Green"));
    }
}
