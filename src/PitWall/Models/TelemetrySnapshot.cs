namespace PitWall.Models;

/// <summary>
/// Tek bir telemetri karesi (iRacing 60 Hz). Konumsal alanlar eski sürümden; yeni alanlar init özellikleri olarak eklenir,
/// böylece eski kurucu çağrıları (testler) bozulmaz. Okunamayan değişkenler 0/false kalır.
/// </summary>
public sealed record TelemetrySnapshot(
    double SpeedKph,
    double Rpm,
    int Gear,
    double Throttle,
    double Brake,
    double Clutch,
    double SteeringAngleDeg,
    double SteeringTorqueNm,
    double SteeringPctTorque,
    int Lap,
    double LapDistPct,
    double LapCurrentTime,
    double LapLastTime,
    double LapBestTime,
    double FuelLevelPct,
    double LatAccelG,
    double LongAccelG,
    bool IsOnTrack,
    double SessionTime,
    bool OnPitRoad = false,
    double Lat = 0,
    double Lon = 0,
    IReadOnlyList<CarState>? Cars = null)
{
    // ---------- Motor / araç ----------
    /// <summary>FuelLevel (litre).</summary>
    public double FuelLevelL { get; init; }
    /// <summary>FuelUsePerHour (kg/saat).</summary>
    public double FuelUsePerHourKg { get; init; }
    public double WaterTempC { get; init; }
    public double OilTempC { get; init; }
    public double OilPressBar { get; init; }
    public double FuelPressBar { get; init; }
    public double Voltage { get; init; }
    /// <summary>irsdk_EngineWarnings: 0x01 su sıcaklığı, 0x02 yakıt basıncı, 0x04 yağ basıncı, 0x08 motor durdu, 0x10 pit limitörü, 0x20 devir limitörü, 0x40 yağ sıcaklığı.</summary>
    public int EngineWarnings { get; init; }
    public bool PitLimiterOn => (EngineWarnings & 0x10) != 0;
    public bool RevLimiterOn => (EngineWarnings & 0x20) != 0;
    /// <summary>dcBrakeBias (%), araçta yoksa 0.</summary>
    public double BrakeBias { get; init; }
    /// <summary>dcTractionControl ayarı, yoksa 0.</summary>
    public double TractionControl { get; init; }
    /// <summary>dcABS ayarı, yoksa 0.</summary>
    public double AbsSetting { get; init; }
    /// <summary>BrakeABSactive.</summary>
    public bool AbsActive { get; init; }
    /// <summary>SteeringWheelMaxForceNm (FFB ölçeği).</summary>
    public double SteeringMaxForceNm { get; init; }
    /// <summary>DRS_Status: 0 kapalı, 1 bölgede/hazır değil, 2 kullanılabilir, 3 açık.</summary>
    public int DrsStatus { get; init; }
    /// <summary>P2P_Count, yoksa -1.</summary>
    public int PushToPassCount { get; init; } = -1;
    public bool PushToPassActive { get; init; }

    // ---------- Oturum ----------
    public int SessionNum { get; init; }
    /// <summary>irsdk_SessionState: 0 geçersiz, 1 araca bin, 2 ısınma, 3 tören turu, 4 yarış, 5 dama, 6 soğuma.</summary>
    public int SessionState { get; init; }
    /// <summary>irsdk_Flags bit alanı (bkz. FlagBits).</summary>
    public int SessionFlags { get; init; }
    /// <summary>Saniye; negatif ya da çok büyükse süre sınırsız.</summary>
    public double SessionTimeRemain { get; init; } = -1;
    /// <summary>SessionLapsRemainEx; 32767 = sınırsız.</summary>
    public int SessionLapsRemain { get; init; } = 32767;
    public int SessionLapsTotal { get; init; } = 32767;
    public double SessionTimeTotal { get; init; } = -1;
    /// <summary>Simdeki gün içi saat (saniye).</summary>
    public double SessionTimeOfDay { get; init; }
    public int LapCompleted { get; init; }
    public int PlayerPosition { get; init; }
    public int PlayerClassPosition { get; init; }
    /// <summary>PlayerCarMyIncidentCount.</summary>
    public int Incidents { get; init; }
    public int TeamIncidents { get; init; }
    /// <summary>irsdk_TrkLoc: -1 dünyada değil, 0 pist dışı, 1 pit boksu, 2 pite yaklaşıyor, 3 pistte.</summary>
    public int PlayerTrackSurface { get; init; } = 3;
    public int PlayerTrackSurfaceMaterial { get; init; }
    public bool IsOffTrack => PlayerTrackSurface == 0;
    /// <summary>irsdk_CarLeftRight: 0 kapalı, 1 temiz, 2 solda, 3 sağda, 4 iki yanda, 5 solda iki, 6 sağda iki.</summary>
    public int CarLeftRight { get; init; }
    public bool InPitStall { get; init; }
    public bool PitstopActive { get; init; }
    /// <summary>PitSvFlags: 0x01 LF, 0x02 RF, 0x04 LR, 0x08 RR lastik, 0x10 yakıt, 0x20 cam, 0x40 hızlı tamir.</summary>
    public int PitServiceFlags { get; init; }
    public double PitServiceFuelL { get; init; }
    public double PitRepairLeftS { get; init; }
    public double PitOptRepairLeftS { get; init; }
    public int FastRepairAvailable { get; init; }
    public int FastRepairUsed { get; init; }
    public bool IsReplayPlaying { get; init; }
    public bool IsInGarage { get; init; }
    public int CamCarIdx { get; init; } = -1;
    /// <summary>Telsizde konuşan araç, yoksa -1.</summary>
    public int RadioTransmitCarIdx { get; init; } = -1;
    /// <summary>DisplayUnits: 0 imperial, 1 metrik.</summary>
    public int DisplayUnits { get; init; } = 1;

    // ---------- iRacing'in kendi deltaları (s) ----------
    public double DeltaToBest { get; init; }
    public bool DeltaToBestOk { get; init; }
    public double DeltaToOptimal { get; init; }
    public bool DeltaToOptimalOk { get; init; }
    public double DeltaToSessionBest { get; init; }
    public bool DeltaToSessionBestOk { get; init; }
    public double DeltaToSessionOptimal { get; init; }
    public bool DeltaToSessionOptimalOk { get; init; }
    public double DeltaToSessionLast { get; init; }
    public bool DeltaToSessionLastOk { get; init; }

    // ---------- Hava ----------
    public double AirTempC { get; init; }
    public double TrackTempC { get; init; }
    /// <summary>0..1.</summary>
    public double RelativeHumidity { get; init; }
    public double WindVelMs { get; init; }
    /// <summary>Rüzgârın geldiği yön, radyan (kuzey = 0, saat yönü).</summary>
    public double WindDirRad { get; init; }
    /// <summary>0..1.</summary>
    public double FogLevel { get; init; }
    /// <summary>0..1.</summary>
    public double Precipitation { get; init; }
    /// <summary>irsdk_TrackWetness: 0 bilinmiyor, 1 kuru, 2 çoğunlukla kuru, 3 çok hafif ıslak, 4 hafif ıslak, 5 orta ıslak, 6 çok ıslak, 7 aşırı ıslak.</summary>
    public int TrackWetness { get; init; }
    /// <summary>0 açık, 1 parçalı, 2 çok bulutlu, 3 kapalı.</summary>
    public int Skies { get; init; }
    public bool DeclaredWet { get; init; }

    // ---------- Hareket ----------
    public double VertAccelG { get; init; }
    /// <summary>rad/s.</summary>
    public double YawRate { get; init; }
    /// <summary>Kuzeye göre burun yönü (rad).</summary>
    public double YawNorthRad { get; init; }
    public double PitchRad { get; init; }
    public double RollRad { get; init; }

    // ---------- Lastikler ----------
    public TireSet? Tires { get; init; }

    // ---------- Sistem ----------
    public double FrameRate { get; init; }
    /// <summary>0..1.</summary>
    public double CpuUsage { get; init; }
    /// <summary>0..1.</summary>
    public double GpuUsage { get; init; }
    /// <summary>Saniye.</summary>
    public double ChanLatency { get; init; }
    /// <summary>0..1.</summary>
    public double ChanQuality { get; init; }
}

