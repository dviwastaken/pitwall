using System.IO;
using Microsoft.Data.Sqlite;
using PitWall.Models;

namespace PitWall.Services;

public sealed class LapDatabaseService
{
    private readonly string _connectionString;

    public LapDatabaseService(string? dbPath = null)
    {
        if (dbPath == null)
        {
            var dataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PitWall");
            Directory.CreateDirectory(dataDir);
            dbPath = Path.Combine(dataDir, "pitwall.db");
        }

        _connectionString = $"Data Source={dbPath};Pooling=False";

        EnsureCreated();
    }

    private void EnsureCreated()
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();

        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS Sessions (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                TrackName TEXT NOT NULL,
                CarName TEXT NOT NULL,
                StartedAtUtc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS Laps (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                SessionId INTEGER NOT NULL REFERENCES Sessions(Id),
                LapNumber INTEGER NOT NULL,
                LapTimeSeconds REAL NOT NULL,
                RecordedAtUtc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS LapSamples (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                LapId INTEGER NOT NULL REFERENCES Laps(Id),
                LapDistPct REAL NOT NULL,
                SpeedKph REAL NOT NULL,
                Throttle REAL NOT NULL,
                Brake REAL NOT NULL,
                Rpm REAL NOT NULL,
                Gear INTEGER NOT NULL,
                SteeringAngleDeg REAL NOT NULL
            );

            CREATE INDEX IF NOT EXISTS IX_LapSamples_LapId ON LapSamples(LapId);
            """;
        command.ExecuteNonQuery();

        // Faz 2 geçişi: eski veritabanlarında zaman sütunu yok.
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA table_info(LapSamples);";
        var hasElapsed = false;
        using (var reader = pragma.ExecuteReader())
        {
            while (reader.Read())
            {
                if (reader.GetString(1) == "ElapsedSeconds") hasElapsed = true;
            }
        }

        if (!hasElapsed)
        {
            using var alter = connection.CreateCommand();
            alter.CommandText = "ALTER TABLE LapSamples ADD COLUMN ElapsedSeconds REAL NOT NULL DEFAULT 0;";
            alter.ExecuteNonQuery();
        }

        // Sürüş çizgisi geçişi: konum sütunları.
        foreach (var col in new[] { "Lat", "Lon" })
        {
            using var check = connection.CreateCommand();
            check.CommandText = "PRAGMA table_info(LapSamples);";
            var has = false;
            using (var r = check.ExecuteReader())
            {
                while (r.Read())
                {
                    if (r.GetString(1) == col) has = true;
                }
            }

            if (has) continue;
            using var add = connection.CreateCommand();
            add.CommandText = $"ALTER TABLE LapSamples ADD COLUMN {col} REAL NOT NULL DEFAULT 0;";
            add.ExecuteNonQuery();
        }
    }

    public int CreateSession(string trackName, string carName)
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();

        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO Sessions (TrackName, CarName, StartedAtUtc)
            VALUES ($trackName, $carName, $startedAtUtc);
            SELECT last_insert_rowid();
            """;
        command.Parameters.AddWithValue("$trackName", trackName);
        command.Parameters.AddWithValue("$carName", carName);
        command.Parameters.AddWithValue("$startedAtUtc", DateTime.UtcNow.ToString("O"));

        return Convert.ToInt32((long)command.ExecuteScalar()!);
    }

    public int SaveLap(int sessionId, int lapNumber, double lapTimeSeconds, IReadOnlyList<LapSamplePoint> samples)
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var transaction = connection.BeginTransaction();

        int lapId;
        using (var lapCommand = connection.CreateCommand())
        {
            lapCommand.Transaction = transaction;
            lapCommand.CommandText = """
                INSERT INTO Laps (SessionId, LapNumber, LapTimeSeconds, RecordedAtUtc)
                VALUES ($sessionId, $lapNumber, $lapTimeSeconds, $recordedAtUtc);
                SELECT last_insert_rowid();
                """;
            lapCommand.Parameters.AddWithValue("$sessionId", sessionId);
            lapCommand.Parameters.AddWithValue("$lapNumber", lapNumber);
            lapCommand.Parameters.AddWithValue("$lapTimeSeconds", lapTimeSeconds);
            lapCommand.Parameters.AddWithValue("$recordedAtUtc", DateTime.UtcNow.ToString("O"));
            lapId = Convert.ToInt32((long)lapCommand.ExecuteScalar()!);
        }

        using (var sampleCommand = connection.CreateCommand())
        {
            sampleCommand.Transaction = transaction;
            sampleCommand.CommandText = """
                INSERT INTO LapSamples (LapId, LapDistPct, SpeedKph, Throttle, Brake, Rpm, Gear, SteeringAngleDeg, ElapsedSeconds, Lat, Lon)
                VALUES ($lapId, $lapDistPct, $speedKph, $throttle, $brake, $rpm, $gear, $steeringAngleDeg, $elapsed, $lat, $lon);
                """;
            var lapIdParam = sampleCommand.Parameters.Add("$lapId", SqliteType.Integer);
            var lapDistPctParam = sampleCommand.Parameters.Add("$lapDistPct", SqliteType.Real);
            var speedKphParam = sampleCommand.Parameters.Add("$speedKph", SqliteType.Real);
            var throttleParam = sampleCommand.Parameters.Add("$throttle", SqliteType.Real);
            var brakeParam = sampleCommand.Parameters.Add("$brake", SqliteType.Real);
            var rpmParam = sampleCommand.Parameters.Add("$rpm", SqliteType.Real);
            var gearParam = sampleCommand.Parameters.Add("$gear", SqliteType.Integer);
            var steeringAngleDegParam = sampleCommand.Parameters.Add("$steeringAngleDeg", SqliteType.Real);
            var elapsedParam = sampleCommand.Parameters.Add("$elapsed", SqliteType.Real);
            var latParam = sampleCommand.Parameters.Add("$lat", SqliteType.Real);
            var lonParam = sampleCommand.Parameters.Add("$lon", SqliteType.Real);

            foreach (var sample in samples)
            {
                lapIdParam.Value = lapId;
                lapDistPctParam.Value = sample.LapDistPct;
                speedKphParam.Value = sample.SpeedKph;
                throttleParam.Value = sample.Throttle;
                brakeParam.Value = sample.Brake;
                rpmParam.Value = sample.Rpm;
                gearParam.Value = sample.Gear;
                steeringAngleDegParam.Value = sample.SteeringAngleDeg;
                elapsedParam.Value = sample.ElapsedSeconds;
                latParam.Value = sample.Lat;
                lonParam.Value = sample.Lon;
                sampleCommand.ExecuteNonQuery();
            }
        }

        transaction.Commit();
        return lapId;
    }

