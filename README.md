# PitWall

iRacing için gerçek zamanlı telemetri paneli ve tur karşılaştırma aracı. WPF (.NET 10) masaüstü uygulaması.

## Ne yapar

- iRacing simülatörünün paylaşımlı bellek (shared memory) arayüzünden canlı telemetri okur — Hız, RPM, vites, gaz/fren, direksiyon torku (FFB), tur zamanları, yakıt.
- Canlı grafiklerle gaz/fren, direksiyon torku ve hızı zaman içinde gösterir.
- Yalnızca eksiksiz, temiz turları SQLite veritabanına kaydeder (kısmi, pit'li, boşluklu turlar atlanır). Her örnek tur mesafesi ve geçen süre içerir.
- Kayıtlı iki turu seçip hız, gaz, fren, RPM veya direksiyon grafiğinde karşılaştırır; ayrıca tur boyunca delta (saniye farkı) grafiği çizer.
- Canlı sekmede, aynı pist+araçtaki en iyi kayıtlı tura göre anlık delta gösterir.
- Tur listesinde en iyi tur ★ ile işaretlenir; filtreleme, CSV dışa aktarma ve silme vardır.
- En iyi turdan viraj tespit eder; her viraj için fren ve gaz noktasını (tur %) listeler, canlı olarak "V3 · FREN / GAZ" önerisi verir.
- "Sürüş Çizgisi" sekmesi: pist çizgisini gaz (yeşil), kısmi gaz (mavi), fren (kırmızı) ve rölanti (gri) renkleriyle çizer; canlı tur, en iyi tur veya seçili tur gösterilir. Konum, iRacing `Lat`/`Lon` değişkenlerinden kaydedilir (eski turlarda yok).
- Rakipler: iRacing `CarIdx...` dizilerinden tüm araçlar okunur. Sürüş çizgisinde sınıf renginde numaralı noktalarla (pitte amber) gösterilir; "Sıralama" sekmesi pozisyon, fark, son tur ve PIT bilgisini verir; önündeki/arkandaki araca yaklaşık saniye farkı kartlarda görünür. Rakiplerin koordinatı yoktur, yalnızca tur yüzdesi vardır, bu yüzden senin çizgin üzerine yerleştirilirler. Fark = göreli tur % × en iyi tur süresi (tahmin).

> **Not:** iRacing, rFactor/ACC gibi UDP telemetri yayını yapmaz — verilerini bir memory-mapped file üzerinden sunar. Bu yüzden UDP soket yerine [IRSDKSharper](https://github.com/mherbold/IRSDKSharper) kütüphanesi kullanılıyor.

## Gereksinimler

- Windows, .NET 10 SDK
- iRacing simülatöründe paylaşımlı bellek telemetrisi açık olmalı — `Documents/iRacing/app.ini` dosyasında:
  ```
  irsdkEnableMem=1
  ```

## Çalıştırma

```bash
dotnet run --project src/PitWall/PitWall.csproj
```

Uygulama iRacing simülatörü kapalıyken de açılır; bağlantı durumu üst çubukta gösterilir ve sim başladığında otomatik bağlanır.

## Veri

Turlar `%LOCALAPPDATA%\PitWall\pitwall.db` (SQLite) içinde saklanır — `Sessions`, `Laps`, `LapSamples` tabloları.

## Teknoloji

- IRSDKSharper — iRacing shared-memory telemetri erişimi
- LiveChartsCore.SkiaSharpView.WPF — canlı grafikler
- Microsoft.Data.Sqlite — tur kayıtları

## Test

```bash
dotnet test tests/PitWall.Tests
```

LapMath, LapRecorder ve LapDatabaseService için 44 birim test (sim gerekmez).

## Durum

Fazlar (varsayım: repoda yol haritası yoktu, bu liste sonradan tanımlandı):

- Faz 0 — iskelet, tema
- Faz 1 — canlı panel, tur kaydı, iki tur karşılaştırma
- Faz 2 — tur doğrulama, geçen süre kaydı, eski veritabanı göçü
- Faz 3 — delta grafiği, canlı delta, metrik seçimi
- Faz 4 — tur yönetimi: filtre, ★ en iyi, CSV, silme
- Faz 5 — birim testler, dokümantasyon

iRacing bu ortamda kurulu olmadığından canlı sim bağlantısı ve arayüzün görsel doğrulaması yapılmadı; ilk gerçek bağlantıda küçük düzeltmeler gerekebilir.