/// <summary>Bir lastiğin sol/orta/sağ (iç-dış araç tarafına göre değil, lastiğin kendi L/M/R'si) değerleri. Sıcaklık °C, aşınma 0..1 (1 = yeni), basınç kPa.</summary>
public sealed record TireCorner(
    double TempL, double TempM, double TempR,
    double WearL, double WearM, double WearR,
    double PressureKpa, double ColdPressureKpa)
{
    public double TempAvg => (TempL + TempM + TempR) / 3;
    public double WearMin => Math.Min(WearL, Math.Min(WearM, WearR));
    public bool HasTemps => TempL != 0 || TempM != 0 || TempR != 0;
}

public sealed record TireSet(TireCorner LF, TireCorner RF, TireCorner LR, TireCorner RR)
{
    /// <summary>Değerlerin canlı mı yoksa son pit girişinden mi geldiği (iRacing çoğu lastik değerini yalnızca pitte günceller).</summary>
    public bool IsLive { get; init; }
    /// <summary>LF/RF/LR/RR sırası.</summary>
    public IReadOnlyList<TireCorner> All => [LF, RF, LR, RR];
}

/// <summary>irsdk_Flags bitleri.</summary>
public static class FlagBits
{
    public const int Checkered = 0x0001;
    public const int White = 0x0002;
    public const int Green = 0x0004;
    public const int Yellow = 0x0008;
    public const int Red = 0x0010;
    public const int Blue = 0x0020;
    public const int Debris = 0x0040;
    public const int Crossed = 0x0080;
    public const int YellowWaving = 0x0100;
    public const int OneLapToGreen = 0x0200;
    public const int GreenHeld = 0x0400;
    public const int TenToGo = 0x0800;
    public const int FiveToGo = 0x1000;
    public const int RandomWaving = 0x2000;
    public const int Caution = 0x4000;
    public const int CautionWaving = 0x8000;
    public const int Black = 0x010000;
    public const int Disqualify = 0x020000;
    public const int Servicible = 0x040000;
    public const int Furled = 0x080000;
    public const int Repair = 0x100000;
    public const int StartHidden = 0x10000000;
    public const int StartReady = 0x20000000;
    public const int StartSet = 0x40000000;
    public const int StartGo = unchecked((int)0x80000000);
}

