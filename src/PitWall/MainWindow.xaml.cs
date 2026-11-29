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

    private readonly MainViewModel _viewModel = new();
    private readonly LapDatabaseService _database = new();
    private readonly TelemetryService _telemetry = new();
    private readonly LapRecorder _lapRecorder;

    private SessionSummary? _session;

    public MainWindow()
    {
        InitializeComponent();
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
            Dispatcher.BeginInvoke(() => _viewModel.UpdateSnapshot(snapshot));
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
        if (_session == null)
        {
            _viewModel.SetReference(null);
            return;
        }

        _viewModel.SetReference(_database.GetBestLapSamples(_session.TrackName, _session.CarName));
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
