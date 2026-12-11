using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using PitWall.Models;
using PitWall.Services;
using PitWall.ViewModels;
using PitWall.Views;

namespace PitWall;

public partial class MainWindow : Window
{
    private static readonly SolidColorBrush ConnectedBrush = new(Color.FromRgb(0x19, 0x9E, 0x70));
    private static readonly SolidColorBrush DisconnectedBrush = new(Color.FromRgb(0xE6, 0x67, 0x67));
    private static readonly SolidColorBrush DemoBrush = new(Color.FromRgb(0xE5, 0xA9, 0x39));
    private static readonly SolidColorBrush HintBrakeBrush = DisconnectedBrush;
    private static readonly SolidColorBrush HintIdleBrush = new(Color.FromRgb(0xC3, 0xC2, 0xB7));

    private readonly MainViewModel _viewModel = new();
    private readonly LapDatabaseService _database;
    private readonly AppSettings _settings;
    private readonly SessionTracker _tracker;
    private readonly LiveHub _hub;
    private readonly AppServices _services;
    private ITelemetrySource _source;

    private SessionSummary? _session;

    private enum LineSource { Live, Best, Delta, Selected }

    private LineSource _lineSource = LineSource.Live;
    private List<LapSamplePoint> _selectedSamples = [];
    private readonly List<LapSamplePoint> _liveLap = [];
    private List<LapSamplePoint> _lastLiveLap = [];
    private int _liveLapNumber = -1;
    private int _liveLapPointsShown;
    private int _carUpdates;
    private RivalTracker? _rivals;
    private int _selectedRivalIdx = -1;
    private bool _updatingRivalList;

    private sealed record RivalItem(int CarIdx, string Display);

    /// <summary>Ekran görüntüsü testi için (App --shots).</summary>
    internal AppServices Services => _services;
    internal ITelemetrySource Source => _source;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _viewModel;

        var options = LaunchOptions.Current;
        _settings = AppSettings.Load();
        if (options.ShotsDir != null) _settings.VoiceEnabled = false; // test sırasında ses çıkmasın (kaydedilmez)
        var demo = options.ShotsDir != null || (!options.Live && (options.Demo || _settings.DemoMode));

