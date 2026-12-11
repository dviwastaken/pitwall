using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PitWall.Controls.Dashboard;
using PitWall.Models;
using PitWall.Services;
using PitWall.Services.Live;

namespace PitWall.Views;

/// <summary>Kokpit: vites ışıkları, delta, radar, girdiler, oturum/yakıt/lastik/araç/hava/sistem kartları.</summary>
public partial class DashboardView : UserControl, IPitWallView
{
    private static readonly Brush Text = DashPalette.White, Muted = DashPalette.Muted, Dim = DashPalette.Dim;
    private static readonly Brush DimLamp = DashPalette.Dim;

    private AppServices? _services;
    private readonly FlagDecoder _flags = new();
    private readonly DeltaTrend _trend = new();
    private readonly List<RadarBlip> _blips = [];
    private readonly List<TextBlock> _slowValues = [];
    private readonly RotateTransform _windRot = new();
    private FlagDisplay? _shownFlag;
    private bool _syncing;
    private long _cueAtMs;
    private double _lastWindAngle = double.NaN;

    // Yavaş kart değerleri
    private TextBlock _sType = null!, _sRemain = null!, _sLap = null!, _sPos = null!, _sClass = null!, _sInc = null!, _sState = null!;
    private TextBlock _fL = null!, _fPct = null!, _fLaps = null!, _fAdd = null!;
    private TextBlock _cWater = null!, _cOil = null!, _cOilP = null!, _cVolt = null!, _cBb = null!, _cTc = null!, _cAbs = null!, _cDrs = null!, _cP2p = null!;
    private StackPanel _cBbBox = null!, _cTcBox = null!, _cAbsBox = null!, _cDrsBox = null!, _cP2pBox = null!;
    private TextBlock _wAir = null!, _wTrack = null!, _wWet = null!, _wRain = null!, _wWind = null!, _wHum = null!, _wSky = null!, _wArrow = null!;
    private TextBlock _yFps = null!, _yLat = null!, _yCpu = null!, _yGpu = null!;

    public DashboardView()
    {
        InitializeComponent();
        BuildCards();
        foreach (var rb in new[] { PillStored, PillSession, PillPersonal, PillOptimal }) rb.Checked += Pill_Checked;
        ShowEmpty();
    }

    public void Attach(AppServices services)
    {
        if (_services != null) return;
        _services = services;
        var hub = services.Hub;
        hub.Frame += OnFrame;
        hub.SlowFrame += OnSlowFrame;
        hub.SessionChanged += _ => _trend.Reset();
        hub.ConnectionChanged += connected => { if (!connected) ShowEmpty(); };
        hub.CueRaised += ShowCue;
        services.Settings.Changed += SyncPills;
        SyncPills();
        if (hub.LastCue is { } cue && (DateTime.Now - cue.At).TotalSeconds < 6) ShowCue(cue);
    }

    private FontFamily Res(string key) => TryFindResource(key) as FontFamily ?? new FontFamily("Segoe UI");

    // ---------- Kart iskeleti ----------

    private TextBlock Stat(Panel parent, string caption, out StackPanel box, double size = 18)
    {
        var v = new TextBlock { Text = "—", FontSize = size, FontWeight = FontWeights.SemiBold, Foreground = Muted, FontFamily = Res("Font.Mono") };
        box = new StackPanel { Margin = new Thickness(0, 0, 16, 6) };
        box.Children.Add(new TextBlock { Text = caption, FontSize = 10, Foreground = Dim });
        box.Children.Add(v);
        parent.Children.Add(box);
        _slowValues.Add(v);
        return v;
    }

    private TextBlock Stat(Panel parent, string caption, double size = 18) => Stat(parent, caption, out _, size);

