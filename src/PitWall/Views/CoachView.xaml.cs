using System.Collections.ObjectModel;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PitWall.Models;
using PitWall.Services;
using PitWall.Services.Coaching;

namespace PitWall.Views;

public partial class CoachView : UserControl, IPitWallView
{
    private sealed class Msg
    {
        public bool IsUser;
        public string Text = "";
        public bool Hidden;
        public TextBox? Box;
    }

    private sealed class Chat
    {
        public List<Msg> Msgs = [];
        public CoachReport? Report;
    }

    private sealed record CueItem(string Text, Brush Brush, string Time);

    private AppServices? _services;
    private VoiceService? _voice;
    private LiveCoach? _live;
    private readonly Dictionary<int, Chat> _chats = [];
    private readonly ObservableCollection<CueItem> _cues = [];
    private CancellationTokenSource? _cts;
    private bool _busy;
    private bool _syncing;
    private bool _loadingToggles;

    public CoachView()
    {
        InitializeComponent();
        CueList.ItemsSource = _cues;
    }

    public void Attach(AppServices services)
    {
        if (_services != null) return;
        _services = services;

        _voice = new VoiceService(services.Settings);
        _live = new LiveCoach(_voice);
        _live.Attach(services);

        services.Hub.CueRaised += OnCue;
        services.HistoryChanged += ReloadSessions;
        services.SelectedSessionChanged += OnSelectedChanged;
        services.Settings.Changed += OnSettingsChanged;
        Dispatcher.ShutdownStarted += (_, _) => { _live?.Dispose(); _voice?.Dispose(); };

        LoadToggles();
        UpdateBadge();
        ReloadSessions();
    }

    // ---------- Oturumlar ----------

    private int CurrentId => (SessionBox.SelectedItem as SessionListItem)?.SessionId ?? 0;

    private Chat CurrentChat
    {
        get
        {
            var id = CurrentId;
            if (!_chats.TryGetValue(id, out var c)) _chats[id] = c = new Chat();
            return c;
        }
    }

    private void ReloadSessions()
    {
        if (_services == null) return;
        List<SessionListItem> items;
        try { items = _services.Database.GetSessions().OrderByDescending(s => s.StartedAtUtc).ToList(); }
        catch { items = []; }

        var keep = _services.SelectedSessionId ?? (SessionBox.SelectedItem as SessionListItem)?.SessionId;
        _syncing = true;
        SessionBox.ItemsSource = items;
        SessionBox.SelectedItem = items.FirstOrDefault(s => s.SessionId == keep) ?? items.FirstOrDefault();
        _syncing = false;
        if (SessionBox.SelectedItem is SessionListItem sel && _services.SelectedSessionId != sel.SessionId)
            _services.SelectedSessionId = sel.SessionId;
        RenderChat();
    }

