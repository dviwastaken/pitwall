using System.IO;

namespace PitWall;

/// <summary>
/// Komut satırı: --demo (demo kaynağı + ayrı veritabanı), --live (ayarlarda demo açık olsa da iRacing),
/// --shots &lt;klasör&gt; (ekran görüntüsü testi: demo verisini hızlı üretir, her sekmenin PNG'sini kaydeder ve çıkar), --db &lt;yol&gt;.
/// </summary>
public sealed record LaunchOptions(bool Demo, bool Live, string? ShotsDir, string? DbPath)
{
    public static string DemoDbPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PitWall", "demo", "pitwall-demo.db");

    public static LaunchOptions Parse(IReadOnlyList<string> args)
    {
        bool demo = false, live = false;
        string? shots = null, db = null;
        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--demo": demo = true; break;
                case "--live": live = true; break;
                case "--shots": shots = i + 1 < args.Count && !args[i + 1].StartsWith("--") ? args[++i] : "shots"; break;
                case "--db": if (i + 1 < args.Count) db = args[++i]; break;
            }
        }
        return new LaunchOptions(demo, live, shots, db);
    }

    public static LaunchOptions Current { get; } = Parse(Environment.GetCommandLineArgs().Skip(1).ToList());
}
