using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PitWall.Services;

/// <summary>Uygulama ayarları (%LOCALAPPDATA%\PitWall\settings.json). SÖZLEŞME: yalnızca eklenebilir.</summary>
public sealed class AppSettings
{
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PitWall", "settings.json");

    // Görünüm / performans
    public int UiHz { get; set; } = 30;
    public bool DemoMode { get; set; }

    // Ses
    public bool VoiceEnabled { get; set; } = true;
    public bool SpotterVoice { get; set; } = true;
    public bool CoachCues { get; set; } = true;
    /// <summary>Boş = Türkçe ses varsa o, yoksa varsayılan.</summary>
    public string VoiceName { get; set; } = "";
    public double VoiceRate { get; set; } = 1.0;

    // AI koç
    /// <summary>"Auto", "Api", "ClaudeCli", "Offline".</summary>
    public string CoachProvider { get; set; } = "Auto";
    public string CoachModel { get; set; } = "claude-opus-5-5";
    /// <summary>Boş = PATH ve ~/.local/bin içinde aranır.</summary>
    public string ClaudeCliPath { get; set; } = "";
    /// <summary>DPAPI (CurrentUser) ile şifrelenmiş API anahtarı, base64.</summary>
    public string? ApiKeyProtected { get; set; }

    /// <summary>Çözülmüş API anahtarı (dosyaya yazılmaz).</summary>
    [JsonIgnore]
    public string? ApiKey { get; set; }

    // Strateji
    public double FuelMarginLaps { get; set; } = 0.5;
    /// <summary>Pit yolu + servis kaybı tahmini (s). Ölçüm yoksa kullanılır.</summary>
    public double PitLossSeconds { get; set; } = 25;
    public int RelativeCarsEachSide { get; set; } = 4;

    /// <summary>Delta referansı: "Stored" (kayıtlı en iyi), "SessionBest", "PersonalBest", "Optimal".</summary>
    public string DeltaReference { get; set; } = "Stored";

    /// <summary>Ayar değişti (UI thread).</summary>
    public event Action? Changed;

    public void NotifyChanged() => Changed?.Invoke();

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Dosyadan okur; yok ya da bozuksa varsayılanlar (asla fırlatmaz).</summary>
    public static AppSettings Load(string? path = null)
    {
        try
        {
            path ??= DefaultPath;
            if (!File.Exists(path)) return new AppSettings();
            var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path, Encoding.UTF8), Json) ?? new AppSettings();
            s.ApiKey = Unprotect(s.ApiKeyProtected);
            return s;
        }
        catch
        {
            return new AppSettings();
        }
    }

    /// <summary>Yazar (klasörü oluşturur). ApiKey DPAPI ile şifrelenip ApiKeyProtected'a gider. Hata sessizce yutulur.</summary>
    public void Save(string? path = null)
    {
        try
        {
            path ??= DefaultPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            ApiKeyProtected = string.IsNullOrWhiteSpace(ApiKey) ? null : Protect(ApiKey.Trim());
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json), Encoding.UTF8);
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            // ayar kaydı uygulamayı düşürmemeli
        }
    }

    private static string Protect(string plain) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.CurrentUser));

    private static string? Unprotect(string? b64)
    {
        if (string.IsNullOrWhiteSpace(b64)) return null;
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(b64), null, DataProtectionScope.CurrentUser));
        }
        catch
        {
            return null;
        }
    }
}
