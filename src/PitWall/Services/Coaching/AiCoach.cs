using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using Anthropic;
using Anthropic.Models.Beta;
using Anthropic.Models.Beta.Messages;

namespace PitWall.Services.Coaching;

public interface IAiCoachProvider
{
    /// <summary>Rozet metni: "Claude API · Opus 5.5" gibi.</summary>
    string Name { get; }

    IAsyncEnumerable<string> StreamAsync(string system, IReadOnlyList<(bool isUser, string text)> conversation, bool deep, CancellationToken ct);
}

public static class AiCoach
{
    /// <summary>Sağlayıcıyı ayarlardan seçer. env/cli arama işlevleri test için enjekte edilebilir.</summary>
    public static IAiCoachProvider Resolve(
        AppSettings settings,
        Func<CoachReport?>? report = null,
        Func<string, string?>? env = null,
        Func<AppSettings, string?>? findCli = null)
    {
        env ??= Environment.GetEnvironmentVariable;
        findCli ??= FindCli;
        report ??= () => null;

        var envKey = env("ANTHROPIC_API_KEY");
        var key = !string.IsNullOrWhiteSpace(settings.ApiKey) ? settings.ApiKey : envKey;
        var mode = (settings.CoachProvider ?? "Auto").Trim();

        switch (mode.ToLowerInvariant())
        {
            case "api":
                return new AnthropicCoachProvider(key, settings.CoachModel);
            case "claudecli":
            {
                var cli = findCli(settings);
                return cli != null ? new ClaudeCliCoachProvider(cli) : new OfflineCoachProvider(report);
            }
            case "offline":
                return new OfflineCoachProvider(report);
            default:
            {
                if (!string.IsNullOrWhiteSpace(key)) return new AnthropicCoachProvider(key, settings.CoachModel);
                var cli = findCli(settings);
                return cli != null ? new ClaudeCliCoachProvider(cli) : new OfflineCoachProvider(report);
            }
        }
    }

    /// <summary>claude CLI yolu: ayar, PATH, ~/.local/bin, %APPDATA%\npm.</summary>
    public static string? FindCli(AppSettings settings)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(settings.ClaudeCliPath) && File.Exists(settings.ClaudeCliPath)) return settings.ClaudeCliPath;

            var path = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                foreach (var name in new[] { "claude.exe", "claude.cmd" })
                {
                    var p = Path.Combine(dir.Trim('"'), name);
                    if (File.Exists(p)) return p;
                }
            }

            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var a = Path.Combine(home, ".local", "bin", "claude.exe");
            if (File.Exists(a)) return a;
            var b = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm", "claude.cmd");
            if (File.Exists(b)) return b;
        }
        catch
        {
            // yok say
        }
        return null;
    }

    public static string ModelLabel(string model) => model switch
    {
        "claude-opus-5-5" => "Opus 5.5",
        "claude-sonnet-5-5" => "Sonnet 5.5",
        "claude-haiku-5-5" => "Haiku 5.5",
        var m => m,
    };
}

/// <summary>Anthropic API (anahtar ya da `ant auth login` profili).</summary>
public sealed class AnthropicCoachProvider : IAiCoachProvider
{
    private readonly string? _apiKey;
    private readonly string _model;

    public AnthropicCoachProvider(string? apiKey, string? model)
    {
        _apiKey = apiKey;
        _model = string.IsNullOrWhiteSpace(model) ? "claude-opus-5-5" : model;
    }

    public string Name => "Claude API · " + AiCoach.ModelLabel(_model);

