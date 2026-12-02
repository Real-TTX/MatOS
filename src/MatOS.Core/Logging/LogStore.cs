using System.Globalization;
using MatOS.Core.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace MatOS.Core.Logging;

/// <summary>
/// The kept log and the audit log: a SQLite file of their own (<c>/data/logs/matos-log.db</c>), apart from the database of MatOS so that a busy log neither
/// grows nor locks it. Two tables, <c>LogEntry</c> and <c>AuditEntry</c>; the time is kept as milliseconds since 1970 (UTC). Plain SQL: the rows are
/// written once and never changed, they need no EF entity. docs/ARCHITECTURE.md "Logging".
/// </summary>
public sealed class LogStore
{
    public const string FileName = "matos-log.db";

    private readonly string _connectionString;
    private readonly object _createLock = new();
    private bool _created;

    public LogStore(AppPaths paths)
        : this(Path.Combine(paths.LogsPath, FileName))
    {
    }

    public LogStore(string path)
    {
        FilePath = path;
        _connectionString = new SqliteConnectionStringBuilder { DataSource = path, DefaultTimeout = 10 }.ToString();
    }

    public string FilePath { get; }

    /// <summary>The most failed sign-ins the audit log keeps (they come from anyone: a flood must not push out who did what).</summary>
    public const int MaxFailedSignIns = 10_000;

    /// <summary>The largest the write-ahead log is left after a checkpoint (each connection sets it).</summary>
    public const long JournalSizeLimit = 16L * 1024 * 1024;

    /// <summary>
    /// The size of the database file in bytes: what the lines take once the write-ahead log is in it (<see cref="Clean"/> checkpoints before it measures). The WAL
    /// is not counted: with pooled connections it is kept, at most <see cref="JournalSizeLimit"/> after a checkpoint.
    /// </summary>
    public long SizeBytes => File.Exists(FilePath) ? new FileInfo(FilePath).Length : 0;

    private SqliteConnection Open()
    {
        EnsureCreated();
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var limit = connection.CreateCommand();
        limit.CommandText = "PRAGMA journal_size_limit=" + JournalSizeLimit.ToString(CultureInfo.InvariantCulture) + ";";
        limit.ExecuteNonQuery();
        return connection;
    }

