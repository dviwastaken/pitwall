using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Media.SpeechSynthesis;

namespace PitWall.Services.Coaching;

public enum VoicePriority { Normal, Critical }

/// <summary>Windows WinRT konuşma sentezi. Kritik/spotter mesajı mevcut konuşmayı keser; bayat (&gt;3 sn) kuyruk öğeleri atılır.</summary>
public sealed class VoiceService : IDisposable
{
    private sealed record Item(string Text, DateTime At);

    private readonly AppSettings _settings;
    private readonly object _lock = new();
    private readonly List<Item> _queue = [];
    private readonly SemaphoreSlim _signal = new(0);
    private readonly CancellationTokenSource _life = new();
    private CancellationTokenSource? _current;
    private bool _disposed;
    private bool _broken;
    private readonly Task _worker;

    /// <summary>Kullanılabilir ses adları (Türkçe olanlar önde).</summary>
    public IReadOnlyList<string> Voices { get; } = [];

    public VoiceService(AppSettings settings)
    {
        _settings = settings;
        try
        {
            Voices = SpeechSynthesizer.AllVoices
                .OrderByDescending(v => v.Language.StartsWith("tr", StringComparison.OrdinalIgnoreCase))
                .ThenBy(v => v.DisplayName)
                .Select(v => v.DisplayName)
                .ToList();
        }
        catch
        {
            _broken = true;
        }
        _worker = Task.Run(Loop);
    }

    public void Speak(string text, VoicePriority priority = VoicePriority.Normal)
    {
        if (_disposed || _broken || string.IsNullOrWhiteSpace(text)) return;
        lock (_lock)
        {
            if (priority == VoicePriority.Critical)
            {
                _queue.Clear();
                try { _current?.Cancel(); } catch (ObjectDisposedException) { }
            }
            _queue.Add(new Item(text, DateTime.UtcNow));
        }
        _signal.Release();
    }

    public void Stop()
    {
        lock (_lock)
        {
            _queue.Clear();
            try { _current?.Cancel(); } catch (ObjectDisposedException) { }
        }
    }

    private async Task Loop()
    {
        SpeechSynthesizer? synth = null;
        MediaPlayer? player = null;
        try
        {
            synth = new SpeechSynthesizer();
            player = new MediaPlayer { AutoPlay = false };
            while (!_life.IsCancellationRequested)
            {
                await _signal.WaitAsync(_life.Token);
                while (true)
                {
                    Item? item = null;
                    CancellationTokenSource cts;
                    lock (_lock)
                    {
                        while (_queue.Count > 0)
                        {
                            var first = _queue[0];
                            _queue.RemoveAt(0);
                            if ((DateTime.UtcNow - first.At).TotalSeconds <= 3) { item = first; break; }
                        }
                        if (item == null) break;
                        cts = _current = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
                    }
                    try
                    {
                        ApplyVoice(synth);
                        using var stream = await synth.SynthesizeTextToStreamAsync(item.Text).AsTask(cts.Token);
                        if (cts.IsCancellationRequested) continue;
                        await PlayAsync(player, stream, cts.Token);
                    }
                    catch (OperationCanceledException) { }
                    finally
                    {
                        lock (_lock) { _current = null; }
                        cts.Dispose();
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch
        {
            _broken = true; // WinRT ses yoksa sessizce devre dışı
        }
        finally
        {
            try { player?.Dispose(); } catch { }
            try { synth?.Dispose(); } catch { }
        }
    }

    private void ApplyVoice(SpeechSynthesizer synth)
    {
        var all = SpeechSynthesizer.AllVoices;
        VoiceInformation? v = null;
        if (!string.IsNullOrWhiteSpace(_settings.VoiceName))
            v = all.FirstOrDefault(x => x.DisplayName == _settings.VoiceName);
        v ??= all.FirstOrDefault(x => x.Language.StartsWith("tr", StringComparison.OrdinalIgnoreCase));
        if (v != null) synth.Voice = v;
        synth.Options.SpeakingRate = Math.Clamp(_settings.VoiceRate, 0.5, 3.0);
    }

    private static async Task PlayAsync(MediaPlayer player, SpeechSynthesisStream stream, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource();
        void Ended(MediaPlayer s, object a) => tcs.TrySetResult();
        void Failed(MediaPlayer s, MediaPlayerFailedEventArgs a) => tcs.TrySetResult();
        player.MediaEnded += Ended;
        player.MediaFailed += Failed;
        try
        {
            player.Source = MediaSource.CreateFromStream(stream, stream.ContentType);
            player.Play();
            using var reg = ct.Register(() => { try { player.Pause(); } catch { } tcs.TrySetCanceled(); });
            await tcs.Task;
        }
        finally
        {
            player.MediaEnded -= Ended;
            player.MediaFailed -= Failed;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _life.Cancel(); } catch { }
        _signal.Release();
    }
}