    public async IAsyncEnumerable<string> StreamAsync(string system, IReadOnlyList<(bool isUser, string text)> conversation,
        bool deep, [EnumeratorCancellation] CancellationToken ct)
    {
        IAsyncEnumerator<string>? inner = null;
        string? error = null;
        try
        {
            inner = Core(system, conversation, deep, ct).GetAsyncEnumerator(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            error = Describe(ex);
        }

        if (error != null) { yield return error; yield break; }

        await using (inner!)
        {
            while (true)
            {
                string? chunk = null;
                bool has;
                try
                {
                    has = await inner!.MoveNextAsync();
                    if (has) chunk = inner.Current;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    error = Describe(ex);
                    has = false;
                }
                if (error != null) { yield return error; yield break; }
                if (!has) yield break;
                yield return chunk!;
            }
        }
    }

    private async IAsyncEnumerable<string> Core(string system, IReadOnlyList<(bool isUser, string text)> conversation,
        bool deep, [EnumeratorCancellation] CancellationToken ct)
    {
        AnthropicClient client = string.IsNullOrWhiteSpace(_apiKey) ? new() : new() { ApiKey = _apiKey };
        var haiku = _model.Contains("haiku", StringComparison.OrdinalIgnoreCase);

        var messages = new List<BetaMessageParam>();
        foreach (var (isUser, text) in conversation)
        {
            if (isUser) messages.Add(new BetaUserMessageParam { Content = text });
            else messages.Add(new BetaAssistantMessageParam { Content = text });
        }

        var p = new MessageCreateParams
        {
            Model = _model,
            MaxTokens = 16000,
            System = new List<BetaTextBlockParam> { new() { Text = system, CacheControl = new BetaCacheControlEphemeral() } },
            Messages = messages,
        };
        if (!haiku)
        {
            p = p with
            {
                Betas = [AnthropicBeta.ServerSideFallback2026_07_01],
                Fallbacks = new Default(),
                OutputConfig = new BetaOutputConfig { Effort = deep ? Effort.Medium : Effort.Low },
            };
        }

        var refused = false;
        await foreach (var ev in client.Beta.Messages.CreateStreaming(p).WithCancellation(ct))
        {
            if (ev.TryPickContentBlockDelta(out var d) && d.Delta.TryPickText(out var t))
                yield return t.Text;
            else if (ev.TryPickDelta(out var md) && md.Delta.StopReason?.ToString()?.Contains("refusal", StringComparison.OrdinalIgnoreCase) == true)
                refused = true;
        }
        if (refused) yield return "\n\nModel bu isteği yanıtlamayı reddetti.";
    }

    private static string Describe(Exception ex)
    {
        if (ex is HttpRequestException) return "Bağlantı hatası: internet erişimini kontrol et.";
        var n = ex.GetType().Name + " " + ex.Message;
        if (n.Contains("Unauthorized", StringComparison.OrdinalIgnoreCase) || n.Contains("401")
            || n.Contains("authentic", StringComparison.OrdinalIgnoreCase) || n.Contains("api key", StringComparison.OrdinalIgnoreCase)
            || n.Contains("credential", StringComparison.OrdinalIgnoreCase) || n.Contains("auth", StringComparison.OrdinalIgnoreCase))
            return "Kimlik doğrulama hatası: ant auth login ya da API anahtarı.";
        if (n.Contains("RateLimit", StringComparison.OrdinalIgnoreCase) || n.Contains("429")) return "Oran sınırı: biraz sonra tekrar dene.";
        return "AI hatası: " + CoachPrompt.Sanitize(ex.Message, 120);
    }
}

/// <summary>`claude -p` ile (araçlar kapalı: istem başka sürücülerin verisini içerebilir).</summary>
public sealed class ClaudeCliCoachProvider : IAiCoachProvider
{
    private readonly string _path;
    public ClaudeCliCoachProvider(string path) => _path = path;

    public string Name => "Claude CLI · Sonnet";

    public static string RenderTranscript(IReadOnlyList<(bool isUser, string text)> conversation)
    {
        if (conversation.Count == 1) return conversation[0].text;
        var sb = new StringBuilder();
        for (var i = 0; i < conversation.Count; i++)
        {
            var (isUser, text) = conversation[i];
            sb.Append(isUser ? "Sürücü: " : "Koç: ").AppendLine(text).AppendLine();
        }
        sb.Append("Koç olarak sürücünün son sorusunu yanıtla.");
        return sb.ToString();
    }

    public async IAsyncEnumerable<string> StreamAsync(string system, IReadOnlyList<(bool isUser, string text)> conversation,
        bool deep, [EnumeratorCancellation] CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(180));