    /// <summary>Creates the file and its tables when they are not there.</summary>
    public void EnsureCreated()
    {
        if (_created)
        {
            return;
        }

        lock (_createLock)
        {
            if (_created)
            {
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            using var connection = new SqliteConnection(_connectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                PRAGMA journal_mode=WAL;
                CREATE TABLE IF NOT EXISTS LogEntry (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Time INTEGER NOT NULL,
                    Level INTEGER NOT NULL,
                    Area TEXT NOT NULL,
                    Category TEXT NOT NULL,
                    EventId INTEGER NOT NULL DEFAULT 0,
                    Message TEXT NOT NULL,
                    Exception TEXT NULL,
                    RequestId TEXT NULL,
                    User TEXT NULL,
                    App TEXT NULL,
                    JobId INTEGER NULL,
                    Target TEXT NULL);
                CREATE INDEX IF NOT EXISTS IX_LogEntry_Time ON LogEntry (Time);
                CREATE INDEX IF NOT EXISTS IX_LogEntry_App ON LogEntry (App, Time);
                CREATE INDEX IF NOT EXISTS IX_LogEntry_RequestId ON LogEntry (RequestId);
                CREATE TABLE IF NOT EXISTS AuditEntry (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Time INTEGER NOT NULL,
                    Actor TEXT NOT NULL,
                    UserId INTEGER NULL,
                    Ip TEXT NULL,
                    Via TEXT NOT NULL,
                    Action TEXT NOT NULL,
                    Target TEXT NULL,
                    Detail TEXT NULL,
                    Outcome INTEGER NOT NULL,
                    RequestId TEXT NULL,
                    App TEXT NULL);
                CREATE INDEX IF NOT EXISTS IX_AuditEntry_Time ON AuditEntry (Time);
                CREATE INDEX IF NOT EXISTS IX_AuditEntry_App ON AuditEntry (App, Time);
                """;
            command.ExecuteNonQuery();
            _created = true;
        }
    }

    /// <summary>Writes lines in one transaction.</summary>
    public void Add(IReadOnlyList<LogRecord> records)
    {
        if (records.Count == 0)
        {
            return;
        }

        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO LogEntry (Time, Level, Area, Category, EventId, Message, Exception, RequestId, User, App, JobId, Target)
            VALUES ($time, $level, $area, $category, $event, $message, $exception, $request, $user, $app, $job, $target)
            """;
        var time = command.Parameters.Add("$time", SqliteType.Integer);
        var level = command.Parameters.Add("$level", SqliteType.Integer);
        var area = command.Parameters.Add("$area", SqliteType.Text);
        var category = command.Parameters.Add("$category", SqliteType.Text);
        var eventId = command.Parameters.Add("$event", SqliteType.Integer);
        var message = command.Parameters.Add("$message", SqliteType.Text);
        var exception = command.Parameters.Add("$exception", SqliteType.Text);
        var request = command.Parameters.Add("$request", SqliteType.Text);
        var user = command.Parameters.Add("$user", SqliteType.Text);
        var app = command.Parameters.Add("$app", SqliteType.Text);
        var job = command.Parameters.Add("$job", SqliteType.Integer);
        var target = command.Parameters.Add("$target", SqliteType.Text);
        foreach (var r in records)
        {
            time.Value = ToMillis(r.Time);
            level.Value = (int)r.Level;
            area.Value = r.Area;
            category.Value = r.Category;
            eventId.Value = r.EventId;
            message.Value = r.Message;
            exception.Value = (object?)r.Exception ?? DBNull.Value;
            request.Value = (object?)r.RequestId ?? DBNull.Value;
            user.Value = (object?)r.User ?? DBNull.Value;
            app.Value = (object?)r.App ?? DBNull.Value;
            job.Value = (object?)r.JobId ?? DBNull.Value;
            target.Value = (object?)r.Target ?? DBNull.Value;
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>Writes one entry of the audit log at once (it must not wait for a batch) and returns its id.</summary>
    public long AddAudit(AuditRecord record)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO AuditEntry (Time, Actor, UserId, Ip, Via, Action, Target, Detail, Outcome, RequestId, App)
            VALUES ($time, $actor, $user, $ip, $via, $action, $target, $detail, $outcome, $request, $app);
            SELECT last_insert_rowid();
            """;
        command.Parameters.AddWithValue("$time", ToMillis(record.Time));
        command.Parameters.AddWithValue("$actor", record.Actor);
        command.Parameters.AddWithValue("$user", (object?)record.UserId ?? DBNull.Value);
        command.Parameters.AddWithValue("$ip", (object?)record.Ip ?? DBNull.Value);
        command.Parameters.AddWithValue("$via", record.Via);
        command.Parameters.AddWithValue("$action", record.Action);
        command.Parameters.AddWithValue("$target", (object?)record.Target ?? DBNull.Value);
        command.Parameters.AddWithValue("$detail", (object?)record.Detail ?? DBNull.Value);
        command.Parameters.AddWithValue("$outcome", (int)record.Outcome);
        command.Parameters.AddWithValue("$request", (object?)record.RequestId ?? DBNull.Value);
        command.Parameters.AddWithValue("$app", (object?)record.App ?? DBNull.Value);
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>The lines that match, newest first unless the query says otherwise.</summary>
    public LogPage<LogRecord> Query(LogQuery query)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        var where = new List<string>();
        if (query.Level is { } level)
        {
            where.Add("Level >= $level");
            command.Parameters.AddWithValue("$level", (int)level);
        }

        if (!string.IsNullOrEmpty(query.Area))
        {
            where.Add("Area = $area");
            command.Parameters.AddWithValue("$area", query.Area);
        }

        if (!string.IsNullOrEmpty(query.App))
        {
            where.Add("App = $app");
            command.Parameters.AddWithValue("$app", query.App);
        }

        if (query.JobId is { } job)
        {
            where.Add("JobId = $job");
            command.Parameters.AddWithValue("$job", job);
        }

        if (!string.IsNullOrEmpty(query.RequestId))
        {
            where.Add("RequestId = $request");
            command.Parameters.AddWithValue("$request", query.RequestId);
        }

        AddRange(command, where, query.From, query.To);
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            where.Add("(Message LIKE $q ESCAPE '\\' OR Exception LIKE $q ESCAPE '\\' OR Category LIKE $q ESCAPE '\\' OR RequestId LIKE $q ESCAPE '\\' OR App LIKE $q ESCAPE '\\' OR Target LIKE $q ESCAPE '\\' OR User LIKE $q ESCAPE '\\')");
            command.Parameters.AddWithValue("$q", Like(query.Search));
        }

        var filter = where.Count == 0 ? string.Empty : " WHERE " + string.Join(" AND ", where);
        command.CommandText = "SELECT COUNT(*) FROM LogEntry";
        var total = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        command.CommandText = "SELECT COUNT(*) FROM LogEntry" + filter;
        var matching = where.Count == 0 ? total : Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);

        command.CommandText = "SELECT Id, Time, Level, Area, Category, EventId, Message, Exception, RequestId, User, App, JobId, Target FROM LogEntry" + filter +
            (query.Descending ? " ORDER BY Id DESC" : " ORDER BY Id") + " LIMIT $take OFFSET $skip";
        command.Parameters.AddWithValue("$take", Math.Max(0, query.Take));
        command.Parameters.AddWithValue("$skip", Math.Max(0, query.Skip));
        var items = new List<LogRecord>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                items.Add(ReadLog(reader));
            }
        }

        return new LogPage<LogRecord>(items, matching, total);
    }

    public LogRecord? Get(long id)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id, Time, Level, Area, Category, EventId, Message, Exception, RequestId, User, App, JobId, Target FROM LogEntry WHERE Id = $id";
        command.Parameters.AddWithValue("$id", id);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadLog(reader) : null;
    }

    public LogPage<AuditRecord> QueryAudit(AuditQuery query)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        var where = new List<string>();
        if (!string.IsNullOrEmpty(query.Kind))
        {
            where.Add("(Action = $kind OR Action LIKE $kindPrefix ESCAPE '\\')");
            command.Parameters.AddWithValue("$kind", query.Kind);
            command.Parameters.AddWithValue("$kindPrefix", Escape(query.Kind) + ".%");
        }

        if (query.Outcome is { } outcome)
        {
            where.Add("Outcome = $outcome");
            command.Parameters.AddWithValue("$outcome", (int)outcome);
        }

        if (!string.IsNullOrEmpty(query.App))
        {
            where.Add("App = $app");
            command.Parameters.AddWithValue("$app", query.App);
        }

        AddRange(command, where, query.From, query.To);
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            where.Add("(Actor LIKE $q ESCAPE '\\' OR Action LIKE $q ESCAPE '\\' OR Target LIKE $q ESCAPE '\\' OR Detail LIKE $q ESCAPE '\\' OR Ip LIKE $q ESCAPE '\\' OR App LIKE $q ESCAPE '\\' OR RequestId LIKE $q ESCAPE '\\')");
            command.Parameters.AddWithValue("$q", Like(query.Search));
        }

        var filter = where.Count == 0 ? string.Empty : " WHERE " + string.Join(" AND ", where);
        command.CommandText = "SELECT COUNT(*) FROM AuditEntry";
        var total = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        command.CommandText = "SELECT COUNT(*) FROM AuditEntry" + filter;
        var matching = where.Count == 0 ? total : Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        command.CommandText = "SELECT Id, Time, Actor, UserId, Ip, Via, Action, Target, Detail, Outcome, RequestId, App FROM AuditEntry" + filter +
            (query.Descending ? " ORDER BY Id DESC" : " ORDER BY Id") + " LIMIT $take OFFSET $skip";
        command.Parameters.AddWithValue("$take", Math.Max(0, query.Take));
        command.Parameters.AddWithValue("$skip", Math.Max(0, query.Skip));
        var items = new List<AuditRecord>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                items.Add(ReadAudit(reader));
            }
        }

        return new LogPage<AuditRecord>(items, matching, total);
    }

    public AuditRecord? GetAudit(long id)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id, Time, Actor, UserId, Ip, Via, Action, Target, Detail, Outcome, RequestId, App FROM AuditEntry WHERE Id = $id";
        command.Parameters.AddWithValue("$id", id);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadAudit(reader) : null;
    }

    /// <summary>
    /// Removes what is older than the settings keep, and the oldest lines while the file is larger than allowed (a tenth at a time); compacts the file after a
    /// large removal. Returns the lines and the entries removed.
    /// </summary>
    public (int Lines, int Entries) Clean(LogSettings settings, DateTime now)
    {
        settings = settings.Normalized();
        int lines, entries;
        using (var connection = Open())
        {
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM LogEntry WHERE Time < $before";
            command.Parameters.AddWithValue("$before", ToMillis(now.AddDays(-settings.KeepDays)));
            lines = command.ExecuteNonQuery();

            command.Parameters.Clear();
            command.CommandText = "DELETE FROM AuditEntry WHERE Time < $before";
            command.Parameters.AddWithValue("$before", ToMillis(now.AddDays(-settings.AuditKeepDays)));
            entries = command.ExecuteNonQuery();

            // Failed sign-ins come from anyone: however many are recorded, they keep at most their share and never push out who did what.
            command.Parameters.Clear();
            command.CommandText = "DELETE FROM AuditEntry WHERE Action = 'signin.failed' AND Id NOT IN (SELECT Id FROM AuditEntry WHERE Action = 'signin.failed' ORDER BY Id DESC LIMIT $keep)";
            command.Parameters.AddWithValue("$keep", MaxFailedSignIns);
            entries += command.ExecuteNonQuery();
        }

        // The size is the database file once the write-ahead log is in it: a checkpoint first, then whole tenths of the oldest lines until it fits.
        var limit = settings.MaxMegabytes * 1024L * 1024L;
        Compact(vacuum: false);
        for (var round = 0; round < 10 && SizeBytes > limit; round++)
        {
            int removed;
            using (var connection = Open())
            {
                using var command = connection.CreateCommand();
                command.CommandText = "DELETE FROM LogEntry WHERE Id IN (SELECT Id FROM LogEntry ORDER BY Id LIMIT (SELECT MAX(1, COUNT(*) / 10) FROM LogEntry))";
                removed = command.ExecuteNonQuery();
            }

            lines += removed;
            Compact(vacuum: true);
            if (removed == 0)
            {
                break;
            }
        }

        if (lines > 10_000)
        {
            Compact(vacuum: true);
        }

        return (lines, entries);
    }

    /// <summary>
    /// Moves the write-ahead log into the database and empties it (<c>wal_checkpoint(TRUNCATE)</c>), after a <c>VACUUM</c> when asked: a VACUUM in WAL mode writes the
    /// whole database into the WAL, so the checkpoint comes after it, or the file would stay twice as large.
    /// </summary>
    private void Compact(bool vacuum)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = vacuum ? "VACUUM; PRAGMA wal_checkpoint(TRUNCATE);" : "PRAGMA wal_checkpoint(TRUNCATE);";
        command.ExecuteNonQuery();
    }

    private static void AddRange(SqliteCommand command, List<string> where, DateTime? from, DateTime? to)
    {
        if (from is { } start)
        {
            where.Add("Time >= $from");
            command.Parameters.AddWithValue("$from", ToMillis(start));
        }

        if (to is { } end)
        {
            where.Add("Time < $to");
            command.Parameters.AddWithValue("$to", ToMillis(end));
        }
    }

    private static LogRecord ReadLog(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt64(0),
        Time = FromMillis(reader.GetInt64(1)),
        Level = (LogLevel)reader.GetInt32(2),
        Area = reader.GetString(3),
        Category = reader.GetString(4),
        EventId = reader.GetInt32(5),
        Message = reader.GetString(6),
        Exception = reader.IsDBNull(7) ? null : reader.GetString(7),
        RequestId = reader.IsDBNull(8) ? null : reader.GetString(8),
        User = reader.IsDBNull(9) ? null : reader.GetString(9),
        App = reader.IsDBNull(10) ? null : reader.GetString(10),
        JobId = reader.IsDBNull(11) ? null : reader.GetInt64(11),
        Target = reader.IsDBNull(12) ? null : reader.GetString(12),
    };

    private static AuditRecord ReadAudit(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt64(0),
        Time = FromMillis(reader.GetInt64(1)),
        Actor = reader.GetString(2),
        UserId = reader.IsDBNull(3) ? null : reader.GetInt64(3),
        Ip = reader.IsDBNull(4) ? null : reader.GetString(4),
        Via = reader.GetString(5),
        Action = reader.GetString(6),
        Target = reader.IsDBNull(7) ? null : reader.GetString(7),
        Detail = reader.IsDBNull(8) ? null : reader.GetString(8),
        Outcome = (AuditOutcome)reader.GetInt32(9),
        RequestId = reader.IsDBNull(10) ? null : reader.GetString(10),
        App = reader.IsDBNull(11) ? null : reader.GetString(11),
    };

    /// <summary>A search for LIKE: its wildcards escaped, inside <c>%...%</c>.</summary>
    public static string Like(string text) => "%" + Escape(text.Trim()) + "%";

    private static string Escape(string text) => text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);

    private static long ToMillis(DateTime time)
        => new DateTimeOffset(time.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(time, DateTimeKind.Utc) : time.ToUniversalTime()).ToUnixTimeMilliseconds();

    private static DateTime FromMillis(long millis) => DateTimeOffset.FromUnixTimeMilliseconds(millis).UtcDateTime;
}
