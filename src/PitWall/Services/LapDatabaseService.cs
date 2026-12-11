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

        _connectionString = $"Data Source={dbPath};Pooling=False;Default Timeout=10";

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

        // Oturum geçmişi geçişi (idempotent): Sessions meta sütunları + SessionLaps tablosu.
        foreach (var (col, def) in new[]
        {
            ("SessionType", "TEXT NOT NULL DEFAULT ''"), ("SubSessionId", "INTEGER NOT NULL DEFAULT 0"),
            ("SessionNum", "INTEGER NOT NULL DEFAULT 0"), ("StartPosition", "INTEGER NOT NULL DEFAULT 0"),
            ("FinishPosition", "INTEGER NOT NULL DEFAULT 0"), ("Incidents", "INTEGER NOT NULL DEFAULT 0"),
            ("FieldSize", "INTEGER NOT NULL DEFAULT 0"), ("Sof", "INTEGER NOT NULL DEFAULT 0"),
            ("TrackLengthM", "REAL NOT NULL DEFAULT 0"),
        })
        {
            if (HasColumn(connection, "Sessions", col)) continue;
            using var add = connection.CreateCommand();
            add.CommandText = $"ALTER TABLE Sessions ADD COLUMN {col} {def};";
            add.ExecuteNonQuery();
        }

        using (var history = connection.CreateCommand())
        {
            history.CommandText = """
                CREATE TABLE IF NOT EXISTS SessionLaps (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    SessionId INTEGER NOT NULL REFERENCES Sessions(Id),
                    LapNumber INTEGER NOT NULL,
                    LapTime REAL NOT NULL,
                    IsValid INTEGER NOT NULL,
                    HasPit INTEGER NOT NULL,
                    UnderYellow INTEGER NOT NULL,
                    Incidents INTEGER NOT NULL,
                    OffTracks INTEGER NOT NULL,
                    FuelUsed REAL,
                    FuelLeft REAL,
                    Position INTEGER NOT NULL,
                    ClassPosition INTEGER NOT NULL,
                    Sectors TEXT NOT NULL,
                    MaxSpeed REAL NOT NULL,
                    CoastS REAL NOT NULL,
                    FullThrottlePct REAL NOT NULL,
                    BrakingPct REAL NOT NULL,
                    TrackTemp REAL NOT NULL,
                    AirTemp REAL NOT NULL,
                    SessionTime REAL NOT NULL,
                    LapId INTEGER NULL
                );
                CREATE INDEX IF NOT EXISTS IX_SessionLaps_SessionId ON SessionLaps(SessionId);
                """;
            history.ExecuteNonQuery();
        }

        // UI okurken telemetri thread'i yazabilsin diye WAL (dosyada kalıcıdır).
        using var wal = connection.CreateCommand();
        wal.CommandText = "PRAGMA journal_mode=WAL;";
        wal.ExecuteScalar();
    }

    private static bool HasColumn(SqliteConnection connection, string table, string column)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info({table});";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (string.Equals(r.GetString(1), column, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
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

    /// <summary>Meta verili oturum oluşturur (SessionTracker kullanır).</summary>
    public int CreateSession(string trackName, string carName, SessionMeta meta)
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();

        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO Sessions (TrackName, CarName, StartedAtUtc, SessionType, SubSessionId, SessionNum,
                                  StartPosition, FinishPosition, Incidents, FieldSize, Sof, TrackLengthM)
            VALUES ($trackName, $carName, $startedAtUtc, $type, $sub, $num, $start, $finish, $inc, $field, $sof, $len);
            SELECT last_insert_rowid();
            """;
        command.Parameters.AddWithValue("$trackName", trackName);
        command.Parameters.AddWithValue("$carName", carName);
        command.Parameters.AddWithValue("$startedAtUtc", DateTime.UtcNow.ToString("O"));
        AddMetaParameters(command, meta);

        return Convert.ToInt32((long)command.ExecuteScalar()!);
    }

    private static void AddMetaParameters(SqliteCommand command, SessionMeta meta)
    {
        command.Parameters.AddWithValue("$type", meta.SessionType ?? "");
        command.Parameters.AddWithValue("$sub", meta.SubSessionId);
        command.Parameters.AddWithValue("$num", meta.SessionNum);
        command.Parameters.AddWithValue("$start", meta.StartPosition);
        command.Parameters.AddWithValue("$finish", meta.FinishPosition);
        command.Parameters.AddWithValue("$inc", meta.Incidents);
        command.Parameters.AddWithValue("$field", meta.FieldSize);
        command.Parameters.AddWithValue("$sof", meta.Sof);
        command.Parameters.AddWithValue("$len", meta.TrackLengthM);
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
            UPDATE SessionLaps SET LapId = NULL WHERE LapId = $lapId;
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

    // ---------- Oturum geçmişi (SÖZLEŞME: imzalar değişmez, yalnızca eklenebilir) ----------

    private const string SessionSelect = """
        SELECT s.Id, s.TrackName, s.CarName, s.StartedAtUtc, s.SessionType, s.SubSessionId, s.StartPosition,
               s.FinishPosition, s.Incidents, s.FieldSize, s.Sof, s.TrackLengthM,
               (SELECT COUNT(*) FROM SessionLaps x WHERE x.SessionId = s.Id),
               (SELECT COUNT(*) FROM SessionLaps x WHERE x.SessionId = s.Id AND x.IsValid = 1),
               (SELECT MIN(x.LapTime) FROM SessionLaps x WHERE x.SessionId = s.Id AND x.IsValid = 1 AND x.LapTime > 0),
               (SELECT COUNT(*) FROM Laps l WHERE l.SessionId = s.Id),
               (SELECT MIN(l.LapTimeSeconds) FROM Laps l WHERE l.SessionId = s.Id)
        FROM Sessions s
        """;

    private static SessionListItem ReadSession(SqliteDataReader r)
    {
        var sessionLaps = r.GetInt32(12);
        var legacy = sessionLaps == 0; // SessionLaps satırı yok: Laps tablosundan türet, hepsi geçerli.
        var best = legacy ? (r.IsDBNull(16) ? 0 : r.GetDouble(16)) : (r.IsDBNull(14) ? 0 : r.GetDouble(14));
        return new SessionListItem(
            r.GetInt32(0), r.GetString(1), r.GetString(2),
            DateTime.Parse(r.GetString(3), System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind).ToUniversalTime())
        {
            SessionType = r.GetString(4),
            SubSessionId = r.GetInt32(5),
            StartPosition = r.GetInt32(6),
            FinishPosition = r.GetInt32(7),
            Incidents = r.GetInt32(8),
            FieldSize = r.GetInt32(9),
            Sof = r.GetInt32(10),
            TrackLengthM = r.GetDouble(11),
            LapCount = legacy ? r.GetInt32(15) : sessionLaps,
            ValidLapCount = legacy ? r.GetInt32(15) : r.GetInt32(13),
            BestLap = best,
        };
    }

    /// <summary>Tüm oturumlar, yeniden eskiye.</summary>
    public List<SessionListItem> GetSessions()
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = SessionSelect + " ORDER BY s.StartedAtUtc DESC, s.Id DESC;";
        var results = new List<SessionListItem>();
        using var reader = command.ExecuteReader();
        while (reader.Read()) results.Add(ReadSession(reader));
        return results;
    }

    public SessionListItem? GetSession(int sessionId)
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = SessionSelect + " WHERE s.Id = $id;";
        command.Parameters.AddWithValue("$id", sessionId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadSession(reader) : null;
    }

    private static double? NullIfNaN(double v) => double.IsNaN(v) || double.IsInfinity(v) ? null : v;

    private static string FormatSectors(IReadOnlyList<double> sectors) =>
        string.Join(';', sectors.Select(x => x.ToString("R", System.Globalization.CultureInfo.InvariantCulture)));

    private static List<double> ParseSectors(string text) =>
        text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => double.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToList();

    /// <summary>Oturumun tüm turları (geçersizler dahil), tur sırasıyla.</summary>
    public List<LapRecord> GetSessionLaps(int sessionId)
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();
        var results = new List<LapRecord>();

        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT LapNumber, LapTime, IsValid, HasPit, UnderYellow, Incidents, OffTracks, FuelUsed, FuelLeft,
                       Position, ClassPosition, Sectors, MaxSpeed, CoastS, FullThrottlePct, BrakingPct,
                       TrackTemp, AirTemp, SessionTime, LapId
                FROM SessionLaps WHERE SessionId = $id ORDER BY LapNumber ASC, Id ASC;
                """;
            command.Parameters.AddWithValue("$id", sessionId);
            using var r = command.ExecuteReader();
            while (r.Read())
            {
                results.Add(new LapRecord(r.GetInt32(0), r.GetDouble(1))
                {
                    IsValid = r.GetInt32(2) != 0,
                    HasPit = r.GetInt32(3) != 0,
                    UnderYellow = r.GetInt32(4) != 0,
                    Incidents = r.GetInt32(5),
                    OffTracks = r.GetInt32(6),
                    FuelUsedL = r.IsDBNull(7) ? double.NaN : r.GetDouble(7),
                    FuelLeftL = r.IsDBNull(8) ? double.NaN : r.GetDouble(8),
                    Position = r.GetInt32(9),
                    ClassPosition = r.GetInt32(10),
                    Sectors = ParseSectors(r.GetString(11)),
                    MaxSpeedKph = r.GetDouble(12),
                    CoastSeconds = r.GetDouble(13),
                    FullThrottlePct = r.GetDouble(14),
                    BrakingPct = r.GetDouble(15),
                    TrackTempC = r.GetDouble(16),
                    AirTempC = r.GetDouble(17),
                    SessionTime = r.GetDouble(18),
                    LapId = r.IsDBNull(19) ? null : r.GetInt32(19),
                });
            }
        }

        if (results.Count > 0) return results;

        // Eski oturum: SessionLaps yok, Laps tablosundan türet (hepsi geçerli).
        using var legacy = connection.CreateCommand();
        legacy.CommandText = "SELECT Id, LapNumber, LapTimeSeconds FROM Laps WHERE SessionId = $id ORDER BY LapNumber ASC, Id ASC;";
        legacy.Parameters.AddWithValue("$id", sessionId);
        using var lr = legacy.ExecuteReader();
        while (lr.Read())
            results.Add(new LapRecord(lr.GetInt32(1), lr.GetDouble(2)) { IsValid = true, LapId = lr.GetInt32(0) });
        return results;
    }

    /// <summary>Oturuma bir tur özeti ekler (LapId doluysa örnekli tura bağlanır).</summary>
    public void SaveSessionLap(int sessionId, LapRecord lap)
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO SessionLaps (SessionId, LapNumber, LapTime, IsValid, HasPit, UnderYellow, Incidents, OffTracks,
                FuelUsed, FuelLeft, Position, ClassPosition, Sectors, MaxSpeed, CoastS, FullThrottlePct, BrakingPct,
                TrackTemp, AirTemp, SessionTime, LapId)
            VALUES ($sid, $num, $time, $valid, $pit, $yellow, $inc, $off, $fu, $fl, $pos, $cpos, $sectors, $max,
                $coast, $full, $brake, $tt, $at, $st, $lapId);
            """;
        command.Parameters.AddWithValue("$sid", sessionId);
        command.Parameters.AddWithValue("$num", lap.LapNumber);
        command.Parameters.AddWithValue("$time", lap.LapTime);
        command.Parameters.AddWithValue("$valid", lap.IsValid ? 1 : 0);
        command.Parameters.AddWithValue("$pit", lap.HasPit ? 1 : 0);
        command.Parameters.AddWithValue("$yellow", lap.UnderYellow ? 1 : 0);
        command.Parameters.AddWithValue("$inc", lap.Incidents);
        command.Parameters.AddWithValue("$off", lap.OffTracks);
        command.Parameters.AddWithValue("$fu", (object?)NullIfNaN(lap.FuelUsedL) ?? DBNull.Value);
        command.Parameters.AddWithValue("$fl", (object?)NullIfNaN(lap.FuelLeftL) ?? DBNull.Value);
        command.Parameters.AddWithValue("$pos", lap.Position);
        command.Parameters.AddWithValue("$cpos", lap.ClassPosition);
        command.Parameters.AddWithValue("$sectors", FormatSectors(lap.Sectors));
        command.Parameters.AddWithValue("$max", NullIfNaN(lap.MaxSpeedKph) ?? 0);
        command.Parameters.AddWithValue("$coast", NullIfNaN(lap.CoastSeconds) ?? 0);
        command.Parameters.AddWithValue("$full", NullIfNaN(lap.FullThrottlePct) ?? 0);
        command.Parameters.AddWithValue("$brake", NullIfNaN(lap.BrakingPct) ?? 0);
        command.Parameters.AddWithValue("$tt", NullIfNaN(lap.TrackTempC) ?? 0);
        command.Parameters.AddWithValue("$at", NullIfNaN(lap.AirTempC) ?? 0);
        command.Parameters.AddWithValue("$st", NullIfNaN(lap.SessionTime) ?? 0);
        command.Parameters.AddWithValue("$lapId", (object?)lap.LapId ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    public void UpdateSessionMeta(int sessionId, SessionMeta meta)
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE Sessions SET SessionType = $type, SubSessionId = $sub, SessionNum = $num, StartPosition = $start,
                FinishPosition = $finish, Incidents = $inc, FieldSize = $field, Sof = $sof, TrackLengthM = $len
            WHERE Id = $id;
            """;
        command.Parameters.AddWithValue("$id", sessionId);
        AddMetaParameters(command, meta);
        command.ExecuteNonQuery();
    }

    /// <summary>Oturumun örnekli (temiz) turları.</summary>
    public List<LapListItem> GetLapsForSession(int sessionId)
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT l.Id, s.TrackName, s.CarName, l.LapNumber, l.LapTimeSeconds, l.RecordedAtUtc,
                   l.LapTimeSeconds = (SELECT MIN(l2.LapTimeSeconds) FROM Laps l2 WHERE l2.SessionId = s.Id) AS IsBest
            FROM Laps l
            JOIN Sessions s ON s.Id = l.SessionId
            WHERE l.SessionId = $id
            ORDER BY l.LapNumber ASC, l.Id ASC;
            """;
        command.Parameters.AddWithValue("$id", sessionId);
        var results = new List<LapListItem>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            results.Add(new LapListItem(
                reader.GetInt32(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3), reader.GetDouble(4),
                DateTime.Parse(reader.GetString(5), System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind).ToUniversalTime(),
                reader.GetInt32(6) == 1));
        }
        return results;
    }
}