        Process? proc = null;
        string? error = null;
        var isCmd = _path.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || _path.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
        try
        {
            var psi = new ProcessStartInfo(_path)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (var a in new[] { "-p", "--model", "sonnet", "--tools", "", "--strict-mcp-config", "--no-session-persistence", "--output-format", "text" })
                psi.ArgumentList.Add(a);
            // .cmd sarmalayıcıları satır sonlu argümanı bozar: sistem istemi stdin'e taşınır.
            if (!isCmd)
            {
                psi.ArgumentList.Add("--system-prompt");
                psi.ArgumentList.Add(system);
            }
            proc = Process.Start(psi);
            if (proc == null) error = "Claude CLI başlatılamadı.";
        }
        catch (Exception ex)
        {
            error = "Claude CLI başlatılamadı: " + CoachPrompt.Sanitize(ex.Message, 100);
        }
        if (error != null) { yield return error; yield break; }

        using var p = proc!;
        var stderrTask = p.StandardError.ReadToEndAsync();
        var input = RenderTranscript(conversation);
        if (isCmd) input = system + "\n\n" + input;
        try
        {
            await p.StandardInput.WriteAsync(input.AsMemory(), timeout.Token);
            p.StandardInput.Close();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            error = "Claude CLI girişi yazılamadı.";
        }

        var buf = new char[512];
        var timedOut = false;
        while (error == null)
        {
            int n;
            try
            {
                n = await p.StandardOutput.ReadAsync(buf.AsMemory(), timeout.Token);
            }
            catch (OperationCanceledException)
            {
                KillTree(p);
                if (ct.IsCancellationRequested) throw;
                timedOut = true;
                break;
            }
            catch (Exception)
            {
                error = "Claude CLI çıktısı okunamadı.";
                break;
            }
            if (n == 0) break;
            yield return new string(buf, 0, n);
        }

        if (timedOut) { yield return "\n\nClaude CLI zaman aşımı (180 sn)."; yield break; }
        if (error != null) { KillTree(p); yield return error; yield break; }

        var waitTimedOut = false;
        try { await p.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { KillTree(p); if (ct.IsCancellationRequested) throw; waitTimedOut = true; }
        if (waitTimedOut) { yield return "\n\nClaude CLI zaman aşımı (180 sn)."; yield break; }

        if (p.ExitCode != 0)
        {
            string err;
            try { err = await stderrTask; } catch { err = ""; }
            yield return $"\n\nClaude CLI hata verdi ({p.ExitCode}): {CoachPrompt.Sanitize(err, 120)}";
        }
    }

    private static void KillTree(Process p)
    {
        try { if (!p.HasExited) p.Kill(true); } catch { }
    }
}

/// <summary>İnternetsiz, rapordan deterministik Türkçe metin.</summary>
public sealed class OfflineCoachProvider : IAiCoachProvider
{
    private readonly Func<CoachReport?> _report;
    public OfflineCoachProvider(Func<CoachReport?> report) => _report = report;

    public string Name => "Çevrimdışı";

    public async IAsyncEnumerable<string> StreamAsync(string system, IReadOnlyList<(bool isUser, string text)> conversation,
        bool deep, [EnumeratorCancellation] CancellationToken ct)
    {
        var r = _report();
        var text = deep ? Debrief(r) : Answer(r, conversation.Count > 0 ? conversation[^1].text : "");
        // akıcı görünüm için satır satır ver
        foreach (var line in text.Split('\n'))
        {
            ct.ThrowIfCancellationRequested();
            yield return line + "\n";
            await Task.Yield();
        }
    }

