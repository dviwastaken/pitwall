# PitWall

[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![WPF](https://img.shields.io/badge/UI-WPF-0078D4)](https://learn.microsoft.com/dotnet/desktop/wpf/)
[![Platform: Windows](https://img.shields.io/badge/platform-Windows-0078D4?logo=windows&logoColor=white)](#getting-started)
[![License: MIT](https://img.shields.io/badge/license-MIT-green.svg)](LICENSE)

**English** · [Türkçe](#türkçe)

A live telemetry dashboard, race engineer and driving coach for iRacing. WPF desktop app in C# / .NET 10.

![PitWall cockpit tab running in demo mode](docs/screenshot.png)

> The UI text is in Turkish. Screenshots are generated from the built-in demo mode, no iRacing needed.

## Features

- **Live cockpit**: shift lights, gear/speed/RPM, delta bar against four reference laps, radar and spotter, G-meter, pedal and force-feedback bars, fuel, tyres, weather.
- **Race awareness**: relative timing, multi-class standings, battle gaps, pit-exit position prediction, strength of field and estimated iRating change.
- **Lap recording and comparison**: clean laps are stored in SQLite; overlay any two laps on speed, throttle, brake, RPM or steering, with a time-delta chart and CSV export.
- **Driving-line map**: track outline coloured by throttle, partial throttle and brake, with a per-corner table and a live "BRAKE / THROTTLE" cue.
- **Driver improvement report**: skill scores and a ranked list of what to work on, each with an estimated time gain per corner. Computed locally.
- **Optional AI coach**: debrief and chat about a session through the Claude API or the Claude CLI, with an offline rule-based fallback. A live voice coach and spotter use Windows speech synthesis.
- **Demo mode**: a synthetic 20-car race that exercises every tab without the sim.

| Lap comparison | Driving line |
|---|---|
| ![Two laps overlaid with a delta chart](docs/screenshots/lap-comparison.png) | ![Track map coloured by throttle and brake](docs/screenshots/driving-line.png) |
| **Improvement report** | **Lap table** |
| ![Ranked improvement areas with estimated gains](docs/screenshots/improvement.png) | ![Sector times and lap statistics](docs/screenshots/laps.png) |

## Tech stack

| | |
|---|---|
| Language / runtime | C#, .NET 10 (`net10.0-windows10.0.19041.0`), nullable reference types |
| UI | WPF, custom dark theme |
| Telemetry | [IRSDKSharper](https://github.com/mherbold/IRSDKSharper) 1.3.0 (iRacing shared memory) |
| Charts | [LiveCharts2](https://livecharts.dev/) (`LiveChartsCore.SkiaSharpView.WPF` 2.0.5) |
| Storage | SQLite via `Microsoft.Data.Sqlite` 10.0.10, with schema migrations |
| AI coach (optional) | [Anthropic .NET SDK](https://www.nuget.org/packages/Anthropic) 13.16.0 or the `claude` CLI |
| Voice | `Windows.Media.SpeechSynthesis` |
| Secrets | API key encrypted with DPAPI (`ProtectedData`) |
| Tests | xUnit, 217 tests, no sim required |

## How it works

iRacing does not broadcast UDP telemetry; it exposes a shared-memory block, which IRSDKSharper reads.

```
iRacing shared memory ─▶ TelemetryService ─┐
                                           ├─▶ SessionTracker ─▶ SQLite
DemoTelemetrySource  ───────────────────────┘        │              ▲
        (both implement ITelemetrySource)            ▼              │
                                                   LiveHub ─▶ Views │
                                                                    │
                          Services/Coaching, Race, Live ◀───────────┘
```

- `ITelemetrySource` is the seam: `TelemetryService` (real sim) and `DemoTelemetrySource` (synthetic) produce the same `TelemetrySnapshot` stream, so the rest of the app cannot tell them apart.
- `SessionTracker` runs on the telemetry thread. It detects laps, sectors, fuel use, incidents and rival pit stops, records clean-lap samples through `LapRecorder`, and writes every lap to the database.
- `LiveHub` takes the 60 Hz stream and re-publishes it to the UI thread at a throttled rate (30 Hz frames, ~4 Hz slow frames for tables). Views only redraw while visible.
- `Services/Coaching` holds corner and lap metrics, the improvement engine, skill scoring, AI providers and the live coach. `Services/Race` and `Services/Live` hold relative, iRating, pit prediction, flags, shift lights and delta trend logic, kept as pure functions that the unit tests call directly.
- Laps are keyed by lap-distance percentage, which is what makes lap-to-lap and corner-by-corner comparison possible.

## Getting started

**Requirements**

- Windows 10/11 and the [.NET 10 SDK](https://dotnet.microsoft.com/download)
- For live data: iRacing with shared-memory telemetry enabled in `Documents/iRacing/app.ini`:
  ```
  irsdkEnableMem=1
  ```

**Build and run**

```bash
git clone https://github.com/dviwastaken/pitwall.git
cd pitwall
dotnet build
dotnet run --project src/PitWall/PitWall.csproj -- --demo   # no iRacing needed
dotnet run --project src/PitWall/PitWall.csproj             # live iRacing session
dotnet test tests/PitWall.Tests
```

Command line: `--demo`, `--live` (force the sim even if demo is enabled in settings), `--db <path>`, `--shots <folder>` (renders every tab from demo data to PNG and exits; this produced the screenshots above).

**AI coach (optional)**: Settings → AI Coach. Choose the Claude API (`ANTHROPIC_API_KEY`, `ant auth login`, or a key pasted into settings), the installed Claude CLI, or offline mode. Everything except the chat and debrief text runs locally.

User data lives in `%LOCALAPPDATA%\PitWall\` (`pitwall.db`, `settings.json`, `demo\pitwall-demo.db`).

**Status:** the demo source and the unit tests cover the whole pipeline, but the live iRacing connection has not been validated in a real session yet. Expect small fixes on first contact, for example the G-meter and wind-arrow directions.

## Roadmap

- [ ] Validate and tune against live iRacing sessions (G-meter, wind arrow, lap timing edge cases)
- [ ] English UI and localisation (the interface is Turkish today)
- [ ] GitHub Actions workflow running `dotnet test`
- [ ] Session export/import to share laps between machines

## Contact

[kerempekkirkac@proton.me](mailto:kerempekkirkac@proton.me) · [github.com/dviwastaken](https://github.com/dviwastaken)

Released under the [MIT License](LICENSE).

---

# Türkçe

iRacing için canlı telemetri paneli, yarış mühendisi ve sürüş koçu. C# / .NET 10 ile yazılmış WPF masaüstü uygulaması.

![PitWall kokpit sekmesi, demo modunda](docs/screenshot.png)

> Arayüz Türkçe. Ekran görüntüleri yerleşik demo modundan alındı, iRacing gerekmez.

## Özellikler

- **Canlı kokpit**: vites ışıkları, vites/hız/devir, dört referans tura göre delta çubuğu, radar ve spotter, G-metre, pedal ve direksiyon kuvveti çubukları, yakıt, lastik, hava.
- **Yarış farkındalığı**: relative, çok sınıflı sıralama, öndeki/arkadaki ile fark, pitten çıkış sırası tahmini, SOF ve tahmini iRating değişimi.
- **Tur kaydı ve karşılaştırma**: temiz turlar SQLite'a yazılır; iki tur hız, gaz, fren, devir ya da direksiyon üzerinde üst üste çizilir, zaman farkı grafiği ve CSV dışa aktarma vardır.
- **Sürüş çizgisi haritası**: pist gaz, kısmi gaz ve fren renkleriyle çizilir; viraj tablosu ve canlı "FREN / GAZ" ipucu içerir.
- **Sürücü gelişim raporu**: beceri puanları ve virajlara göre tahmini kazançla sıralanmış çalışma listesi. Yerelde hesaplanır.
- **İsteğe bağlı AI koç**: oturum yorumu ve sohbet için Claude API ya da Claude CLI, çevrimdışı kural tabanlı yedekle. Canlı sesli koç ve spotter Windows ses sentezini kullanır.
- **Demo modu**: sim olmadan tüm sekmeleri çalıştıran 20 araçlık sentetik yarış.

## Teknolojiler

C#, .NET 10 (`net10.0-windows10.0.19041.0`), WPF · IRSDKSharper 1.3.0 · LiveCharts2 2.0.5 · SQLite (`Microsoft.Data.Sqlite` 10.0.10, şema göçleriyle) · Anthropic .NET SDK 13.16.0 (isteğe bağlı) · `Windows.Media.SpeechSynthesis` · DPAPI ile şifrelenmiş API anahtarı · xUnit (217 test, sim gerekmez).

## Nasıl çalışır

iRacing UDP yayını yapmaz, paylaşımlı bellek bloğu sunar; IRSDKSharper bunu okur. `TelemetryService` (gerçek sim) ve `DemoTelemetrySource` (sentetik) aynı `ITelemetrySource` arayüzünü uygular. `SessionTracker` telemetri thread'inde turları, sektörleri, yakıtı, olayları ve rakip pit duraklarını çıkarır, temiz turları `LapRecorder` ile kaydeder, tüm turları veritabanına yazar. `LiveHub` 60 Hz akışı UI'ya seyreltilmiş (30 Hz kare, ~4 Hz yavaş kare) iletir. Koçluk, yarış ve canlı mantığı (`Services/Coaching`, `Race`, `Live`) saf fonksiyonlardır ve doğrudan birim testlenir. Turlar tur mesafesi yüzdesiyle anahtarlanır; tur ve viraj karşılaştırması buna dayanır.

## Başlarken

Gereksinimler: Windows 10/11 ve [.NET 10 SDK](https://dotnet.microsoft.com/download). Canlı veri için iRacing'de `Documents/iRacing/app.ini` içine `irsdkEnableMem=1` yazılmalı.

```bash
git clone https://github.com/dviwastaken/pitwall.git
cd pitwall
dotnet build
dotnet run --project src/PitWall/PitWall.csproj -- --demo   # iRacing gerekmez
dotnet run --project src/PitWall/PitWall.csproj             # canlı iRacing
dotnet test tests/PitWall.Tests
```

Komut satırı: `--demo`, `--live`, `--db <yol>`, `--shots <klasör>` (demo verisiyle her sekmeyi PNG'ye çizip çıkar). Veriler `%LOCALAPPDATA%\PitWall\` altında. AI koç için Ayarlar → AI Koç.

**Durum:** demo kaynağı ve birim testleri tüm hattı kapsıyor, ancak canlı iRacing bağlantısı gerçek bir oturumda henüz doğrulanmadı. İlk bağlantıda küçük düzeltmeler gerekebilir (ör. G-metre ve rüzgâr oku yönü).

## Yol haritası

- [ ] Canlı iRacing oturumlarında doğrulama ve ayar
- [ ] İngilizce arayüz ve yerelleştirme
- [ ] `dotnet test` çalıştıran GitHub Actions iş akışı
- [ ] Turları makineler arasında paylaşmak için oturum dışa/içe aktarma

## İletişim

[kerempekkirkac@proton.me](mailto:kerempekkirkac@proton.me) · [github.com/dviwastaken](https://github.com/dviwastaken)

[MIT Lisansı](LICENSE) ile yayınlanmıştır.
