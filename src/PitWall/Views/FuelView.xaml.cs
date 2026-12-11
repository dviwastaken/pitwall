using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using PitWall.Models;
using PitWall.Services;
using PitWall.Services.Race;

namespace PitWall.Views;

public sealed record FuelLapRow(int Lap, string Used, bool Pit, bool Yellow, bool Valid)
{
    public Visibility PitVis => Pit ? Visibility.Visible : Visibility.Collapsed;
    public Visibility YellowVis => Yellow ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ValidVis => Valid ? Visibility.Visible : Visibility.Collapsed;
    public Visibility InvalidVis => Valid ? Visibility.Collapsed : Visibility.Visible;
}

public partial class FuelView : UserControl, IPitWallView
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private AppServices? _services;
    private readonly ObservableCollection<FuelLapRow> _laps = [];

    public FuelView()
    {
        InitializeComponent();
        LapGrid.ItemsSource = _laps;
        IsVisibleChanged += (_, _) => { if (IsVisible) { RefreshLaps(); RefreshLive(); } };
    }

    public void Attach(AppServices services)
    {
        _services = services;
        services.Hub.SlowFrame += _ => { if (IsVisible) RefreshLive(); };
        services.Hub.LapCompleted += _ => { if (IsVisible) RefreshLaps(); };
        services.Hub.SessionChanged += _ => { _laps.Clear(); if (IsVisible) RefreshLaps(); };
    }

    private static string F(double v, string fmt = "F1") => double.IsNaN(v) || double.IsInfinity(v) ? "—" : v.ToString(fmt, Inv);

    private void RefreshLive()
    {
        if (_services == null) return;
        var s = _services.Hub.Latest;
        if (s == null) return;
        var session = _services.Hub.Session;
        var plan = FuelCalculator.Compute(_services.Tracker.Laps, s, session, _services.Settings.FuelMarginLaps);

        TFuel.Text = F(plan.FuelL) + " L";
        var pct = s.FuelLevelPct <= 1.0001 ? s.FuelLevelPct * 100 : s.FuelLevelPct;
        if (pct <= 0 && session is { FuelMaxL: > 0 }) pct = plan.FuelL / session.FuelMaxL * 100;
        TFuelSub.Text = pct > 0 ? F(pct, "F0") + " %" : "";

        TPerLap.Text = F(plan.PerLapAvgL, "F2");
        TPerLapSub.Text = plan.IsValid ? "maks " + F(plan.PerLapMaxL, "F2") : "";

        TLapsOfFuel.Text = F(plan.LapsOfFuel);
        TRemaining.Text = F(plan.LapsRemaining);
        var enough = !double.IsNaN(plan.LapsOfFuel) && !double.IsNaN(plan.LapsRemaining) && plan.LapsOfFuel >= plan.LapsRemaining + _services.Settings.FuelMarginLaps;
        TLapsOfFuel.Foreground = RaceUi.Theme(double.IsNaN(plan.LapsRemaining) ? "Brush.Text" : enough ? "Brush.Green" : "Brush.Red");

        TToFinish.Text = F(plan.FuelToFinishL) + (double.IsNaN(plan.FuelToFinishL) ? "" : " L");
        if (double.IsNaN(plan.FuelToAddL)) { TToAdd.Text = "—"; TToAdd.Foreground = RaceUi.Theme("Brush.Text"); }
        else if (plan.FuelToAddL <= 0) { TToAdd.Text = "Yok"; TToAdd.Foreground = RaceUi.Theme("Brush.Green"); }
        else { TToAdd.Text = "+" + F(plan.FuelToAddL) + " L"; TToAdd.Foreground = RaceUi.Theme("Brush.Amber"); }

        TStops.Text = double.IsNaN(plan.FuelToAddL) ? "—" : plan.StopsNeeded.ToString();
        TSave.Text = double.IsNaN(plan.SaveTargetPerLapL) ? "—" : F(plan.SaveTargetPerLapL, "F2") + " L";
        TSaveSub.Text = double.IsNaN(plan.SaveTargetPerLapL) ? "" : "tur başı";
        TWindow.Text = plan.PitWindowOpensLap > 0 ? $"{plan.PitWindowOpensLap}–{plan.PitWindowClosesLap}" : "—";

        PitRequest.Text = PitRequestText(s);
    }

    private static string PitRequestText(TelemetrySnapshot s)
    {
        var parts = new List<string>(4);
        if ((s.PitServiceFlags & 0x10) != 0 && s.PitServiceFuelL > 0) parts.Add(s.PitServiceFuelL.ToString("F0", Inv) + " L");
        var tires = System.Numerics.BitOperations.PopCount((uint)(s.PitServiceFlags & 0x0F));
        if (tires > 0) parts.Add(tires + " lastik");
        if ((s.PitServiceFlags & 0x20) != 0) parts.Add("cam");
        if ((s.PitServiceFlags & 0x40) != 0 || s.PitRepairLeftS > 0) parts.Add("tamir");
        return parts.Count > 0 ? string.Join(" · ", parts) : "—";
    }

    private void RefreshLaps()
    {
        if (_services == null) return;
        var laps = _services.Tracker.Laps;
        var n = Math.Min(10, laps.Count);
        for (var i = 0; i < n; i++)
        {
            var l = laps[laps.Count - 1 - i];
            var row = new FuelLapRow(l.LapNumber, double.IsNaN(l.FuelUsedL) ? "—" : l.FuelUsedL.ToString("F2", Inv), l.HasPit, l.UnderYellow, l.IsValid);
            if (i < _laps.Count) { if (!_laps[i].Equals(row)) _laps[i] = row; }
            else _laps.Add(row);
        }
        while (_laps.Count > n) _laps.RemoveAt(_laps.Count - 1);
    }
}
