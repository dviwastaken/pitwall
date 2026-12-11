using PitWall.Models;
using PitWall.Services;
using PitWall.Services.Demo;
using Xunit;
using Xunit.Abstractions;

namespace PitWall.Tests;

public class DemoTests(ITestOutputHelper output)
{
    private sealed class Run
    {
        public readonly List<TelemetrySnapshot> Snaps = [];
        public readonly List<SessionSummary> Sessions = [];
        public int Connected, Disconnected;

        public Run(DemoTelemetrySource s)
        {
            s.Connected += () => Connected++;
            s.Disconnected += () => Disconnected++;
            s.SnapshotReceived += Snaps.Add;
            s.SessionInfoReceived += Sessions.Add;
        }
    }

    private static Run Pumped(int seed, int frames)
    {
        var src = new DemoTelemetrySource(seed);
        var run = new Run(src);
        src.Pump(frames);
        return run;
    }

    [Fact]
    public void Track_IsClosed_NotSelfIntersecting_AndRightSize()
    {
        var t = DemoTrack.Build();
        Assert.InRange(t.Length, 4200, 4800);
        Assert.InRange(t.Corners.Count, 10, 12);
        var gap = Math.Sqrt(Math.Pow(t.X[0] - t.X[t.N - 1], 2) + Math.Pow(t.Y[0] - t.Y[t.N - 1], 2));
        Assert.True(gap < 3, $"kapanma {gap:F1} m");
        var minD = double.MaxValue;
        for (var i = 0; i < t.N; i += 4)
            for (var j = i + 1; j < t.N; j += 4)
            {
                var sd = Math.Min(j - i, t.N - (j - i)) * t.Ds;
                if (sd < 200) continue;
                minD = Math.Min(minD, Math.Sqrt(Math.Pow(t.X[i] - t.X[j], 2) + Math.Pow(t.Y[i] - t.Y[j], 2)));
            }
        Assert.True(minD > 25, $"pist kendine {minD:F1} m yaklaşıyor");
        var d = new DemoDriver(t);
        output.WriteLine($"uzunluk {t.Length:F0} m, ideal tur {d.IdealLapTime:F1} s, min uzaklık {minD:F0} m");
        foreach (var c in t.Corners)
            output.WriteLine($"V{c.Number} R={c.Radius} fren={c.BrakeLenM:F0} m apex={d.BaseV[c.ApexIdx] * 3.6:F0} km/s");
    }

    [Fact]
    public void SameSeed_ProducesIdenticalStream()
    {
        var a = Pumped(11, 600).Snaps;
        var b = Pumped(11, 600).Snaps;
        Assert.Equal(600, a.Count);
        for (var i = 0; i < 600; i++)
        {
            Assert.Equal(a[i].SpeedKph, b[i].SpeedKph);
            Assert.Equal(a[i].Throttle, b[i].Throttle);
            Assert.Equal(a[i].Brake, b[i].Brake);
            Assert.Equal(a[i].LapDistPct, b[i].LapDistPct);
            Assert.Equal(a[i].Lat, b[i].Lat);
            Assert.Equal(a[i].SessionFlags, b[i].SessionFlags);
            Assert.Equal(a[i].Cars?.Count, b[i].Cars?.Count);
        }
    }

    [Fact]
    public void LongPump_CompletesLap_WithRealisticTime_AndSessionInfo()
    {
        var run = Pumped(7, 60 * 125);
        Assert.Equal(1, run.Connected);
        Assert.True(run.Sessions.Count >= 1);
        var si = run.Sessions[0];
        Assert.Equal("Demo Pist", si.TrackName);
        Assert.Equal(20, si.Drivers.Count);
        Assert.True(si.IsMulticlass);
        Assert.Equal(3, si.SectorStarts.Count);
        Assert.True(si.IsRace);

        var last = run.Snaps[^1];
        output.WriteLine($"LapLast {last.LapLastTime:F2} Lap {last.Lap} fuel {last.FuelLevelL:F1} P{last.PlayerPosition}");
        Assert.InRange(last.LapLastTime, 100, 115);
        Assert.True(last.LapBestTime > 0);
        Assert.True(run.Sessions.Count >= 2, "tur sonunda SessionSummary yeniden yayınlanmalı");
    }

    [Fact]
    public void Cars_ArriveEveryThirdFrame_AndFuelDecreases()
    {
        var run = Pumped(7, 60 * 40);
        var withCars = run.Snaps.Where(s => s.Cars != null).ToList();
        Assert.InRange(withCars.Count, run.Snaps.Count / 3 - 1, run.Snaps.Count / 3 + 1);
        Assert.Equal(20, withCars[^1].Cars!.Count);
        Assert.Single(withCars[^1].Cars!, c => c.IsPlayer);
        Assert.True(run.Snaps[^1].FuelLevelL < run.Snaps[0].FuelLevelL);
        Assert.All(run.Snaps, s => Assert.InRange(s.CarLeftRight, 0, 6));
        Assert.All(run.Snaps, s => Assert.True(s.Lat != 0 && s.Lon != 0));
    }

