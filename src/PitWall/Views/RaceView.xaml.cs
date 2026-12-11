using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PitWall.Models;
using PitWall.Services;
using PitWall.Services.Race;

namespace PitWall.Views;

/// <summary>Relative tablosu satırı. Yalnızca basit alanlar + önbellekli fırçalar; kayıt eşitliği değişmeyen satırı atlatır.</summary>
public sealed record RelRow(string Pos, string Number, string Name, Brush Stripe, string IR, string Lic, Brush LicBack, Brush LicFore,
    string Gap, Brush Fore, Brush Back, FontWeight Weight)
{
    public Visibility LicVis => Lic.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
}

public partial class RaceView : UserControl, IPitWallView
{
    private AppServices? _services;
    private readonly ObservableCollection<RelRow> _rows = [];
    private readonly BattleTracker _battle = new();

    public RaceView()
    {
        InitializeComponent();
        RelList.ItemsSource = _rows;
        IsVisibleChanged += (_, _) => { if (IsVisible) Refresh(); };
    }

    public void Attach(AppServices services)
    {
        _services = services;
        services.Hub.SlowFrame += _ => { if (IsVisible) Refresh(); };
        services.Hub.SessionChanged += _ => { _battle.Reset(); ResetPanels(); };
    }

    private void Refresh()
    {
        if (_services == null) return;
        var hub = _services.Hub;
        var cars = hub.Cars;
        var s = hub.Latest;
        var session = hub.Session;
        var player = cars.FirstOrDefault(c => c.IsPlayer);
        if (s == null || player == null)
        {
            _rows.Clear();
            RelEmpty.Visibility = Visibility.Visible;
            return;
        }

        var tracker = _services.Tracker;
        var settings = _services.Settings;
        var lapRef = RelativeCalculator.PickLapRef(tracker.BestLap, s.LapLastTime, session?.CarEstLapTime ?? 0, player.ClassEstLapTime);

        UpdateRelative(cars, player, lapRef, settings.RelativeCarsEachSide);
        UpdateBattle(cars, player, lapRef, s);
        UpdatePit(cars, player, lapRef, s, session);
        UpdateInfo(player, s, session);
    }

    // ---------- Relative ----------
    private void UpdateRelative(IReadOnlyList<CarState> cars, CarState player, double lapRef, int eachSide)
    {
        var entries = RelativeCalculator.Select(cars, player, eachSide, lapRef);
        RelEmpty.Visibility = Visibility.Collapsed;
        for (var i = 0; i < entries.Count; i++)
        {
            var row = MakeRow(entries[i]);
            if (i < _rows.Count) { if (!_rows[i].Equals(row)) _rows[i] = row; }
            else _rows.Add(row);
        }
        while (_rows.Count > entries.Count) _rows.RemoveAt(_rows.Count - 1);
    }

    private static RelRow MakeRow(RelativeEntry e)
    {
        var c = e.Car;
        Brush fore = RaceUi.Theme("Brush.Text");
        Brush back = Brushes.Transparent;
        var weight = FontWeights.Normal;
        if (e.IsPlayer) { back = RaceUi.Theme("Brush.Player"); weight = FontWeights.Bold; }
        else if (c.OnPitRoad) fore = RaceUi.Theme("Brush.Amber");
        else if (e.LapsAhead >= 1) fore = RaceUi.Theme("Brush.Red");
        else if (e.LapsAhead <= -1) fore = RaceUi.Theme("Brush.Blue");

        var lic = c.License.Length > 0 ? char.ToUpperInvariant(c.License[0]).ToString() : "";
        var pos = c.ClassPosition > 0 ? c.ClassPosition.ToString() : c.Position > 0 ? c.Position.ToString() : "—";
        var gap = e.IsPlayer ? "" : c.OnPitRoad ? "PIT" : RaceUi.Signed(e.GapSeconds);
        return new RelRow(pos, "#" + c.Number, c.Name, RaceUi.Rgb(c.ClassColor), RelativeCalculator.IRatingText(c.IRating), lic,
            RaceUi.License(c.LicenseColor, c.License), RaceUi.OnLicense(c.License), gap, fore, back, weight);
    }