    private void BuildCards()
    {
        _sType = Stat(PanelSession, "TÜR"); _sState = Stat(PanelSession, "DURUM"); _sRemain = Stat(PanelSession, "KALAN");
        _sLap = Stat(PanelSession, "TUR"); _sPos = Stat(PanelSession, "SIRA"); _sClass = Stat(PanelSession, "SINIF"); _sInc = Stat(PanelSession, "OLAY");

        _fL = Stat(PanelFuel, "LİTRE", 22); _fPct = Stat(PanelFuel, "%"); _fLaps = Stat(PanelFuel, "TUR"); _fAdd = Stat(PanelFuel, "EKLE");

        _cWater = Stat(PanelCar, "SU °C"); _cOil = Stat(PanelCar, "YAĞ °C"); _cOilP = Stat(PanelCar, "YAĞ bar"); _cVolt = Stat(PanelCar, "VOLT");
        _cBb = Stat(PanelCar, "FREN DENGE", out _cBbBox); _cTc = Stat(PanelCar, "TC", out _cTcBox); _cAbs = Stat(PanelCar, "ABS", out _cAbsBox);
        _cDrs = Stat(PanelCar, "DRS", out _cDrsBox); _cP2p = Stat(PanelCar, "P2P", out _cP2pBox);
        foreach (var b in new[] { _cBbBox, _cTcBox, _cAbsBox, _cDrsBox, _cP2pBox }) b.Visibility = Visibility.Collapsed;

        _wAir = Stat(PanelWeather, "HAVA"); _wTrack = Stat(PanelWeather, "PİST"); _wWet = Stat(PanelWeather, "ZEMİN"); _wRain = Stat(PanelWeather, "YAĞMUR");
        _wHum = Stat(PanelWeather, "NEM");
        _wWind = Stat(PanelWeather, "RÜZGÂR m/s", out var windBox);
        _wArrow = new TextBlock { Text = "\uE74A", FontFamily = Res("Font.Icons"), FontSize = 18, Foreground = Muted,
            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = _windRot, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(6, 0, 0, 2) };
        var windRow = new StackPanel { Orientation = Orientation.Horizontal };
        windBox.Children.Remove(_wWind);
        windRow.Children.Add(_wWind); windRow.Children.Add(_wArrow);
        windBox.Children.Add(windRow);
        _wSky = new TextBlock { FontFamily = Res("Font.Icons"), FontSize = 22, Foreground = Muted, Margin = new Thickness(0, 6, 0, 0) };
        PanelWeather.Children.Add(_wSky);

        _yFps = Stat(PanelSystem, "FPS"); _yLat = Stat(PanelSystem, "GECİKME ms"); _yCpu = Stat(PanelSystem, "CPU %"); _yGpu = Stat(PanelSystem, "GPU %");
    }

    // ---------- Boş durum ----------

    private void ShowEmpty()
    {
        Set(GearText, "N"); Set(SpeedText, "—"); Set(RpmText, "—"); Set(DeltaText, "—"); Set(SteerText, "—");
        Set(LapNowText, "—"); Set(LapLastText, "—"); Set(LapBestText, "—"); Set(LapPredText, "—");
        TrendIcon.Text = "";
        DeltaBarCtl.SetDelta(double.NaN);
        Inputs.Update(0, 0, 0, 0, false);
        Wheel.SetAngle(0);
        Radar.SetData(_blips, false, false);
        SectorBarCtl.Update([], -1);
        Lamp(PitLamp, PitLampIcon, PitLampText, false, DashPalette.Amber);
        Lamp(RevLamp, RevLampIcon, RevLampText, false, DashPalette.Red);
        FlagBanner.Visibility = Visibility.Collapsed; _shownFlag = null;
        Tires.SetTires(null);
        foreach (var t in _slowValues) { Set(t, "—"); t.Foreground = Muted; }
        _wSky.Text = ""; FuelBarFill.Width = 0;
    }

    // ---------- Kare (~30 Hz) ----------

    private void OnFrame(TelemetrySnapshot s)
    {
        if (!IsVisible || _services == null) return;
        var hub = _services.Hub;
        var session = hub.Session;
        var nowMs = Environment.TickCount64;
        var now = nowMs / 1000.0;

        UpdateFlag(s, now);
        UpdateCueFade(nowMs);

        Shift.Update(s.Rpm, session);
        Set(GearText, s.Gear switch { 0 => "N", < 0 => "R", var g => g.ToString() });
        Set(SpeedText, ((int)Math.Round(s.SpeedKph)).ToString());
        Set(RpmText, ((int)Math.Round(s.Rpm)).ToString());
        Lamp(PitLamp, PitLampIcon, PitLampText, s.PitLimiterOn, DashPalette.Amber);
        Lamp(RevLamp, RevLampIcon, RevLampText, s.RevLimiterOn, DashPalette.Red);

        UpdateDelta(s, now);
        UpdateSectors(s, session);

        var (left, right) = RadarLogic.Sides(s.CarLeftRight);
        RadarLogic.Blips(hub.Cars, s.LapDistPct, session?.TrackLengthM ?? 0, _blips);
        Radar.SetData(_blips, left, right);
        G.Push(s.LatAccelG, s.LongAccelG);
        Inputs.Update(s.Clutch, s.Brake, s.Throttle, s.SteeringPctTorque, s.AbsActive);
        Wheel.SetAngle(s.SteeringAngleDeg);
        Set(SteerText, $"{Math.Abs(s.SteeringAngleDeg):0}°");
    }