    private void SessionBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || _services == null) return;
        _syncing = true;
        _services.SelectedSessionId = (SessionBox.SelectedItem as SessionListItem)?.SessionId;
        _syncing = false;
        RenderChat();
    }

    private void OnSelectedChanged()
    {
        if (_syncing || _services == null) return;
        var item = (SessionBox.ItemsSource as IEnumerable<SessionListItem>)?.FirstOrDefault(s => s.SessionId == _services.SelectedSessionId);
        if (item == null) return;
        _syncing = true;
        SessionBox.SelectedItem = item;
        _syncing = false;
        RenderChat();
    }

    // ---------- Sağlayıcı ----------

    private void UpdateBadge()
    {
        if (_services == null) return;
        var p = AiCoach.Resolve(_services.Settings, () => CurrentChat.Report);
        ProviderText.Text = p.Name;
        var offline = p is OfflineCoachProvider;
        ProviderIcon.Foreground = (Brush)FindResource(offline ? "Brush.Dim" : "Brush.Blue");
        ProviderIcon.Text = offline ? "" : "";
    }

    private void OnSettingsChanged()
    {
        LoadToggles();
        UpdateBadge();
    }

    // ---------- Sohbet ----------

    private void RenderChat()
    {
        ChatPanel.Children.Clear();
        foreach (var m in CurrentChat.Msgs.Where(m => !m.Hidden)) ChatPanel.Children.Add(MakeBubble(m));
        ChatScroll.ScrollToEnd();
        UpdateBadge();
    }

    private UIElement MakeBubble(Msg m)
    {
        var tb = new TextBox
        {
            Text = m.Text,
            IsReadOnly = true,
            IsReadOnlyCaretVisible = false,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Foreground = Brushes.White,
            TextWrapping = TextWrapping.Wrap,
            Padding = new Thickness(0),
            FontSize = 13.5,
            SelectionBrush = (Brush)FindResource("Brush.Blue"),
        };
        tb.PreviewMouseWheel += (_, e) =>
        {
            e.Handled = true;
            ChatScroll.ScrollToVerticalOffset(ChatScroll.VerticalOffset - e.Delta);
        };
        m.Box = tb;
        return new Border
        {
            Background = (Brush)FindResource(m.IsUser ? "Brush.Selected" : "Brush.Card2"),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(m.IsUser ? 60 : 0, 0, m.IsUser ? 0 : 40, 8),
            HorizontalAlignment = m.IsUser ? HorizontalAlignment.Right : HorizontalAlignment.Stretch,
            Child = tb,
        };
    }

    private void SetBusy(bool busy, string status = "")
    {
        _busy = busy;
        AnalyzeButton.IsEnabled = !busy;
        SendButton.IsEnabled = !busy;
        StopButton.IsEnabled = busy;
        StatusText.Text = status;
    }

    private async Task RunAsync(string? question)
    {
        if (_services == null || _busy) return;
        var chat = CurrentChat;
        var id = CurrentId > 0 ? CurrentId : _services.Tracker.DbSessionId;
        var db = _services.Database;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        SetBusy(true, "Analiz…");

        Msg? answer = null;
        try
        {
            if (chat.Report == null)
            {
                if (id <= 0) { Say(chat, "Oturum yok."); return; }
                chat.Report = await Task.Run(() => SessionAnalyzer.Analyze(db, id), ct);
            }
            var report = chat.Report;
            if (report.IsEmpty) { Say(chat, "Bu oturumda tur yok."); return; }

            if (question == null)
            {
                chat.Msgs.Clear();
                chat.Msgs.Add(new Msg { IsUser = true, Text = CoachPrompt.DebriefRequest, Hidden = true });
                RenderChat();
            }
            else
            {
                if (chat.Msgs.Count == 0) chat.Msgs.Add(new Msg { IsUser = true, Text = CoachPrompt.DebriefRequest, Hidden = true });
                var um = new Msg { IsUser = true, Text = question };
                chat.Msgs.Add(um);
                ChatPanel.Children.Add(MakeBubble(um));
            }

            var provider = AiCoach.Resolve(_services.Settings, () => chat.Report);
            ProviderText.Text = provider.Name;

            var convo = chat.Msgs.Select(m => (m.IsUser, m.Text)).ToList();
            convo[0] = (true, CoachPrompt.BuildUser(report, LiveFor()) + "\n" + convo[0].Item2);

            answer = new Msg { IsUser = false, Text = "" };
            chat.Msgs.Add(answer);
            ChatPanel.Children.Add(MakeBubble(answer));
            SetBusy(true, "…");

            await foreach (var chunk in provider.StreamAsync(CoachPrompt.System, convo, question == null, ct))
            {
                answer.Text += chunk;
                if (answer.Box != null) answer.Box.Text = answer.Text;
                if (ChatScroll.VerticalOffset >= ChatScroll.ScrollableHeight - 40) ChatScroll.ScrollToEnd();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Say(chat, "Hata: " + CoachPrompt.Sanitize(ex.Message, 120));
        }
        finally
        {
            if (answer != null && answer.Text.Length == 0)
            {
                answer.Text = "—";
                if (answer.Box != null) answer.Box.Text = "—";
            }
            _cts?.Dispose();
            _cts = null;
            SetBusy(false);
        }
    }

    private void Say(Chat chat, string text)
    {
        var m = new Msg { IsUser = false, Text = text };
        chat.Msgs.Add(m);
        ChatPanel.Children.Add(MakeBubble(m));
    }

    private LiveContext? LiveFor()
    {
        var snap = _services?.Hub.Latest;
        if (snap == null || CurrentId != _services!.Tracker.DbSessionId) return null;
        return new LiveContext { TrackTempC = snap.TrackTempC, AirTempC = snap.AirTempC, Position = snap.PlayerPosition, Incidents = snap.Incidents };
    }

    private async void Analyze_Click(object sender, RoutedEventArgs e) => await RunAsync(null);

    private void Stop_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

    private async void Send_Click(object sender, RoutedEventArgs e) => await SendInputAsync();

    private async void InputBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; await SendInputAsync(); }
    }

    private async Task SendInputAsync()
    {
        var q = InputBox.Text.Trim();
        if (q.Length == 0 || _busy) return;
        InputBox.Clear();
        await RunAsync(q);
    }

    private async void Chip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Content: string q }) await RunAsync(q);
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        var sb = new StringBuilder();
        foreach (var m in CurrentChat.Msgs.Where(m => !m.Hidden))
            sb.AppendLine((m.IsUser ? "Sen: " : "Koç: ") + m.Text).AppendLine();
        if (sb.Length == 0) return;
        try { Clipboard.SetText(sb.ToString().TrimEnd()); } catch { }
    }

    // ---------- Canlı koç ----------

    private void LoadToggles()
    {
        if (_services == null) return;
        _loadingToggles = true;
        VoiceCheck.IsChecked = _services.Settings.VoiceEnabled;
        SpotterCheck.IsChecked = _services.Settings.SpotterVoice;
        CuesCheck.IsChecked = _services.Settings.CoachCues;
        _loadingToggles = false;
    }

    private void Toggle_Click(object sender, RoutedEventArgs e)
    {
        if (_services == null || _loadingToggles) return;
        var s = _services.Settings;
        s.VoiceEnabled = VoiceCheck.IsChecked == true;
        s.SpotterVoice = SpotterCheck.IsChecked == true;
        s.CoachCues = CuesCheck.IsChecked == true;
        s.Save();
        s.NotifyChanged();
    }

    private void VoiceTest_Click(object sender, RoutedEventArgs e) =>
        _voice?.Speak("Ses testi. V3, geç fren.", VoicePriority.Critical);

    private void OnCue(CoachCue cue)
    {
        var brush = (Brush)FindResource(cue.Kind switch
        {
            CueKind.Good => "Brush.Green",
            CueKind.Warning => "Brush.Amber",
            CueKind.Critical => "Brush.Red",
            CueKind.Spotter => "Brush.Purple",
            _ => "Brush.Blue",
        });
        _cues.Insert(0, new CueItem(cue.Text, brush, cue.At.ToString("HH:mm:ss")));
        while (_cues.Count > 8) _cues.RemoveAt(_cues.Count - 1);
    }
}
