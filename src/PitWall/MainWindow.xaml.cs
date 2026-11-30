using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using PitWall.Models;
using PitWall.Services;
using PitWall.ViewModels;

namespace PitWall;

public partial class MainWindow : Window
{
    private static readonly SolidColorBrush ConnectedBrush = new(Color.FromRgb(0x19, 0x9E, 0x70));
    private static readonly SolidColorBrush DisconnectedBrush = new(Color.FromRgb(0xE6, 0x67, 0x67));
    private static readonly SolidColorBrush HintBrakeBrush = DisconnectedBrush;
    private static readonly SolidColorBrush HintIdleBrush = new(Color.FromRgb(0xC3, 0xC2, 0xB7));

    private readonly MainViewModel _viewModel = new();
    private readonly LapDatabaseService _database = new();
    private readonly TelemetryService _telemetry = new();
    private readonly LapRecorder _lapRecorder;

    private SessionSummary? _session;

    private enum LineSource { Live, Best, Selected }

    private LineSource _lineSource = LineSource.Live;
    private List<Corner> _corners = [];
    private List<LapSamplePoint> _bestSamples = [];
    private List<LapSamplePoint> _selectedSamples = [];
    private readonly List<LapSamplePoint> _liveLap = [];
    private int _liveLapNumber = -1;
    private readonly System.Collections.ObjectModel.ObservableCollection<StandingRow> _standings = [];
    private int _carUpdates;

    public MainWindow()
    {
        InitializeComponent();
        StandingsDataGrid.ItemsSource = _standings;
        DataContext = _viewModel;

        _lapRecorder = new LapRecorder(_database);
        _viewModel.ReloadLaps(_database.GetLaps());

        _telemetry.Connected += () => Dispatcher.BeginInvoke(() =>
        {
            _viewModel.SetConnected(true);
            StatusDot.Fill = ConnectedBrush;
        });

        _telemetry.Disconnected += () => Dispatcher.BeginInvoke(() =>
        {
            _viewModel.SetConnected(false);
            StatusDot.Fill = DisconnectedBrush;
        });

        _telemetry.SessionInfoReceived += session =>
        {
            _lapRecorder.OnSessionInfo(session);
            Dispatcher.BeginInvoke(() =>
            {
                _session = session;
                _viewModel.SetSession(session);
                RefreshReference();
            });
        };

        _telemetry.SnapshotReceived += snapshot =>
        {
            _lapRecorder.OnSnapshot(snapshot);
            Dispatcher.BeginInvoke(() =>
            {
                _viewModel.UpdateSnapshot(snapshot);
                UpdateLive(snapshot);
            });
        };

        _lapRecorder.LapSaved += _ => Dispatcher.BeginInvoke(() =>
        {
            _viewModel.ReloadLaps(_database.GetLaps());
            RefreshReference();
        });

        _telemetry.Start();
    }

    private void RefreshReference()
    {
        var best = _session == null ? null : _database.GetBestLapSamples(_session.TrackName, _session.CarName);
        _viewModel.SetReference(best);

        _bestSamples = best ?? [];
        _corners = CornerAnalysis.Detect(_bestSamples);
        CornersDataGrid.ItemsSource = _corners;
        ShowLine();
    }

    private void UpdateLive(TelemetrySnapshot s)
    {
        if (s.Lap != _liveLapNumber)
        {
            _liveLapNumber = s.Lap;
            _liveLap.Clear();
        }

        if (s.IsOnTrack && (_liveLap.Count == 0 || Math.Abs(s.LapDistPct - _liveLap[^1].LapDistPct) >= 0.0005))
        {
            _liveLap.Add(new LapSamplePoint(s.LapDistPct, s.SpeedKph, s.Throttle, s.Brake, s.Rpm, s.Gear,
                s.SteeringAngleDeg, s.LapCurrentTime, s.Lat, s.Lon));
        }

        if (s.Cars != null) UpdateCars(s);
        LineView.SetCar(s.Lat, s.Lon);
        if (_lineSource == LineSource.Live) ShowLine();

        var hint = CornerAnalysis.NextHint(_corners, s.LapDistPct);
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

    private void UpdateCars(TelemetrySnapshot s)
    {
        var cars = s.Cars!;
        var refLap = s.LapBestTime > 0 ? s.LapBestTime : s.LapLastTime;

        LineView.SetCars(cars);

        var (ahead, behind) = Standings.Neighbours(cars, s.LapDistPct, refLap);
        ShowNeighbour(AheadGapText, AheadNameText, ahead, refLap);
        ShowNeighbour(BehindGapText, BehindNameText, behind, refLap);

        // Tablo ~4 Hz: yerinde güncellenir, kaydırma konumu korunur.
        if (_carUpdates++ % 5 != 0) return;
        var rows = Standings.Rows(cars, refLap);
        for (var i = 0; i < rows.Count; i++)
        {
            if (i < _standings.Count) _standings[i] = rows[i];
            else _standings.Add(rows[i]);
        }
        while (_standings.Count > rows.Count) _standings.RemoveAt(_standings.Count - 1);
    }

    private static void ShowNeighbour(TextBlock gap, TextBlock name, Neighbour? n, double refLap)
    {
        if (n == null) { gap.Text = "—"; name.Text = ""; return; }
        gap.Text = refLap > 0 ? Standings.FormatGap(n.GapSeconds) : "—";
        name.Text = $"#{n.Car.Number} {n.Car.Name}";
    }

    private void ShowLine()
    {
        var source = _lineSource switch
        {
            LineSource.Best => _bestSamples,
            LineSource.Selected => _selectedSamples,
            _ => _liveLap,
        };

        LineView.SetLine(source, _corners);
        LineEmptyText.Visibility = LineView.HasLine ? Visibility.Collapsed : Visibility.Visible;
    }

    private void LineSource_OnChecked(object sender, RoutedEventArgs e)
    {
        // InitializeComponent sırasında, öğeler hazır olmadan tetiklenebilir.
        if (LineView == null || sender is not RadioButton { Tag: string tag }) return;
        if (!Enum.TryParse(tag, out _lineSource)) return;

        if (_lineSource == LineSource.Selected)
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
        _telemetry.Dispose();
    }
}