/// <summary>Oturum bilgisi (iRacing session YAML'ından). Değişince yeniden yayınlanır.</summary>
public sealed record SessionSummary(string TrackName, string CarName, double TrackLengthM = 0)
{
    public int SubSessionId { get; init; }
    public int SessionNum { get; init; }
    /// <summary>"Practice", "Qualify", "Lone Qualify", "Race", "Warmup", "Offline Testing"...</summary>
    public string SessionType { get; init; } = "";
    public string SessionName { get; init; } = "";
    public bool IsRace => SessionType.Contains("Race", StringComparison.OrdinalIgnoreCase);
    public bool IsQualify => SessionType.Contains("Qual", StringComparison.OrdinalIgnoreCase);
    /// <summary>-1 = sınırsız.</summary>
    public int SessionLaps { get; init; } = -1;
    /// <summary>Saniye; -1 = sınırsız.</summary>
    public double SessionTimeSeconds { get; init; } = -1;
    public string TrackConfig { get; init; } = "";
    public string TrackCity { get; init; } = "";
    public string TrackCountry { get; init; } = "";
    public double PitSpeedLimitKph { get; init; }
    /// <summary>Depo kapasitesi (litre), kısıtlama yüzdesi uygulanmış.</summary>
    public double FuelMaxL { get; init; }
    public double FuelKgPerL { get; init; } = 0.75;
    public double ShiftRpmFirst { get; init; }
    public double ShiftRpmShift { get; init; }
    public double ShiftRpmLast { get; init; }
    public double ShiftRpmBlink { get; init; }
    public double RedlineRpm { get; init; }
    public double IdleRpm { get; init; }
    public double CarEstLapTime { get; init; }
    /// <summary>-1 = sınırsız.</summary>
    public int IncidentLimit { get; init; } = -1;
    public int FastRepairsLimit { get; init; } = -1;
    public int PlayerCarIdx { get; init; } = -1;
    public IReadOnlyList<DriverInfo> Drivers { get; init; } = [];
    /// <summary>Sektör başlangıçları (tur yüzdesi, 0 ile başlar). Boşsa 3 eşit sektör varsayılır.</summary>
    public IReadOnlyList<double> SectorStarts { get; init; } = [];
    /// <summary>Bu oturumun sonuç tablosu (iRacing doldurdukça).</summary>
    public IReadOnlyList<SessionResult> Results { get; init; } = [];
    /// <summary>Sıralama turu/ızgara: carIdx → başlangıç sırası (1 tabanlı). Bilinmiyorsa boş.</summary>
    public IReadOnlyDictionary<int, int> GridPositions { get; init; } = new Dictionary<int, int>();
    public bool IsMulticlass => Drivers.Select(d => d.ClassId).Distinct().Count() > 1;
    public DriverInfo? Player => Drivers.FirstOrDefault(d => d.IsPlayer);
}

