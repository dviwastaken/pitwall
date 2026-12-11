using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using PitWall.Services;
using PitWall.Services.Coaching;

namespace PitWall.Views;

public partial class SettingsView : UserControl, IPitWallView
{
    private sealed record ModelItem(string Id, string Label)
    {
        public override string ToString() => Label;
    }

    private const string DefaultVoice = "Otomatik";

    private AppServices? _services;
    private VoiceService? _voice;
    private bool _loading;
    private readonly DispatcherTimer _saveTimer;

    public SettingsView()
    {
        InitializeComponent();
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            if (_services == null) return;
            _services.Settings.Save();
            _loading = true;
            try { _services.Settings.NotifyChanged(); }
            finally { _loading = false; }
        };
        ModelBox.ItemsSource = new[]
        {
            new ModelItem("claude-opus-5-5", "Opus 5.5"),
            new ModelItem("claude-sonnet-5-5", "Sonnet 5.5"),
            new ModelItem("claude-haiku-5-5", "Haiku 5.5"),
        };
    }

    public void Attach(AppServices services)
    {
        if (_services != null) return;
        _services = services;
        _voice = new VoiceService(services.Settings);
        VoiceBox.ItemsSource = new[] { DefaultVoice }.Concat(_voice.Voices).ToList();
        services.Settings.Changed += () => { if (!_loading) Load(); };
        Dispatcher.ShutdownStarted += (_, _) => { _saveTimer.Stop(); _voice?.Dispose(); };
        Load();
    }

    private void Load()
    {
        if (_services == null) return;
        var s = _services.Settings;
        _loading = true;
        try
        {
            HzSlider.Value = Math.Clamp(s.UiHz, 15, 60);
            DemoCheck.IsChecked = s.DemoMode;
            VoiceCheck.IsChecked = s.VoiceEnabled;
            SpotterCheck.IsChecked = s.SpotterVoice;
            CuesCheck.IsChecked = s.CoachCues;
            VoiceBox.SelectedItem = string.IsNullOrWhiteSpace(s.VoiceName) ? DefaultVoice
                : (VoiceBox.ItemsSource as IEnumerable<string>)?.FirstOrDefault(v => v == s.VoiceName) ?? DefaultVoice;
            RateSlider.Value = Math.Clamp(s.VoiceRate, 0.5, 2);
            foreach (var r in new[] { ProvAuto, ProvApi, ProvCli, ProvOff })
                r.IsChecked = (string?)r.Tag == (string.IsNullOrWhiteSpace(s.CoachProvider) ? "Auto" : s.CoachProvider);
            ModelBox.SelectedValue = s.CoachModel;
            CliBox.Text = s.ClaudeCliPath ?? "";
            MarginSlider.Value = Math.Clamp(s.FuelMarginLaps, 0, 3);
            PitSlider.Value = Math.Clamp(s.PitLossSeconds, 5, 90);
            RelSlider.Value = Math.Clamp(s.RelativeCarsEachSide, 2, 10);
            UpdateTexts();
            UpdateKeyStatus();
        }
        finally { _loading = false; }
    }

    private void UpdateTexts()
    {
        var inv = CultureInfo.InvariantCulture;
        HzText.Text = ((int)HzSlider.Value).ToString(inv);
        RateText.Text = RateSlider.Value.ToString("0.0", inv) + "×";
        MarginText.Text = MarginSlider.Value.ToString("0.0", inv);
        PitText.Text = ((int)PitSlider.Value).ToString(inv);
        RelText.Text = ((int)RelSlider.Value).ToString(inv);
    }

    private void UpdateKeyStatus()
    {
        var s = _services?.Settings;
        var has = !string.IsNullOrWhiteSpace(s?.ApiKey);
        var env = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY"));
        KeyIcon.Text = has || env ? "" : "";
        KeyIcon.Foreground = (Brush)FindResource(has || env ? "Brush.Green" : "Brush.Dim");
        KeyStatus.Text = has ? "Kayıtlı" : env ? "Ortam değişkeni" : "Yok";
    }

    /// <summary>Arayüzden ayarlara yazar ve gecikmeli kaydeder.</summary>
    private void Commit()
    {
        if (_loading || _services == null) return;
        var s = _services.Settings;
        s.UiHz = (int)HzSlider.Value;
        s.DemoMode = DemoCheck.IsChecked == true;
        s.VoiceEnabled = VoiceCheck.IsChecked == true;
        s.SpotterVoice = SpotterCheck.IsChecked == true;
        s.CoachCues = CuesCheck.IsChecked == true;
        s.VoiceName = VoiceBox.SelectedItem is string v && v != DefaultVoice ? v : "";
        s.VoiceRate = Math.Round(RateSlider.Value, 1);
        s.CoachProvider = new[] { ProvAuto, ProvApi, ProvCli, ProvOff }.FirstOrDefault(r => r.IsChecked == true)?.Tag as string ?? "Auto";
        if (ModelBox.SelectedValue is string m) s.CoachModel = m;
        s.ClaudeCliPath = CliBox.Text.Trim();
        s.FuelMarginLaps = Math.Round(MarginSlider.Value, 1);
        s.PitLossSeconds = Math.Round(PitSlider.Value);
        s.RelativeCarsEachSide = (int)RelSlider.Value;
        UpdateTexts();
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void Slider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded && _services == null) return;
        if (HzText == null || RelText == null) return;
        UpdateTexts();
        Commit();
    }

    private void Check_Click(object sender, RoutedEventArgs e) => Commit();
    private void Combo_Changed(object sender, SelectionChangedEventArgs e) => Commit();
    private void Provider_Click(object sender, RoutedEventArgs e) => Commit();
    private void CliBox_TextChanged(object sender, TextChangedEventArgs e) => Commit();

    private void KeySave_Click(object sender, RoutedEventArgs e)
    {
        if (_services == null || string.IsNullOrWhiteSpace(KeyBox.Password)) return;
        _services.Settings.ApiKey = KeyBox.Password.Trim();
        KeyBox.Clear();
        _services.Settings.Save();
        UpdateKeyStatus();
        NotifyNow();
    }

    private void KeyClear_Click(object sender, RoutedEventArgs e)
    {
        if (_services == null) return;
        _services.Settings.ApiKey = null;
        KeyBox.Clear();
        _services.Settings.Save();
        UpdateKeyStatus();
        NotifyNow();
    }

    private void NotifyNow()
    {
        _loading = true;
        try { _services!.Settings.NotifyChanged(); }
        finally { _loading = false; }
    }

    private void VoiceTest_Click(object sender, RoutedEventArgs e)
    {
        if (_services == null) return;
        // anlık seçimle dene (kayıt gecikmeli olabilir)
        Commit();
        _voice?.Speak("Ses testi. V3, geç fren.", VoicePriority.Critical);
    }

    private void OpenData_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PitWall");
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch
        {
            // Explorer açılamazsa sessizce geç
        }
    }
}
