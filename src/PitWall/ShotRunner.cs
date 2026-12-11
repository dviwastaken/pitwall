using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PitWall.Models;
using PitWall.Services;

namespace PitWall;

/// <summary>
/// Ekran görüntüsü testi (--shots): demo kaynağını senkron pompalayarak birkaç tur veri üretir,
/// her sekmeyi seçip görünümün dolmasını bekler ve pencereyi PNG olarak kaydeder. Sonra uygulamayı kapatır.
/// </summary>
internal static class ShotRunner
{
    private const int Fps = 60;

    public static async Task RunAsync(MainWindow window, string dir, int laps = 12)
    {
        Directory.CreateDirectory(dir);
        var log = new List<string>();
        try
        {
            var root = ScaleLayout(window, 1600);
            await Dispatcher.Yield(DispatcherPriority.Background);
            log.Add($"yerleşim {root.ActualWidth:F0}x{root.ActualHeight:F0}");

            if (window.Source is not DemoTelemetrySource demo)
            {
                log.Add("Demo kaynağı yok");
                return;
            }

            var hub = window.Services.Hub;
            // ~laps tur veri (her parça sonrası UI'nin kuyruğu işlemesine izin ver).
            var total = laps * 106 * Fps;
            for (var done = 0; done < total; done += 600)
            {
                demo.Pump(600);
                hub.Flush();
                await Dispatcher.Yield(DispatcherPriority.Background);
            }

            var tabs = window.MainTabs.Items.OfType<TabItem>().ToList();
            for (var i = 0; i < tabs.Count; i++)
            {
                var tab = tabs[i];
                window.MainTabs.SelectedItem = tab;
                await Dispatcher.Yield(DispatcherPriority.Background);
                if (tab.Header?.ToString() == "Karşılaştır") CompareBestWithLatest(window);

                // Görünür sekme canlı karelerle dolsun; arka plan analizleri bitsin.
                for (var k = 0; k < 12; k++)
                {
                    demo.Pump(10);
                    hub.Flush();
                    if (k % 3 == 0) hub.ForceSlowFrame();
                    await Task.Delay(120);
                }

                var name = $"{i + 1:00}-{Sanitize(tab.Header?.ToString() ?? "tab")}.png";
                Save(root, Path.Combine(dir, name), root.ActualWidth, root.ActualHeight);
                log.Add($"ok {name}");
            }
        }
        catch (Exception ex)
        {
            log.Add("HATA " + ex);
        }
        finally
        {
            await File.WriteAllLinesAsync(Path.Combine(dir, "shots.log"), log);
            window.Close();
        }
    }

    /// <summary>Karşılaştır sekmesi boş kalmasın: en son tur ile en iyi turu (★) seçip karşılaştırır.</summary>
    private static void CompareBestWithLatest(MainWindow window)
    {
        var grid = window.LapsDataGrid;
        var laps = grid.Items.OfType<LapListItem>().ToList();
        var best = laps.FirstOrDefault(l => !string.IsNullOrEmpty(l.BestMark));
        if (laps.Count < 2 || best is null) return;
        var latest = laps.First(l => l != best);
        grid.SelectedItems.Clear();
        grid.SelectedItems.Add(latest);
        grid.SelectedItems.Add(best);
        window.CompareButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    }

    /// <summary>İçeriği ekran boyutundan bağımsız sabit bir boyutta yerleştirip çizer (oturum 0 ekranı küçük olabilir).</summary>
    private static void Save(FrameworkElement element, string path, double width = 1440, double height = 900)
    {
        var size = new Size(width, height);

        var dv = new DrawingVisual();
        using (var ctx = dv.RenderOpen())
        {
            ctx.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x0D, 0x0D, 0x0D)), null, new Rect(size));
            ctx.DrawRectangle(new VisualBrush(element)
            {
                Stretch = Stretch.None,
                AlignmentX = AlignmentX.Left,
                AlignmentY = AlignmentY.Top,
                ViewboxUnits = BrushMappingMode.Absolute,
                Viewbox = new Rect((Point)VisualTreeHelper.GetOffset(element), size),
            }, null, new Rect(size));
        }

        var rtb = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    /// <summary>
    /// Oturum 0 ekranı küçük (1024x768) ve pencere ekrandan büyük olamıyor: içeriği ölçekli bir sarmalayıcıya koyar,
    /// böylece yerleşim <paramref name="layoutWidth"/> genişliğinde yapılır; kayıt yine tam çözünürlükte alınır.
    /// </summary>
    private static FrameworkElement ScaleLayout(Window window, double layoutWidth)
    {
        var root = (FrameworkElement)window.Content;
        var clientW = root.ActualWidth + root.Margin.Left + root.Margin.Right;
        var s = Math.Min(1.0, clientW / layoutWidth);
        window.Content = null;
        window.Content = new Decorator { Child = root, LayoutTransform = new ScaleTransform(s, s) };
        return root;
    }

    private static string Sanitize(string s)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
        return s.Replace(' ', '_');
    }
}