    [Fact]
    public void RaceFlow_ShowsFlags_Pit_AndRestarts()
    {
        var src = new DemoTelemetrySource(5);
        var run = new Run(src);
        src.Pump(60 * 2900);
        var flags = run.Snaps.Select(s => s.SessionFlags).ToList();
        Assert.Contains(flags, f => f != 0);
        Assert.Contains(flags, f => (f & FlagBits.Yellow) != 0);
        Assert.Contains(flags, f => (f & FlagBits.White) != 0);
        Assert.Contains(flags, f => (f & FlagBits.Checkered) != 0);
        Assert.Contains(run.Snaps, s => s.PitstopActive && s.InPitStall);
        Assert.Contains(run.Snaps, s => s.PitLimiterOn);
        Assert.Contains(run.Snaps, s => s.SessionState == 3);
        Assert.Contains(run.Snaps, s => s.SessionState == 5);
        Assert.True(run.Sessions.Select(x => x.SubSessionId).Distinct().Count() >= 2, "20 s sonra yeni yarış");
        Assert.All(run.Snaps, s => Assert.InRange(s.Brake, 0, 1));
        Assert.All(run.Snaps, s => Assert.InRange(s.Throttle, 0, 1));
        output.WriteLine($"fuel min {run.Snaps.Min(s => s.FuelLevelL):F1}, incident max {run.Snaps.Max(s => s.Incidents)}, " +
                         $"best {run.Snaps.Max(s => s.LapBestTime):F2}");
    }

    [Fact]
    public void StartStop_RaisesEvents_AndRunsInBackground()
    {
        using var src = new DemoTelemetrySource();
        var count = 0;
        var connected = new ManualResetEventSlim();
        src.Connected += connected.Set;
        src.SnapshotReceived += _ => Interlocked.Increment(ref count);
        var disc = 0;
        src.Disconnected += () => disc++;
        src.Start();
        Assert.True(connected.Wait(2000));
        Thread.Sleep(400);
        src.Stop();
        Assert.True(Volatile.Read(ref count) > 5);
        Assert.Equal(1, disc);
        Assert.False(src.IsConnected);
    }

    [Fact]
    public void DrivingLineView_RendersNormalAndDeltaMode()
    {
        var run = Pumped(7, 60 * 125);
        var lap = run.Snaps.Where(s => s.Lap == 1 && s.LapDistPct > 0.001 && s.LapCurrentTime > 0)
            .Select(s => new LapSamplePoint(s.LapDistPct, s.SpeedKph, s.Throttle, s.Brake, s.Rpm, s.Gear, s.SteeringAngleDeg, s.LapCurrentTime, s.Lat, s.Lon))
            .GroupBy(p => Math.Round(p.LapDistPct, 4)).Select(g => g.First()).OrderBy(p => p.LapDistPct).ToList();
        Assert.True(lap.Count > 1000);
        var reference = lap.Select(p => p with { ElapsedSeconds = p.ElapsedSeconds + 2 * Math.Sin(2 * Math.PI * p.LapDistPct) }).ToList();

        (int green, int red, int ink) Render(Action<Controls.DrivingLineView> setup)
        {
            (int, int, int) result = default;
            var t = new Thread(() =>
            {
                var v = new Controls.DrivingLineView { Width = 500, Height = 400 };
                setup(v);
                v.Measure(new System.Windows.Size(500, 400));
                v.Arrange(new System.Windows.Rect(0, 0, 500, 400));
                v.UpdateLayout();
                var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(500, 400, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                bmp.Render(v);
                var px = new byte[500 * 400 * 4];
                bmp.CopyPixels(px, 500 * 4, 0);
                int g = 0, r = 0, ink = 0;
                for (var i = 0; i < px.Length; i += 4)
                {
                    if (px[i + 3] > 200) ink++;
                    if (px[i + 3] > 200 && px[i + 1] > 150 && px[i + 2] < 90) g++;     // yeşil
                    if (px[i + 3] > 200 && px[i + 2] > 200 && px[i + 1] < 110) r++;     // kırmızı
                }
                result = (g, r, ink);
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start(); t.Join();
            return result;
        }

        var normal = Render(v => v.SetLine(lap, []));
        var delta = Render(v => { v.SetLine(reference, []); v.SetDeltaMode(lap, reference); });
        output.WriteLine($"normal ink={normal.ink} g={normal.green} r={normal.red}; delta ink={delta.ink} g={delta.green} r={delta.red}");
        Assert.True(normal.ink > 500);
        Assert.True(delta.green > 100 && delta.red > 100, "delta modu hem kazanç hem kayıp göstermeli");
    }
}
