using System.Windows.Threading;
using PitWall.Models;

namespace PitWall.Services;

/// <summary>
/// Telemetri thread'inden gelen 60 Hz veriyi UI thread'ine seyrelterek dağıtır.
/// <see cref="Post"/> her thread'den çağrılabilir; en son kare tutulur, UI zamanlayıcısı (varsayılan 30 Hz) yalnızca en yenisini yayınlar.
/// Tüm olaylar UI thread'inde tetiklenir.
/// </summary>
public sealed class LiveHub
{
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _timer;
    private TelemetrySnapshot? _pending;
    private IReadOnlyList<CarState>? _pendingCars;
    private long _frames;

    /// <summary>Kare olayı (~UiHz).</summary>
    public event Action<TelemetrySnapshot>? Frame;
    /// <summary>Yavaş kare (~4 Hz): tablolar, metin ağırlıklı paneller için.</summary>
    public event Action<TelemetrySnapshot>? SlowFrame;
    /// <summary>Araç listesi değişti (≤ 20 Hz).</summary>
    public event Action<IReadOnlyList<CarState>>? CarsUpdated;
    public event Action<SessionSummary>? SessionChanged;
    public event Action<bool>? ConnectionChanged;
    /// <summary>Oturumda bir tur bitti (geçerli ya da değil).</summary>
    public event Action<LapRecord>? LapCompleted;
    /// <summary>Koç/spotter mesajı.</summary>
    public event Action<CoachCue>? CueRaised;

    public TelemetrySnapshot? Latest { get; private set; }
    public IReadOnlyList<CarState> Cars { get; private set; } = [];
    public SessionSummary? Session { get; private set; }
    public bool IsConnected { get; private set; }
    public CoachCue? LastCue { get; private set; }

    public LiveHub(Dispatcher dispatcher, int uiHz = 30)
    {
        _dispatcher = dispatcher;
        _timer = new DispatcherTimer(DispatcherPriority.Render, dispatcher);
        _timer.Tick += (_, _) => Flush();
        UiHz = uiHz;
        _timer.Start();
    }

    private int _uiHz;
    /// <summary>UI yenileme hızı (10..60).</summary>
    public int UiHz
    {
        get => _uiHz;
        set
        {
            _uiHz = Math.Clamp(value, 10, 60);
            _timer.Interval = TimeSpan.FromMilliseconds(1000.0 / _uiHz);
        }
    }

    /// <summary>Kaç karede bir SlowFrame (≈4 Hz).</summary>
    private int SlowDivider => Math.Max(1, _uiHz / 4);

    /// <summary>Her thread'den: yeni kare.</summary>
    public void Post(TelemetrySnapshot snapshot)
    {
        if (snapshot.Cars != null) Volatile.Write(ref _pendingCars, snapshot.Cars);
        Volatile.Write(ref _pending, snapshot);
    }

    public void PostSession(SessionSummary session) =>
        Invoke(() => { Session = session; SessionChanged?.Invoke(session); });

    public void PostConnection(bool connected) =>
        Invoke(() =>
        {
            if (IsConnected == connected) return;
            IsConnected = connected;
            ConnectionChanged?.Invoke(connected);
        });

    public void PostLap(LapRecord lap) => Invoke(() => LapCompleted?.Invoke(lap));

    public void PostCue(CoachCue cue) => Invoke(() => { LastCue = cue; CueRaised?.Invoke(cue); });

    /// <summary>Bekleyen kareyi hemen yayınlar (UI thread). Zamanlayıcı ve ekran görüntüsü testi kullanır.</summary>
    public void Flush()
    {
        var s = Interlocked.Exchange(ref _pending, null);
        if (s == null) return;
        Latest = s;

        var cars = Interlocked.Exchange(ref _pendingCars, null);
        if (cars != null)
        {
            Cars = cars;
            CarsUpdated?.Invoke(cars);
        }

        Frame?.Invoke(s);
        if (++_frames % SlowDivider == 0) SlowFrame?.Invoke(s);
    }

    /// <summary>Yavaş kareyi zorla tetikler (ekran görüntüsü testi).</summary>
    public void ForceSlowFrame()
    {
        if (Latest != null) SlowFrame?.Invoke(Latest);
    }

    private void Invoke(Action action)
    {
        if (_dispatcher.CheckAccess()) action();
        else _dispatcher.BeginInvoke(action);
    }
}
