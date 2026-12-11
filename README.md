# PitWall

**English** · [Türkçe](#pitwall-türkçe)

Real-time telemetry dashboard and lap comparison tool for **iRacing**. A WPF desktop app on .NET 10.

<!-- Add a screenshot or GIF here, e.g. docs/screenshot.png showing the live tab and a lap comparison. -->
![PitWall screenshot](docs/screenshot.png)

## What it does

- Reads live telemetry from iRacing's shared memory interface: speed, RPM, gear, throttle/brake, steering torque (FFB), lap times, fuel.
- Shows throttle/brake, steering torque and speed on live charts.
- Saves only complete, clean laps to a SQLite database (partial laps, pit laps and laps with gaps are skipped). Every sample stores lap distance and elapsed time.
- Compares two saved laps on speed, throttle, brake, RPM or steering, and draws a delta chart (time gap in seconds) across the lap.
- On the live tab, shows the running delta against your best saved lap for the same track and car.
- Marks the best lap with ★ in the lap list, with filtering, CSV export and delete.

> **Note:** iRacing doesn't broadcast UDP telemetry like rFactor or ACC. It exposes its data through a memory-mapped file, so PitWall uses the [IRSDKSharper](https://github.com/mherbold/IRSDKSharper) library instead of a UDP socket.

## Requirements

- Windows, .NET 10 SDK
- Shared memory telemetry enabled in iRacing, in `Documents/iRacing/app.ini`:
  ```
  irsdkEnableMem=1
  ```

## Running

```bash
dotnet run --project src/PitWall/PitWall.csproj
```

The app also opens while iRacing is closed. The connection state is shown in the top bar, and it connects automatically when the sim starts.

## Data

Laps are stored in `%LOCALAPPDATA%\PitWall\pitwall.db` (SQLite), in the `Sessions`, `Laps` and `LapSamples` tables.

## Architecture

- `Services/TelemetryService` reads the sim; `LapRecorder` turns samples into validated laps.
- `Services/LapMath` holds the pure calculations (interpolation, delta, CSV), with no UI or database dependency.
- `Services/LapDatabaseService` handles SQLite storage.
- `ViewModels/MainViewModel` binds it all to the UI (MVVM).

## Tech

- IRSDKSharper: iRacing shared memory access
- LiveChartsCore.SkiaSharpView.WPF: live charts
- Microsoft.Data.Sqlite: lap storage

## Tests

```bash
dotnet test tests/PitWall.Tests
```

21 unit tests for LapMath, LapRecorder and LapDatabaseService. No sim needed.

## License

MIT

---

# PitWall (Türkçe)

[English](#pitwall) · **Türkçe**

**iRacing** için gerçek zamanlı telemetri paneli ve tur karşılaştırma aracı. WPF (.NET 10) masaüstü uygulaması.

![PitWall ekran görüntüsü](docs/screenshot.png)

## Ne yapar

- iRacing'in paylaşımlı bellek (shared memory) arayüzünden canlı telemetri okur: hız, RPM, vites, gaz/fren, direksiyon torku (FFB), tur zamanları, yakıt.
- Gaz/fren, direksiyon torku ve hızı canlı grafiklerde gösterir.
- Yalnızca eksiksiz, temiz turları SQLite veritabanına kaydeder (kısmi, pit'li ve boşluklu turlar atlanır). Her örnek tur mesafesi ve geçen süre içerir.
- Kayıtlı iki turu hız, gaz, fren, RPM veya direksiyon grafiğinde karşılaştırır; tur boyunca delta (saniye farkı) grafiği çizer.
- Canlı sekmede, aynı pist ve araçtaki en iyi kayıtlı tura göre anlık delta gösterir.
- Tur listesinde en iyi turu ★ ile işaretler; filtreleme, CSV dışa aktarma ve silme vardır.

> **Not:** iRacing, rFactor veya ACC gibi UDP telemetri yayını yapmaz; verilerini memory-mapped file üzerinden sunar. Bu yüzden UDP soket yerine [IRSDKSharper](https://github.com/mherbold/IRSDKSharper) kütüphanesi kullanılıyor.

## Gereksinimler

- Windows, .NET 10 SDK
- iRacing'de paylaşımlı bellek telemetrisi açık olmalı, `Documents/iRacing/app.ini` dosyasında:
  ```
  irsdkEnableMem=1
  ```

## Çalıştırma

```bash
dotnet run --project src/PitWall/PitWall.csproj
```

Uygulama iRacing kapalıyken de açılır. Bağlantı durumu üst çubukta görünür ve sim başladığında otomatik bağlanır.

## Veri

Turlar `%LOCALAPPDATA%\PitWall\pitwall.db` (SQLite) içinde, `Sessions`, `Laps` ve `LapSamples` tablolarında saklanır.

## Mimari

- `Services/TelemetryService` simden okur; `LapRecorder` örnekleri doğrulanmış turlara çevirir.
- `Services/LapMath` saf hesaplamaları tutar (enterpolasyon, delta, CSV); arayüze ve veritabanına bağımlı değildir.
- `Services/LapDatabaseService` SQLite kaydını yönetir.
- `ViewModels/MainViewModel` hepsini arayüze bağlar (MVVM).

## Teknoloji

- IRSDKSharper: iRacing paylaşımlı bellek erişimi
- LiveChartsCore.SkiaSharpView.WPF: canlı grafikler
- Microsoft.Data.Sqlite: tur kayıtları

## Test

```bash
dotnet test tests/PitWall.Tests
```

LapMath, LapRecorder ve LapDatabaseService için 21 birim test. Sim gerekmez.

## Lisans

MIT