    // ---------- Savaş ----------
    private static (CarState? ahead, CarState? behind) Neighbours(IReadOnlyList<CarState> cars, CarState player)
    {
        CarState? aheadSame = null, behindSame = null, aheadAny = null, behindAny = null;
        double aSame = double.MaxValue, bSame = double.MinValue, aAny = double.MaxValue, bAny = double.MinValue;
        foreach (var c in cars)
        {
            if (c.CarIdx == player.CarIdx || !c.OnTrack || c.OnPitRoad) continue;
            var rel = Standings.RelativePct(player.LapDistPct, c.LapDistPct);
            var same = c.ClassId == player.ClassId;
            if (rel > 0)
            {
                if (rel < aAny) { aAny = rel; aheadAny = c; }
                if (same && rel < aSame) { aSame = rel; aheadSame = c; }
            }
            else
            {
                if (rel > bAny) { bAny = rel; behindAny = c; }
                if (same && rel > bSame) { bSame = rel; behindSame = c; }
            }
        }
        return (aheadSame ?? aheadAny, behindSame ?? behindAny);
    }

    private void UpdateBattle(IReadOnlyList<CarState> cars, CarState player, double lapRef, TelemetrySnapshot s)
    {
        var (ahead, behind) = Neighbours(cars, player);
        var lap = s.LapCompleted;

        ShowSide(_battle.Ahead, ahead, player, lapRef, lap, true, AGap, AName, ATrend, ACatch, ALast);
        ShowSide(_battle.Behind, behind, player, lapRef, lap, false, BGap, BName, BTrend, BCatch, BLast);
    }

    private static void ShowSide(BattleSide side, CarState? car, CarState player, double lapRef, int lap, bool isAhead,
        TextBlock gapT, TextBlock nameT, TextBlock trendT, TextBlock catchT, TextBlock lastT)
    {
        if (car == null)
        {
            side.Clear();
            gapT.Text = "—"; nameT.Text = ""; trendT.Text = ""; catchT.Text = ""; lastT.Text = "";
            return;
        }

        var gap = Math.Abs(RelativeCalculator.Gap(player, car, lapRef));
        side.Update(car.CarIdx, lap, gap);
        gapT.Text = double.IsNaN(gap) ? "—" : gap.ToString("F1", System.Globalization.CultureInfo.InvariantCulture);
        nameT.Text = $"#{car.Number} {car.Name}";

        var trend = side.TrendPerLap;
        if (double.IsNaN(trend))
        {
            trendT.Text = "";
            catchT.Text = "";
        }
        else
        {
            trendT.Text = RaceUi.Signed(trend) + " s/tur";
            // Önde: yaklaşmak iyi (yeşil). Arkada: yaklaşmak kötü (kırmızı).
            var closing = trend < -0.02;
            trendT.Foreground = RaceUi.Theme(closing == isAhead ? "Brush.Green" : closing ? "Brush.Red" : "Brush.Muted");
            var laps = side.LapsToClose;
            if (double.IsNaN(laps)) { catchT.Text = isAhead ? "uzaklaşıyor" : "güvende"; catchT.Foreground = RaceUi.Theme("Brush.Muted"); }
            else if (isAhead) { catchT.Text = $"{Math.Ceiling(laps):0} turda yakalarsın"; catchT.Foreground = RaceUi.Theme("Brush.Green"); }
            else { catchT.Text = $"{Math.Ceiling(laps):0} tur güvende"; catchT.Foreground = RaceUi.Theme("Brush.Red"); }
        }

        lastT.Text = $"{RaceUi.Lap(player.LastLapTime)} · {RaceUi.Lap(car.LastLapTime)}";
    }