    private void UpdateFlag(TelemetrySnapshot s, double now)
    {
        var f = _flags.Update(s.SessionFlags, now);
        if (f == _shownFlag) return;
        _shownFlag = f;
        if (f == null) { FlagBanner.Visibility = Visibility.Collapsed; return; }
        FlagBanner.Background = DashPalette.B(f.Color);
        FlagText.Foreground = f.DarkText ? Brushes.Black : Brushes.White;
        FlagText.Text = f.Label;
        FlagBanner.Visibility = Visibility.Visible;
    }

    private void UpdateDelta(TelemetrySnapshot s, double now)
    {
        var svc = _services!;
        double delta = double.NaN, refLap = double.NaN;
        switch (svc.Settings.DeltaReference)
        {
            case "SessionBest":
                if (s.DeltaToSessionBestOk) delta = s.DeltaToSessionBest;
                refLap = svc.Tracker.BestLap > 0 ? svc.Tracker.BestLap : double.NaN;
                break;
            case "PersonalBest":
                if (s.DeltaToBestOk) delta = s.DeltaToBest;
                refLap = s.LapBestTime > 0 ? s.LapBestTime : double.NaN;
                break;
            case "Optimal":
                if (s.DeltaToOptimalOk) delta = s.DeltaToOptimal;
                refLap = svc.Tracker.OptimalLap;
                break;
            default:
                var samples = svc.ReferenceSamples;
                delta = LapMath.LiveDelta(samples, s.LapDistPct, s.LapCurrentTime) ?? double.NaN;
                if (LapMath.HasTiming(samples)) refLap = samples[^1].ElapsedSeconds;
                break;
        }

        _trend.Add(now, delta);
        DeltaBarCtl.SetDelta(delta);
        Set(DeltaText, DashboardFormat.Delta(delta));
        DeltaText.Foreground = double.IsNaN(delta) ? Muted : delta <= 0 ? DashPalette.Green : DashPalette.Red;

        var rate = _trend.Rate();
        if (double.IsNaN(delta) || Math.Abs(rate) < 0.05) { Set(TrendIcon, ""); }
        else if (rate < 0) { Set(TrendIcon, "\uE74A"); TrendIcon.Foreground = DashPalette.Green; }   // zaman kazanıyor
        else { Set(TrendIcon, "\uE74B"); TrendIcon.Foreground = DashPalette.Red; }                   // kaybediyor

        var best = svc.Tracker.BestLap > 0 ? svc.Tracker.BestLap : s.LapBestTime;
        Set(LapNowText, DashboardFormat.Lap(s.LapCurrentTime));
        Set(LapLastText, DashboardFormat.Lap(s.LapLastTime));
        Set(LapBestText, DashboardFormat.Lap(best));
        Set(LapPredText, DashboardFormat.Lap(refLap + delta));
    }

    private void UpdateSectors(TelemetrySnapshot s, SessionSummary? session)
    {
        var tr = _services!.Tracker;
        var live = tr.Live;
        var n = Math.Max(session?.SectorStarts.Count > 0 ? session.SectorStarts.Count : 3, tr.BestSectors.Count);
        SectorBarCtl.Update(SectorLogic.States(n, live.CompletedSectors, tr.BestSectors), live.SectorIndex);
    }

    // ---------- Koç şeridi ----------

    private void ShowCue(CoachCue cue)
    {
        if (string.IsNullOrWhiteSpace(cue.Text)) return;
        var c = cue.Kind switch
        {
            CueKind.Good => DashPalette.Green,
            CueKind.Warning => DashPalette.Amber,
            CueKind.Critical => DashPalette.Red,
            CueKind.Spotter => DashPalette.Purple,
            _ => DashPalette.Blue,
        };
        CueBorder.BorderBrush = c;
        CueText.Text = cue.Text;
        CueBorder.Opacity = 1;
        CueBorder.Visibility = Visibility.Visible;
        _cueAtMs = Environment.TickCount64;
    }