        // Demo verisi gerçek tur geçmişine karışmasın: ayrı veritabanı. Ekran görüntüsü testi her seferinde temiz başlar.
        var dbPath = options.DbPath
                     ?? (options.ShotsDir != null ? Path.Combine(Path.GetFullPath(options.ShotsDir), "shots.db")
                         : demo ? LaunchOptions.DemoDbPath : null);
        if (dbPath != null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(dbPath))!);
            if (options.ShotsDir != null)
                foreach (var f in new[] { dbPath, dbPath + "-wal", dbPath + "-shm" })
                    if (File.Exists(f)) File.Delete(f);
        }
        _database = new LapDatabaseService(dbPath);

        _hub = new LiveHub(Dispatcher, _settings.UiHz);
        _tracker = new SessionTracker(_database);
        _services = new AppServices { Hub = _hub, Database = _database, Tracker = _tracker, Settings = _settings, IsDemo = demo };
        if (demo) Title = "PitWall — Demo";

        _viewModel.ReloadLaps(_database.GetLaps());

        // Telemetri thread'i → UI
        _tracker.LapCompleted += lap => _hub.PostLap(lap);
        _tracker.LapSaved += _ => Dispatcher.BeginInvoke(() =>
        {
            _viewModel.ReloadLaps(_database.GetLaps());
            RefreshReference();
            _services.NotifyHistoryChanged();
        });
        _tracker.SessionStarted += _ => Dispatcher.BeginInvoke(_services.NotifyHistoryChanged);

        _hub.ConnectionChanged += OnConnectionChanged;
        _hub.SessionChanged += OnSessionChanged;
        _hub.Frame += OnFrame;
        _hub.CarsUpdated += OnCarsUpdated;
        _settings.Changed += () => _hub.UiHz = _settings.UiHz;

        foreach (var view in new IPitWallView[]
                 {
                     DashboardView, RaceView, StandingsView, FuelView, LapsView, ImprovementView, CoachView, SettingsView,
                 })
        {
            view.Attach(_services);
        }

        LineView.IsVisibleChanged += (_, _) => { if (LineView.IsVisible) ShowLine(); };

        _source = CreateSource(demo);
        UpdateDemoButton();

        if (options.ShotsDir != null)
        {
            // Ekran görüntüsü testinde kaynağı ShotRunner senkron pompalar.
            Loaded += async (_, _) => await ShotRunner.RunAsync(this, options.ShotsDir);
            return;
        }
        _source.Start();
    }

    private ITelemetrySource CreateSource(bool demo)
    {
        ITelemetrySource source = demo ? new DemoTelemetrySource() : new TelemetryService();
        source.Connected += () => _hub.PostConnection(true);
        source.Disconnected += () => _hub.PostConnection(false);
        source.SessionInfoReceived += session =>
        {
            _tracker.OnSessionInfo(session);
            _hub.PostSession(session);
        };
        source.SnapshotReceived += snapshot =>
        {
            _tracker.OnSnapshot(snapshot);
            _hub.Post(snapshot);
        };
        return source;
    }

    /// <summary>Demo ile canlı arasında geçiş: ayrı veritabanı kullanıldığı için uygulama yeniden başlatılır.</summary>
    private void DemoButton_OnClick(object sender, RoutedEventArgs e)
    {
        var exe = Environment.ProcessPath;
        if (exe == null) return;
        var psi = new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false };
        psi.ArgumentList.Add(_services.IsDemo ? "--live" : "--demo");
        try
        {
            System.Diagnostics.Process.Start(psi);
            Close();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(this, ex.Message, "PitWall", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void UpdateDemoButton()
    {
        DemoButton.Content = _services.IsDemo ? "Demo: açık" : "Demo";
        DemoButton.Foreground = _services.IsDemo ? DemoBrush : Brushes.White;
    }

    private void OnConnectionChanged(bool connected)
    {
        _viewModel.SetConnected(connected);
        if (connected && _services.IsDemo) _viewModel.StatusText = "Demo";
        StatusDot.Fill = !connected ? DisconnectedBrush : _services.IsDemo ? DemoBrush : ConnectedBrush;
        if (!connected) SessionTypeText.Text = "";
    }

    private void OnSessionChanged(SessionSummary session)
    {
        var trackChanged = _session == null || _session.TrackName != session.TrackName || _session.CarName != session.CarName;
        _session = session;
        if (_rivals == null || Math.Abs(_rivals.TrackLengthM - session.TrackLengthM) > 1)
            _rivals = session.TrackLengthM > 0 ? new RivalTracker(session.TrackLengthM) : null;
        _viewModel.SetSession(session);
        SessionTypeText.Text = SessionTypeTr(session.SessionType);
        if (trackChanged) RefreshReference();
    }

    private static string SessionTypeTr(string type) => type switch
    {
        var t when t.Contains("Race", StringComparison.OrdinalIgnoreCase) => "YARIŞ",
        var t when t.Contains("Qual", StringComparison.OrdinalIgnoreCase) => "SIRALAMA",
        var t when t.Contains("Warm", StringComparison.OrdinalIgnoreCase) => "ISINMA",
        var t when t.Contains("Practice", StringComparison.OrdinalIgnoreCase) || t.Contains("Test", StringComparison.OrdinalIgnoreCase) => "ANTRENMAN",
        _ => type.ToUpperInvariant(),
    };

    private void RefreshReference()
    {
        var best = _session == null ? null : _database.GetBestLapSamples(_session.TrackName, _session.CarName);
        _viewModel.SetReference(best);
        _services.SetReference(best);
        CornersDataGrid.ItemsSource = _services.Corners;
        ShowLine();
    }

    private void OnFrame(TelemetrySnapshot s)
    {
        _viewModel.UpdateSnapshot(s);
        UpdateLive(s);
    }

    private void UpdateLive(TelemetrySnapshot s)
    {
        if (s.Lap != _liveLapNumber)
        {
            if (_liveLap.Count > 50) _lastLiveLap = [.. _liveLap];
            _liveLapNumber = s.Lap;
            _liveLap.Clear();
            _liveLapPointsShown = 0;
        }

        if (s.IsOnTrack && (_liveLap.Count == 0 || Math.Abs(s.LapDistPct - _liveLap[^1].LapDistPct) >= 0.0005))
        {
            _liveLap.Add(new LapSamplePoint(s.LapDistPct, s.SpeedKph, s.Throttle, s.Brake, s.Rpm, s.Gear,
                s.SteeringAngleDeg, s.LapCurrentTime, s.Lat, s.Lon));
        }

        // Pist sekmesi görünür değilse çizim yapma.
        if (!IsTabVisible(LineView)) return;

        LineView.SetCar(s.Lat, s.Lon);
        // Canlı çizgi: her ~20 yeni noktada bir yeniden kur (tam çizim pahalı).
        if (_lineSource == LineSource.Live && _liveLap.Count - _liveLapPointsShown >= 20)
        {
            _liveLapPointsShown = _liveLap.Count;
            ShowLine();
        }

        var hint = CornerAnalysis.NextHint(_services.Corners, s.LapDistPct);
        if (hint == null)
        {
            CornerHintText.Text = "—";
            CornerHintText.Foreground = HintIdleBrush;
            return;
        }

        var (corner, phase) = hint.Value;
        (CornerHintText.Text, CornerHintText.Foreground) = phase switch
        {
            CornerPhase.Brake => ($"{corner.Label} · FREN", HintBrakeBrush),
            CornerPhase.Throttle => ($"{corner.Label} · GAZ", ConnectedBrush),
            _ => (corner.Label, HintIdleBrush),
        };
    }

    private static bool IsTabVisible(FrameworkElement element) => element.IsVisible;

    private void OnCarsUpdated(IReadOnlyList<CarState> cars)
    {
        var s = _hub.Latest;
        if (s == null) return;
        var refLap = s.LapBestTime > 0 ? s.LapBestTime : s.LapLastTime;

        _rivals?.Update(cars, s.SessionTime);
        if (_carUpdates++ % 20 == 0 && IsTabVisible(RivalCornersDataGrid)) RefreshRivalCompare();

        if (!IsTabVisible(LineView)) return;
        LineView.SetCars(cars);
        var (ahead, behind) = Standings.Neighbours(cars, s.LapDistPct, refLap);
        ShowNeighbour(AheadGapText, AheadNameText, ahead, refLap);
        ShowNeighbour(BehindGapText, BehindNameText, behind, refLap);
    }

    /// <summary>~1 Hz: temiz turu olan rakipleri listeler, seçili rakibi referans turla virajlara göre karşılaştırır.</summary>
    private void RefreshRivalCompare()
    {
        if (_rivals == null)
        {
            RivalStatusText.Text = "Pist uzunluğu okunamadı";
            return;
        }

        var available = _rivals.Available;
        var items = available.Select(c => new RivalItem(c.CarIdx, $"P{c.Position} #{c.Number} {c.Name}")).ToList();
        var current = RivalComboBox.Items.OfType<RivalItem>().ToList();
        if (!items.SequenceEqual(current))
        {
            _updatingRivalList = true;
            RivalComboBox.ItemsSource = items;
            RivalComboBox.SelectedItem = items.FirstOrDefault(i => i.CarIdx == _selectedRivalIdx);
            _updatingRivalList = false;
        }

        var reference = _services.ReferenceSamples;
        var profile = _selectedRivalIdx >= 0 ? _rivals.ProfileOf(_selectedRivalIdx) : null;
        if (profile == null || reference.Count == 0 || _services.Corners.Count == 0)
        {
            RivalCornersDataGrid.ItemsSource = null;
            RivalStatusText.Text = reference.Count == 0
                ? "Önce kendi en iyi turunu kaydet"
                : items.Count == 0 ? "Rakiplerin tam turu bekleniyor" : "Bir rakip seç";
            return;
        }

        var rows = RivalAnalysis.Compare(_services.Corners, RivalAnalysis.ToProfile(reference), profile, _rivals.TrackLengthM);
        RivalCornersDataGrid.ItemsSource = rows;
        RivalStatusText.Text = $"Rakip tur {_rivals.LapOf(_selectedRivalIdx)} · fark + = rakip daha geç frenliyor";
    }

    private void RivalComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingRivalList) return;
        _selectedRivalIdx = (RivalComboBox.SelectedItem as RivalItem)?.CarIdx ?? -1;
        RefreshRivalCompare();
    }

    private static void ShowNeighbour(TextBlock gap, TextBlock name, Neighbour? n, double refLap)
    {
        if (n == null) { gap.Text = "—"; name.Text = ""; return; }
        gap.Text = refLap > 0 ? Standings.FormatGap(n.GapSeconds) : "—";
        name.Text = $"#{n.Car.Number} {n.Car.Name}";
    }

    private void ShowLine()
    {
        var reference = _services.ReferenceSamples;
        if (_lineSource == LineSource.Delta)
        {
            var lap = _selectedSamples.Count > 0 ? _selectedSamples : _lastLiveLap;
            LineView.SetLine(reference, _services.Corners);
            LineView.SetDeltaMode(lap.Count > 0 ? lap : null, reference.Count > 0 ? reference : null);
        }
        else
        {
            LineView.SetDeltaMode(null, null);
            IReadOnlyList<LapSamplePoint> source = _lineSource switch
            {
                LineSource.Best => reference,
                LineSource.Selected => _selectedSamples,
                _ => _liveLap,
            };
            LineView.SetLine(source, _services.Corners);
        }

        LineEmptyText.Visibility = LineView.HasLine ? Visibility.Collapsed : Visibility.Visible;
    }

    private void LineSource_OnChecked(object sender, RoutedEventArgs e)
    {
        // InitializeComponent sırasında, öğeler hazır olmadan tetiklenebilir.
        if (LineView == null || sender is not RadioButton { Tag: string tag }) return;
        if (!Enum.TryParse(tag, out _lineSource)) return;

        if (_lineSource is LineSource.Selected or LineSource.Delta)
        {
            _selectedSamples = LapsDataGrid.SelectedItem is LapListItem lap ? _database.GetLapSamples(lap.LapId) : [];
        }
        ShowLine();
    }

    private void CompareButton_OnClick(object sender, RoutedEventArgs e)
    {
        var selected = LapsDataGrid.SelectedItems;
        if (selected.Count != 2)
        {
            _viewModel.ComparisonInfoText = "Tam 2 tur seçin (Ctrl+tık)";
            return;
        }

        var lapA = (LapListItem)selected[0]!;
        var lapB = (LapListItem)selected[1]!;

        _viewModel.LoadComparison(lapA, _database.GetLapSamples(lapA.LapId), lapB, _database.GetLapSamples(lapB.LapId));
    }

    private void DeleteButton_OnClick(object sender, RoutedEventArgs e)
    {
        var selected = LapsDataGrid.SelectedItems.Cast<LapListItem>().ToList();
        if (selected.Count == 0) return;

        var answer = MessageBox.Show(this, $"{selected.Count} tur silinsin mi?", "PitWall",
            MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;

        foreach (var lap in selected) _database.DeleteLap(lap.LapId);
        _viewModel.ReloadLaps(_database.GetLaps());
        RefreshReference();
        _services.NotifyHistoryChanged();
    }

    private void ExportButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (LapsDataGrid.SelectedItem is not LapListItem lap) return;

        var dialog = new SaveFileDialog
        {
            Filter = "CSV (*.csv)|*.csv",
            FileName = $"tur{lap.LapNumber}_{lap.LapTimeSeconds:F3}.csv",
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            File.WriteAllText(dialog.FileName, LapMath.ToCsv(_database.GetLapSamples(lap.LapId)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            MessageBox.Show(this, ex.Message, "PitWall", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Metric_OnChecked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string tag } &&
            Enum.TryParse<MainViewModel.Metric>(tag, out var metric))
        {
            _viewModel.SetMetric(metric);
        }
    }

    private void MainWindow_OnClosing(object? sender, CancelEventArgs e)
    {
        _source.Dispose();
        if (LaunchOptions.Current.ShotsDir == null) _settings.Save();
    }
}