    // ---------- Pit ----------
    private void UpdatePit(IReadOnlyList<CarState> cars, CarState player, double lapRef, TelemetrySnapshot s, SessionSummary? session)
    {
        var tracker = _services!.Tracker;
        var settings = _services.Settings;
        var measured = tracker.Cars.TryGetValue(player.CarIdx, out var st) ? st.LastPitDuration : 0;
        var loss = PitPredictor.PitLoss(measured, 0, settings.PitLossSeconds);
        var pred = PitPredictor.Predict(cars, player, loss, lapRef, session?.IsRace == true);

        PitNow.Text = "P" + pred.CurrentClassPosition;
        PitAfter.Text = "P" + pred.PredictedClassPosition;
        PitAfter.Foreground = RaceUi.Theme(pred.CarsPassing > 0 ? "Brush.Red" : "Brush.Green");
        PitCars.Text = pred.CarsPassing > 0 ? $"−{pred.CarsPassing}" : "";
        PitAheadName.Text = pred.AheadAfter != null ? $"#{pred.AheadAfter.Number} {pred.AheadAfter.Name}" : "—";
        PitAheadGap.Text = pred.AheadAfter != null ? RaceUi.Signed(-pred.AheadAfterGap) : "";
        PitBehindName.Text = pred.BehindAfter != null ? $"#{pred.BehindAfter.Number} {pred.BehindAfter.Name}" : "—";
        PitBehindGap.Text = pred.BehindAfter != null ? RaceUi.Signed(pred.BehindAfterGap) : "";
        PitLossText.Text = $"{loss:F0} s";

        var plan = FuelCalculator.Compute(tracker.Laps, s, session, settings.FuelMarginLaps);
        PitWindowText.Text = plan.PitWindowOpensLap > 0 ? $"Tur {plan.PitWindowOpensLap}–{plan.PitWindowClosesLap}"
            : plan.StopsNeeded > 1 ? $"{plan.StopsNeeded} durak" : plan.IsValid && plan.StopsNeeded == 0 ? "Yakıt yeter" : "—";
    }

    // ---------- Yarış bilgisi ----------
    private void UpdateInfo(CarState player, TelemetrySnapshot s, SessionSummary? session)
    {
        var tracker = _services!.Tracker;
        var drivers = session?.Drivers.Where(d => !d.IsSpectator && !d.IsPaceCar).ToList() ?? [];
        var rated = drivers.Where(d => d.IRating > 0).Select(d => d.IRating).ToList();
        InfoSof.Text = rated.Count > 0 ? Sof.Compute(rated).ToString("F0") : "—";
        InfoField.Text = drivers.Count > 0 ? drivers.Count.ToString() : _services.Hub.Cars.Count.ToString();

        var pos = s.PlayerPosition > 0 ? s.PlayerPosition : player.Position;
        var start = tracker.StartPosition;
        InfoPos.Text = start > 0 && pos > 0 ? $"P{start} → P{pos}" : pos > 0 ? $"P{pos}" : "—";
        var delta = start > 0 && pos > 0 ? start - pos : 0;
        InfoDelta.Text = delta > 0 ? $"▲{delta}" : delta < 0 ? $"▼{-delta}" : "";
        InfoDelta.Foreground = RaceUi.Theme(delta > 0 ? "Brush.Green" : "Brush.Red");

        InfoIr.Text = "—";
        InfoIr.Foreground = RaceUi.Theme("Brush.Text");
        if (session?.IsRace == true && session.Player != null)
        {
            var change = EstimateIRatingChange(session, player);
            if (!double.IsNaN(change))
            {
                InfoIr.Text = RaceUi.Signed(change, "F0");
                InfoIr.Foreground = RaceUi.Theme(change >= 0 ? "Brush.Green" : "Brush.Red");
            }
        }

        var limit = session?.IncidentLimit ?? -1;
        InfoInc.Text = limit > 0 ? $"{s.Incidents} / {limit}" : s.Incidents.ToString();
        InfoInc.Foreground = RaceUi.Theme(limit > 0 && s.Incidents >= limit * 0.8 ? "Brush.Red" : "Brush.Text");
    }

    /// <summary>Oyuncunun sınıfındaki sürücülerle, şimdiki sınıf sıralamasına göre tahmini iRating değişimi.</summary>
    private double EstimateIRatingChange(SessionSummary session, CarState player)
    {
        var byIdx = _services!.Hub.Cars.ToDictionary(c => c.CarIdx);
        var field = new List<(int iRating, int position, int carIdx)>();
        foreach (var d in session.Drivers)
        {
            if (d.IsSpectator || d.IsPaceCar || d.IRating <= 0 || d.ClassId != player.ClassId) continue;
            if (!byIdx.TryGetValue(d.CarIdx, out var c)) continue;
            field.Add((d.IRating, c.ClassPosition > 0 ? c.ClassPosition : int.MaxValue, d.CarIdx));
        }
        if (field.Count < 2) return double.NaN;

        field.Sort((a, b) => a.position.CompareTo(b.position));
        var changes = IRatingCalculator.EstimateChanges(field.Select((f, i) => (f.iRating, i + 1)).ToList());
        var idx = field.FindIndex(f => f.carIdx == player.CarIdx);
        return idx >= 0 ? changes[idx] : double.NaN;
    }

    private void ResetPanels()
    {
        _rows.Clear();
        RelEmpty.Visibility = Visibility.Visible;
    }
}