    private void UpdateCueFade(long nowMs)
    {
        if (CueBorder.Visibility != Visibility.Visible) return;
        var age = nowMs - _cueAtMs;
        if (age >= 6000) { CueBorder.Visibility = Visibility.Collapsed; return; }
        CueBorder.Opacity = age < 5000 ? 1 : (6000 - age) / 1000.0;
    }

    // ---------- Yavaş kare (~4 Hz) ----------

    private void OnSlowFrame(TelemetrySnapshot s)
    {
        if (!IsVisible || _services == null) return;
        var hub = _services.Hub;
        var session = hub.Session;

        // Oturum
        Set(_sType, DashboardFormat.SessionType(session?.SessionType));
        Set(_sState, DashboardFormat.SessionState(s.SessionState));
        var rem = DashboardFormat.Remaining(s.SessionTimeRemain);
        var lapsRem = DashboardFormat.LapsRemaining(s.SessionLapsRemain);
        Set(_sRemain, rem ?? (lapsRem != null ? lapsRem + " tur" : "—"));
        Set(_sLap, s.Lap > 0 ? s.Lap.ToString() : "—");
        var n = hub.Cars.Count;
        Set(_sPos, s.PlayerPosition > 0 ? (n > 0 ? $"P{s.PlayerPosition}/{n}" : $"P{s.PlayerPosition}") : "—");
        Set(_sClass, s.PlayerClassPosition > 0 ? $"P{s.PlayerClassPosition}" : "—");
        var limit = session?.IncidentLimit ?? -1;
        Set(_sInc, DashboardFormat.Incidents(s.Incidents, limit));
        _sInc.Foreground = DashboardFormat.IncidentLevel(s.Incidents, limit) switch
        {
            0 => DashPalette.Green, 1 => DashPalette.Amber, 2 => DashPalette.Red, _ => Muted,
        };

        // Yakıt
        var plan = FuelCalculator.Compute(_services.Tracker.Laps, s, session, _services.Settings.FuelMarginLaps);
        var fuel = double.IsNaN(plan.FuelL) ? s.FuelLevelL : plan.FuelL;
        Set(_fL, fuel > 0 ? fuel.ToString("0.0") : "—");
        Set(_fPct, s.FuelLevelPct > 0 ? $"{s.FuelLevelPct * 100:0}" : "—");
        Set(_fLaps, double.IsNaN(plan.LapsOfFuel) ? "—" : plan.LapsOfFuel.ToString("0.0"));
        Set(_fAdd, double.IsNaN(plan.FuelToAddL) ? "—" : Math.Max(0, plan.FuelToAddL).ToString("0.0"));
        _fAdd.Foreground = !double.IsNaN(plan.FuelToAddL) && plan.FuelToAddL > 0 ? DashPalette.Amber : Muted;
        _fLaps.Foreground = !double.IsNaN(plan.LapsOfFuel) && plan.LapsOfFuel < 2 ? DashPalette.Red : Muted;
        FuelBarFill.Width = Math.Max(0, FuelBarHost.ActualWidth * Math.Clamp(s.FuelLevelPct, 0, 1));
        FuelBarFill.Background = s.FuelLevelPct is > 0 and < 0.15 ? DashPalette.Red : DashPalette.Green;

        // Lastik
        Tires.SetTires(s.Tires);

        // Araç
        var w = EngineWarningDecoder.Decode(s.EngineWarnings);
        Temp(_cWater, s.WaterTempC, w.Water); Temp(_cOil, s.OilTempC, w.OilTemp);
        Set(_cOilP, s.OilPressBar > 0 ? s.OilPressBar.ToString("0.0") : "—"); _cOilP.Foreground = w.OilPressure ? DashPalette.Red : Muted;
        Set(_cVolt, s.Voltage > 0 ? s.Voltage.ToString("0.0") : "—");
        Opt(_cBbBox, _cBb, s.BrakeBias > 0, s.BrakeBias.ToString("0.0"));
        Opt(_cTcBox, _cTc, s.TractionControl > 0, s.TractionControl.ToString("0"));
        Opt(_cAbsBox, _cAbs, s.AbsSetting > 0, s.AbsSetting.ToString("0"));
        _cAbs.Foreground = s.AbsActive ? DashPalette.Amber : Muted;
        Opt(_cDrsBox, _cDrs, s.DrsStatus > 0, s.DrsStatus switch { 2 => "HAZIR", 3 => "AÇIK", _ => "—" });
        _cDrs.Foreground = s.DrsStatus == 3 ? DashPalette.Green : s.DrsStatus == 2 ? DashPalette.Amber : Muted;
        Opt(_cP2pBox, _cP2p, s.PushToPassCount >= 0, s.PushToPassCount.ToString());
        _cP2p.Foreground = s.PushToPassActive ? DashPalette.Green : Muted;
        if (w.Stalled) { Set(_cVolt, "DURDU"); _cVolt.Foreground = DashPalette.Red; } else _cVolt.Foreground = Muted;

        // Hava
        Set(_wAir, $"{s.AirTempC:0.0}"); Set(_wTrack, $"{s.TrackTempC:0.0}");
        Set(_wWet, WetnessText.Of(s.TrackWetness));
        _wWet.Foreground = s.TrackWetness >= 5 ? DashPalette.Blue : s.TrackWetness >= 3 ? DashPalette.Amber : Muted;
        Set(_wRain, $"{s.Precipitation * 100:0}"); Set(_wHum, $"{s.RelativeHumidity * 100:0}");
        Set(_wWind, s.WindVelMs.ToString("0.0"));
        var ang = Math.Round((s.WindDirRad - s.YawNorthRad) * 180 / Math.PI + 180);
        if (double.IsNaN(_lastWindAngle) || Math.Abs(ang - _lastWindAngle) >= 1) { _windRot.Angle = ang; _lastWindAngle = ang; }
        Set(_wSky, s.Precipitation > 0.05 ? "\uE9C9" : s.Skies == 0 ? "\uE706" : "\uE753");

        // Sistem
        Set(_yFps, s.FrameRate > 0 ? s.FrameRate.ToString("0") : "—");
        Set(_yLat, s.ChanLatency > 0 ? (s.ChanLatency * 1000).ToString("0") : "—");
        Set(_yCpu, $"{s.CpuUsage * 100:0}"); Set(_yGpu, $"{s.GpuUsage * 100:0}");
        _yLat.Foreground = s.ChanLatency * 1000 > 50 ? DashPalette.Amber : Muted;
    }

