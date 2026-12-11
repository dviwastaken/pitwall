using System.Windows;
using System.Windows.Media;
using PitWall.Services.Live;

namespace PitWall.Controls.Dashboard;

/// <summary>Sektör şeridi: mor / yeşil / amber; mevcut sektör nabız atar.</summary>
public sealed class SectorBar : FrameworkElement
{
    private static readonly Brush[] Fill = [DashPalette.Line, DashPalette.Purple, DashPalette.Green, DashPalette.Amber];
    private static readonly Brush[] Pulse = Enumerable.Range(0, 5)
        .Select(i => DashPalette.B(DashPalette.BlueC, (byte)(60 + i * 45))).ToArray();

    private SectorState[] _states = [];
    private int _current = -1;
    private int _pulse;

    public SectorBar() { Height = 12; }

    public void Update(SectorState[] states, int current)
    {
        var pulse = 2 + (int)Math.Round(2 * Math.Sin(Environment.TickCount64 / 180.0));
        var changed = _current != current || _pulse != pulse || _states.Length != states.Length;
        if (!changed) for (var i = 0; i < states.Length; i++) if (_states[i] != states[i]) { changed = true; break; }
        if (!changed) return;
        _states = (SectorState[])states.Clone();
        _current = current; _pulse = pulse;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var n = _states.Length;
        if (n == 0 || ActualWidth <= 0) return;
        var w = (ActualWidth - (n - 1) * 4) / n;
        for (var i = 0; i < n; i++)
        {
            var brush = _states[i] == SectorState.Pending && i == _current ? Pulse[_pulse] : Fill[(int)_states[i]];
            dc.DrawRoundedRectangle(brush, null, new Rect(i * (w + 4), 0, Math.Max(1, w), ActualHeight), 3, 3);
        }
    }
}