    public static string Debrief(CoachReport? r)
    {
        if (r == null || r.IsEmpty) return "Analiz için veri yok. Birkaç tur at.";
        var sb = new StringBuilder();
        sb.AppendLine($"{r.TrackName} · {r.CarName}");
        sb.AppendLine(!string.IsNullOrWhiteSpace(r.Summary)
            ? r.Summary
            : $"{r.LapCount} tur, en iyi {CoachPrompt.FormatLap(r.BestLap)}, ortalama {CoachPrompt.FormatLap(r.AverageLap)}.");
        if (r.Scores.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Puanlar: " + string.Join(" · ", r.Scores.Select(s => $"{s.Name} {s.Score}")));
        }
        var top = r.Areas.OrderByDescending(a => a.EstimatedGainS).ThenByDescending(a => a.Severity).Take(3).ToList();
        if (top.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Öncelikler");
            for (var i = 0; i < top.Count; i++)
            {
                var a = top[i];
                sb.AppendLine($"{i + 1}. {a.Title}{(a.CornerLabel != null ? " (" + a.CornerLabel + ")" : "")} · ~{a.EstimatedGainS.ToString("0.00", System.Globalization.CultureInfo.GetCultureInfo("tr-TR"))} sn");
                if (!string.IsNullOrWhiteSpace(a.Evidence)) sb.AppendLine($"   Kanıt: {a.Evidence}");
                if (!string.IsNullOrWhiteSpace(a.Drill)) sb.AppendLine($"   Alıştırma: {a.Drill}");
            }
        }
        sb.AppendLine();
        sb.AppendLine("Sonraki oturum planı");
        sb.AppendLine(top.Count > 0 ? $"1. Isınma: {top[0].Title} üzerine 5 tur odaklan." : "1. Isınma: 5 tur tutarlı tempo.");
        sb.AppendLine(top.Count > 1 ? $"2. Ana blok: {top[1].Title} için hedefli 10 tur." : "2. Ana blok: 10 tur aynı fren noktaları.");
        sb.AppendLine($"3. Bitiriş: tutarlılık, hedef std < {Math.Max(0.2, r.StdDev * 0.8).ToString("0.00", System.Globalization.CultureInfo.GetCultureInfo("tr-TR"))} sn.");
        return sb.ToString().TrimEnd();
    }

    public static string Answer(CoachReport? r, string question)
    {
        const string hint = "Daha derin yanıt için Ayarlar → AI Koç bölümünden bir sağlayıcı seç.";
        if (r == null || r.IsEmpty) return "Veri yok. " + hint;
        var q = question.ToLowerInvariant();

        var m = System.Text.RegularExpressions.Regex.Match(q, @"\bv\s?(\d+)\b");
        if (m.Success)
        {
            var label = "V" + m.Groups[1].Value;
            var c = r.Corners.FirstOrDefault(x => x.Label.Equals(label, StringComparison.OrdinalIgnoreCase));
            var a = r.Areas.FirstOrDefault(x => string.Equals(x.CornerLabel, label, StringComparison.OrdinalIgnoreCase));
            if (c == null && a == null) return $"{label} için veri yok.";
            var sb = new StringBuilder();
            if (c != null) sb.AppendLine($"{label}: ort. kayıp {c.AvgLossS:0.00} sn, ana sorun {c.MainIssue}.");
            if (a != null) sb.AppendLine($"{a.Title}. {a.Evidence} Alıştırma: {a.Drill}");
            return sb.ToString().TrimEnd();
        }

        string? Area(params ImprovementCategory[] cats)
        {
            var a = r.Areas.Where(x => cats.Contains(x.Category)).OrderByDescending(x => x.EstimatedGainS).FirstOrDefault();
            return a == null ? null : $"{a.Title}{(a.CornerLabel != null ? " (" + a.CornerLabel + ")" : "")}: {a.Evidence} Alıştırma: {a.Drill}";
        }

        if (q.Contains("fren")) return Area(ImprovementCategory.Braking) ?? "Fren tarafında belirgin bir sorun görünmüyor.";
        if (q.Contains("gaz")) return Area(ImprovementCategory.Throttle, ImprovementCategory.Coasting) ?? "Gaz tarafında belirgin bir sorun görünmüyor.";
        if (q.Contains("tutarl")) return Area(ImprovementCategory.Consistency) ?? $"Standart sapma {r.StdDev:0.00} sn.";
        if (q.Contains("yakıt") || q.Contains("yakit")) return Area(ImprovementCategory.Strategy) ?? "Yakıt için rapor verisi yok; Yakıt sekmesine bak.";
        if (q.Contains("kalkış") || q.Contains("kalkis") || q.Contains("start")) return r.StartPosition > 0 ? $"Start {r.StartPosition}. sıra, bitiş {r.FinishPosition}." : "Start verisi yok.";
        if (q.Contains("olay") || q.Contains("kaza")) return $"{r.Incidents}x olay, {r.OffTracks} pist dışı.";
        if (q.Contains("kayıp") || q.Contains("kayip") || q.Contains("plan") || q.Contains("antrenman") || q.Contains("strateji")) return Debrief(r);
        return hint;
    }
}