    private static void Temp(TextBlock t, double c, bool warn)
    {
        Set(t, c > 0 ? c.ToString("0") : "—");
        t.Foreground = warn ? DashPalette.Red : Muted;
    }

    private static void Opt(StackPanel box, TextBlock t, bool show, string text)
    {
        var vis = show ? Visibility.Visible : Visibility.Collapsed;
        if (box.Visibility != vis) box.Visibility = vis;
        if (show) Set(t, text);
    }

    // ---------- Yardımcılar ----------

    private static void Set(TextBlock t, string s) { if (t.Text != s) t.Text = s; }

    private static void Lamp(Border b, TextBlock icon, TextBlock text, bool on, Brush color)
    {
        var bg = on ? color : (Brush)DashPalette.Track;
        if (!ReferenceEquals(b.Background, bg)) b.Background = bg;
        var fg = on ? Brushes.Black : DimLamp;
        if (!ReferenceEquals(icon.Foreground, fg)) { icon.Foreground = fg; text.Foreground = fg; }
    }

    private void FuelBarHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var pct = _services?.Hub.Latest?.FuelLevelPct ?? 0;
        FuelBarFill.Width = Math.Max(0, e.NewSize.Width * Math.Clamp(pct, 0, 1));
    }

    // ---------- Delta referansı ----------

    private void Pill_Checked(object sender, RoutedEventArgs e)
    {
        if (_syncing || _services == null || sender is not RadioButton { Tag: string tag }) return;
        if (_services.Settings.DeltaReference == tag) return;
        _services.Settings.DeltaReference = tag;
        _services.Settings.NotifyChanged();
    }

    private void SyncPills()
    {
        if (_services == null) return;
        _syncing = true;
        var r = _services.Settings.DeltaReference;
        PillStored.IsChecked = r is not ("SessionBest" or "PersonalBest" or "Optimal");
        PillSession.IsChecked = r == "SessionBest";
        PillPersonal.IsChecked = r == "PersonalBest";
        PillOptimal.IsChecked = r == "Optimal";
        _syncing = false;
        _trend.Reset();
    }
}