public sealed record DriverInfo(int CarIdx, string Number, string Name, string ClassName, int ClassColor, bool IsPlayer)
{
    public int ClassId { get; init; }
    public int IRating { get; init; }
    /// <summary>"A 4.99" gibi.</summary>
    public string License { get; init; } = "";
    public int LicenseColor { get; init; }
    public string TeamName { get; init; } = "";
    public string CarName { get; init; } = "";
    public double ClassEstLapTime { get; init; }
    public bool IsSpectator { get; init; }
    public bool IsPaceCar { get; init; }
}

public sealed record SessionResult(int CarIdx, int Position, int ClassPosition, int LapsComplete, double FastestTime, double LastTime, int Incidents)
{
    public string ReasonOut { get; init; } = "";
    public int LapsLed { get; init; }
    public int FastestLap { get; init; }
}

/// <summary>Oturumdaki bir aracın anlık durumu. Konum yalnızca tur yüzdesi olarak bilinir.</summary>
public sealed record CarState(
    int CarIdx,
    string Number,
    string Name,
    string ClassName,
    int ClassColor,
    int Position,
    int ClassPosition,
    int Lap,
    double LapDistPct,
    bool OnPitRoad,
    bool OnTrack,
    bool IsPlayer,
    double LastLapTime,
    double BestLapTime)
{
    /// <summary>CarIdxEstTime: bulunduğu noktaya S/F'den tahmini varış süresi (s).</summary>
    public double EstTime { get; init; }
    /// <summary>CarIdxF2Time: yarışta lidere süre farkı, diğer oturumlarda en hızlı tur.</summary>
    public double F2Time { get; init; }
    public int Gear { get; init; }
    public double Rpm { get; init; }
    /// <summary>irsdk_TrkLoc.</summary>
    public int TrackSurface { get; init; } = 3;
    public int LapCompleted { get; init; }
    public int ClassId { get; init; }
    public int IRating { get; init; }
    public string License { get; init; } = "";
    public int LicenseColor { get; init; }
    public string TeamName { get; init; } = "";
    public int TireCompound { get; init; } = -1;
    /// <summary>CarIdxSessionFlags (siyah/mavi bayrak vb.).</summary>
    public int SessionFlags { get; init; }
    public int P2PCount { get; init; } = -1;
    public int FastRepairsUsed { get; init; }
    public double ClassEstLapTime { get; init; }
    /// <summary>Toplam ilerleme (tamamlanan tur + tur yüzdesi).</summary>
    public double Progress => LapCompleted + LapDistPct;
}