    public List<LapListItem> GetLaps()
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();

        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT l.Id, s.TrackName, s.CarName, l.LapNumber, l.LapTimeSeconds, l.RecordedAtUtc,
                   l.LapTimeSeconds = (
                       SELECT MIN(l2.LapTimeSeconds) FROM Laps l2
                       JOIN Sessions s2 ON s2.Id = l2.SessionId
                       WHERE s2.TrackName = s.TrackName AND s2.CarName = s.CarName) AS IsBest
            FROM Laps l
            JOIN Sessions s ON s.Id = l.SessionId
            ORDER BY l.RecordedAtUtc DESC;
            """;

        var results = new List<LapListItem>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            results.Add(new LapListItem(
                LapId: reader.GetInt32(0),
                TrackName: reader.GetString(1),
                CarName: reader.GetString(2),
                LapNumber: reader.GetInt32(3),
                LapTimeSeconds: reader.GetDouble(4),
                RecordedAtUtc: DateTime.Parse(reader.GetString(5), System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind).ToUniversalTime(),
                IsBest: reader.GetInt32(6) == 1));
        }
        return results;
    }

    public List<LapSamplePoint> GetLapSamples(int lapId)
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();

        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT LapDistPct, SpeedKph, Throttle, Brake, Rpm, Gear, SteeringAngleDeg, ElapsedSeconds, Lat, Lon
            FROM LapSamples
            WHERE LapId = $lapId
            ORDER BY LapDistPct ASC;
            """;
        command.Parameters.AddWithValue("$lapId", lapId);

        var results = new List<LapSamplePoint>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            results.Add(new LapSamplePoint(
                LapDistPct: reader.GetDouble(0),
                SpeedKph: reader.GetDouble(1),
                Throttle: reader.GetDouble(2),
                Brake: reader.GetDouble(3),
                Rpm: reader.GetDouble(4),
                Gear: reader.GetInt32(5),
                SteeringAngleDeg: reader.GetDouble(6),
                ElapsedSeconds: reader.GetDouble(7),
                Lat: reader.GetDouble(8),
                Lon: reader.GetDouble(9)));
        }
        return results;
    }

    public void DeleteLap(int lapId)
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var transaction = connection.BeginTransaction();

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DELETE FROM LapSamples WHERE LapId = $lapId;
            DELETE FROM Laps WHERE Id = $lapId;
            """;
        command.Parameters.AddWithValue("$lapId", lapId);
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    /// <summary>Aynı pist+araçtaki en hızlı turun örnekleri; yoksa null.</summary>
    public List<LapSamplePoint>? GetBestLapSamples(string trackName, string carName)
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();

        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT l.Id FROM Laps l
            JOIN Sessions s ON s.Id = l.SessionId
            WHERE s.TrackName = $track AND s.CarName = $car
              AND EXISTS (SELECT 1 FROM LapSamples ls WHERE ls.LapId = l.Id AND ls.ElapsedSeconds > 0)
            ORDER BY l.LapTimeSeconds ASC
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$track", trackName);
        command.Parameters.AddWithValue("$car", carName);

        var id = command.ExecuteScalar();
        return id == null ? null : GetLapSamples(Convert.ToInt32((long)id));
    }
}
