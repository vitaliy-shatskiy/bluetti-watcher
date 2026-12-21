using System.Collections.Frozen;
using System.Text.Json;
using BluettiWatcher.Decision;
using BluettiWatcher.Io;
using Microsoft.Data.Sqlite;

namespace BluettiWatcher.Storage;

/// <summary>
/// station.db: one row per reading (accepted, missed or rejected with its reason), raw rows kept RawRetentionDays, then
/// folded into 5-minute aggregates kept forever; events; the decision state; meta. Times are Unix seconds.
/// On disk: a NEW file is created with 1 KB pages (a poll rewrites about three pages, so the WAL takes ~3.5 KB a poll
/// instead of ~13 KB at 4 KB pages), in WAL with synchronous=NORMAL (a commit is never flushed; a checkpoint every ~1000
/// pages flushes twice), and the WAL file is cut back to <see cref="WalLimitBytes"/> after each checkpoint. An EXISTING
/// file is opened as it is, whatever its page size: its page size and journal mode are never changed (a rebuild in place
/// is unsafe while another process holds the -wal file open).
/// Dry run: what the run decided and did not do (the decision state, the wake, every event but an observed one) is kept
/// in memory and shown from there, so no later real run acts on it; what it observed (readings, the cloud's history, what
/// is learned of them, the outage schedule) and what a person picked on its page is written.
/// </summary>
internal sealed class StationStore : IDisposable
{
    /// <summary>The page size a new database is created with.</summary>
    internal const int PageSize = 1024;

    /// <summary>The WAL file is truncated to this after a checkpoint (it peaks at ~1000 pages between checkpoints).</summary>
    internal const long WalLimitBytes = 1_048_576;

    private readonly SqliteConnection _db;
    private readonly Lock _gate = new();
    private SqliteCommand? _insertReading;
    private SqliteCommand? _setMeta;

    /// <summary>Meta row of the decision state.</summary>
    private const string StateKey = "state";
    /// <summary>Meta row of the wake (<see cref="WakeKeeper"/>).</summary>
    internal const string WakeKey = "wake";
    private const string DtekEventPrefix = "dtek-watcher-";

    /// <summary>Meta rows of what a run did: a dry run did none of it.</summary>
    private static readonly FrozenSet<string> DoneKeys = FrozenSet.Create(StringComparer.Ordinal, StateKey, WakeKey);

    /// <summary>Event kinds that say what the station said, not what the run did; the schedule's (<see cref="DtekEventPrefix"/>) are observed too.</summary>
    private static readonly FrozenSet<string> ObservedKinds =
        FrozenSet.Create(StringComparer.Ordinal, StateActions.GridHigh, StationAlarms.Warning, StationAlarms.Fault, StationAlarms.Cleared, StationAlarms.Hot);

    private readonly bool _dryRun;
    /// <summary>Dry run: the meta rows and the events kept off the file.</summary>
    private readonly Dictionary<string, string> _dryMeta = new(StringComparer.Ordinal);
    private readonly List<EventRow> _dryEvents = [];

    /// <summary>The store of <paramref name="config"/>'s data directory, as its run may use it.</summary>
    public static StationStore For(StationConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return new StationStore(Path.Combine(config.DataDir, "station.db"), config.DryRun);
    }

    public StationStore(string path, bool dryRun = false)
    {
        _dryRun = dryRun;
        // A missing or empty file is new; anything else keeps the layout it has.
        bool isNew = !File.Exists(path) || new FileInfo(path).Length == 0;
        SqliteSetup.Init();
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        _db.Open();   // waits on a busy file (the default 30 s busy timeout) rather than throwing
        using var ddl = _db.CreateCommand();
        // Per-connection settings, nothing is written to the file (journal_size_limit = WalLimitBytes).
        ddl.CommandText = "PRAGMA synchronous=NORMAL; PRAGMA cache_size=-512; PRAGMA journal_size_limit=1048576;";
        ddl.ExecuteNonQuery();
        if (isNew)
        {
            ddl.CommandText = "PRAGMA page_size=1024; PRAGMA journal_mode=WAL;";   // the page size is fixed by the first write
            ddl.ExecuteNonQuery();
        }
        ddl.CommandText = """
            CREATE TABLE IF NOT EXISTS reading(at INTEGER NOT NULL, status INTEGER NOT NULL, soc REAL, in_ac REAL, in_dc REAL,
              out_ac REAL, out_dc REAL, volt REAL, hz REAL, mode TEXT, reason TEXT,
              grid_volt REAL, grid_hz REAL, pack_volt REAL, pack_amp REAL, station_min_full REAL, station_min_empty REAL,
              temp_ambient REAL, temp_inverter REAL, temp_pv REAL);
            CREATE INDEX IF NOT EXISTS reading_at ON reading(at);
            CREATE TABLE IF NOT EXISTS agg5(at INTEGER PRIMARY KEY, n INTEGER NOT NULL, soc REAL, soc_min REAL, soc_max REAL,
              in_ac REAL, in_dc REAL, out_ac REAL, out_dc REAL, volt REAL, hz REAL, mains REAL, missed INTEGER NOT NULL, rejected INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS event(at INTEGER NOT NULL, kind TEXT NOT NULL, detail TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS event_at ON event(at);
            CREATE TABLE IF NOT EXISTS meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);
            """;
        ddl.ExecuteNonQuery();
        AddGridColumns(ddl);
        AddStationColumns(ddl);
        // Replaced only when its text differs: a schema write on every open would wait on another connection's lock.
        ddl.CommandText = "SELECT sql FROM sqlite_master WHERE type = 'view' AND name = 'reading_m'";
        if (string.Equals(ddl.ExecuteScalar() as string, MainsView, StringComparison.Ordinal)) return;
        ddl.CommandText = "DROP VIEW IF EXISTS reading_m";
        ddl.ExecuteNonQuery();
        ddl.CommandText = MainsView;
        ddl.ExecuteNonQuery();
    }

    /// <summary>
    /// A reading's mains: input above zero is mains, a load with zero input is the battery. A cloud history point (no mode)
    /// with zero input and zero load is unknown (NULL): a full station with nothing plugged in draws nothing from the grid.
    /// Live readings keep in_ac > 0, as the decision reads them. SQLite keeps this text as the view's sql, compared on open.
    /// </summary>
    private const string MainsView = """
        CREATE VIEW reading_m AS SELECT at, status, soc, in_ac, in_dc, out_ac, out_dc, volt, hz, mode,
          CASE WHEN in_ac > 0 THEN 1.0
               WHEN mode IS NULL AND in_ac = 0 AND COALESCE(out_ac,0) + COALESCE(out_dc,0) <= 0 THEN NULL
               ELSE 0.0 END AS mains
        FROM reading
        """;

    /// <summary>
    /// Adds the grid input columns to a reading table made before them, in one transaction, so a file has both or neither;
    /// nullable, so the rows already there keep NULL. Raw rows only: they are not folded into agg5.
    /// </summary>
    private static void AddGridColumns(SqliteCommand ddl)
    {
        ddl.CommandText = "SELECT COUNT(*) FROM pragma_table_info('reading') WHERE name = 'grid_volt'";
        if ((long)ddl.ExecuteScalar()! > 0) return;
        ddl.CommandText = """
            BEGIN;
            ALTER TABLE reading ADD COLUMN grid_volt REAL;
            ALTER TABLE reading ADD COLUMN grid_hz REAL;
            COMMIT;
            """;
        ddl.ExecuteNonQuery();
    }

    /// <summary>The V2 station extras' columns (<see cref="StationExtras"/>), as <see cref="AddGridColumns"/>: all or none, old rows NULL.</summary>
    private static void AddStationColumns(SqliteCommand ddl)
    {
        ddl.CommandText = "SELECT COUNT(*) FROM pragma_table_info('reading') WHERE name = 'pack_volt'";
        if ((long)ddl.ExecuteScalar()! > 0) return;
        ddl.CommandText = """
            BEGIN;
            ALTER TABLE reading ADD COLUMN pack_volt REAL;
            ALTER TABLE reading ADD COLUMN pack_amp REAL;
            ALTER TABLE reading ADD COLUMN station_min_full REAL;
            ALTER TABLE reading ADD COLUMN station_min_empty REAL;
            ALTER TABLE reading ADD COLUMN temp_ambient REAL;
            ALTER TABLE reading ADD COLUMN temp_inverter REAL;
            ALTER TABLE reading ADD COLUMN temp_pv REAL;
            COMMIT;
            """;
        ddl.ExecuteNonQuery();
    }
    public void Dispose()
    {
        lock (_gate)
        {
            _insertReading?.Dispose();
            _setMeta?.Dispose();
            _db.Dispose();
        }
    }

    private static object Db(double? v) => v is { } x ? x : DBNull.Value;
    private static object Db(string? v) => v is null ? DBNull.Value : v;
    private static double? D(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetDouble(i);

    /// <summary>The file's page size, the connection's WAL size limit, synchronous level and journal mode, for tests.</summary>
    internal (long PageSize, long WalLimit, long Synchronous, string Journal) Layout()
    {
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "PRAGMA page_size; PRAGMA journal_size_limit; PRAGMA synchronous; PRAGMA journal_mode";
            using var r = cmd.ExecuteReader();
            r.Read();
            long pageSize = r.GetInt64(0);
            r.NextResult();
            r.Read();
            long walLimit = r.GetInt64(0);
            r.NextResult();
            r.Read();
            long sync = r.GetInt64(0);
            r.NextResult();
            r.Read();
            return (pageSize, walLimit, sync, r.GetString(0));
        }
    }

    public void AddReading(DateTimeOffset at, Reading? r, ReadingStatus status, string reason)
    {
        lock (_gate)
        {
            // Kept for the connection's life: SQLite prepares the statement once, not every poll.
            if (_insertReading is null)
            {
                _insertReading = _db.CreateCommand();
                _insertReading.CommandText = "INSERT INTO reading(at,status,soc,in_ac,in_dc,out_ac,out_dc,volt,hz,mode,reason,grid_volt,grid_hz,"
                    + "pack_volt,pack_amp,station_min_full,station_min_empty,temp_ambient,temp_inverter,temp_pv) "
                    + "VALUES($at,$st,$soc,$ia,$id,$oa,$od,$v,$hz,$m,$why,$gv,$ghz,$pv,$pa,$tf,$te,$ta,$ti,$tp)";
                foreach (var n in (string[])["$at", "$st", "$soc", "$ia", "$id", "$oa", "$od", "$v", "$hz", "$m", "$why", "$gv", "$ghz", "$pv", "$pa", "$tf", "$te", "$ta", "$ti", "$tp"])
                    _insertReading.Parameters.Add(new SqliteParameter { ParameterName = n });
            }
            var p = _insertReading.Parameters;
            p[0].Value = at.ToUnixTimeSeconds();
            p[1].Value = (int)status;
            p[2].Value = Db(r?.Soc);
            p[3].Value = Db(r?.InAc);
            p[4].Value = Db(r?.InDc);
            p[5].Value = Db(r?.OutAc);
            p[6].Value = Db(r?.OutDc);
            p[7].Value = Db(r?.Volt);
            p[8].Value = Db(r?.Hz);
            p[9].Value = Db(r?.Mode);
            p[10].Value = reason.Length == 0 ? DBNull.Value : reason;
            p[11].Value = Db(r?.GridVolt);
            p[12].Value = Db(r?.GridHz);
            var x = r?.Extras;
            p[13].Value = Db(x?.PackVolt);
            p[14].Value = Db(x?.PackAmp);
            p[15].Value = Db(x?.StationMinutesToFull);
            p[16].Value = Db(x?.StationMinutesToEmpty);
            p[17].Value = Db(x?.TempAmbient);
            p[18].Value = Db(x?.TempInverter);
            p[19].Value = Db(x?.TempPvDcDc);
            _insertReading.ExecuteNonQuery();
        }
    }

    public void AddEvent(DateTimeOffset at, string kind, string detail)
    {
        lock (_gate)
        {
            if (_dryRun && !Observed(kind)) _dryEvents.Add(new EventRow(at.ToUnixTimeSeconds(), kind, detail));
            else InsertEvent(at, kind, detail);
        }
        EventAdded?.Invoke(kind, detail);
    }

    private static bool Observed(string kind) => ObservedKinds.Contains(kind) || kind.StartsWith(DtekEventPrefix, StringComparison.Ordinal);

    private void InsertEvent(DateTimeOffset at, string kind, string detail)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "INSERT INTO event(at,kind,detail) VALUES($at,$k,$d)";
        cmd.Parameters.AddWithValue("$at", at.ToUnixTimeSeconds());
        cmd.Parameters.AddWithValue("$k", kind);
        cmd.Parameters.AddWithValue("$d", detail);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Called with each event's kind and detail once it is stored (the tray's notifications); it must not block or throw.</summary>
    public Action<string, string>? EventAdded { get; set; }

    public string? GetMeta(string key)
    {
        lock (_gate)
        {
            if (_dryMeta.TryGetValue(key, out var dry)) return dry;
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT value FROM meta WHERE key=$k";
            cmd.Parameters.AddWithValue("$k", key);
            return cmd.ExecuteScalar() as string;
        }
    }

    public void SetMeta(string key, string value)
    {
        lock (_gate)
        {
            if (_dryRun && DoneKeys.Contains(key))
            {
                _dryMeta[key] = value;
                return;
            }
            if (_setMeta is null)
            {
                _setMeta = _db.CreateCommand();
                _setMeta.CommandText = "INSERT INTO meta(key,value) VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=excluded.value";
                _setMeta.Parameters.Add(new SqliteParameter { ParameterName = "$k" });
                _setMeta.Parameters.Add(new SqliteParameter { ParameterName = "$v" });
            }
            _setMeta.Parameters[0].Value = key;
            _setMeta.Parameters[1].Value = value;
            _setMeta.ExecuteNonQuery();
        }
    }

    public StationState LoadState()
    {
        string? json = GetMeta(StateKey);
        if (json is null) return new StationState();
        try { return StationState.Normalize(JsonSerializer.Deserialize(json, StationJson.Default.StationState)); }
        catch (JsonException) { return new StationState(); }   // a damaged state starts fresh
    }

    public void SaveState(StationState s) => SetMeta(StateKey, JsonSerializer.Serialize(s, StationJson.Default.StationState));

    /// <summary>Raw rows older than the retention folded into 5-minute aggregates, then deleted. Returns the raw rows folded.</summary>
    public int Compact(DateTimeOffset now, int retentionDays)
    {
        long cutoff = (now.AddDays(-retentionDays).ToUnixTimeSeconds() / 300) * 300;
        lock (_gate)
        {
            using var tx = _db.BeginTransaction();
            using (var cmd = _db.CreateCommand())
            {
                cmd.Transaction = tx;
                // A bucket already folded (a late row) is merged by weight, never overwritten.
                // yagni: mains is weighted by every reading of a bucket, known or not; only a late row into a folded bucket
                // that mixes unknown cloud points and live readings skews it. Store a known count if that ever matters.
                cmd.CommandText = """
                    INSERT INTO agg5(at,n,soc,soc_min,soc_max,in_ac,in_dc,out_ac,out_dc,volt,hz,mains,missed,rejected)
                    SELECT (at/300)*300 AS b,
                      SUM(status=0),
                      AVG(CASE WHEN status=0 THEN soc END), MIN(CASE WHEN status=0 THEN soc END), MAX(CASE WHEN status=0 THEN soc END),
                      AVG(CASE WHEN status=0 THEN in_ac END), AVG(CASE WHEN status=0 THEN in_dc END),
                      AVG(CASE WHEN status=0 THEN out_ac END), AVG(CASE WHEN status=0 THEN out_dc END),
                      AVG(CASE WHEN status=0 THEN volt END), AVG(CASE WHEN status=0 THEN hz END),
                      AVG(CASE WHEN status=0 THEN mains END),
                      SUM(status=1), SUM(status=2)
                    FROM reading_m WHERE at < $cut GROUP BY b
                    ON CONFLICT(at) DO UPDATE SET
                      soc = CASE WHEN n + excluded.n = 0 THEN NULL ELSE (COALESCE(soc,0)*n + COALESCE(excluded.soc,0)*excluded.n) / (n + excluded.n) END,
                      soc_min = MIN(COALESCE(soc_min, excluded.soc_min), COALESCE(excluded.soc_min, soc_min)),
                      soc_max = MAX(COALESCE(soc_max, excluded.soc_max), COALESCE(excluded.soc_max, soc_max)),
                      in_ac = CASE WHEN n + excluded.n = 0 THEN NULL ELSE (COALESCE(in_ac,0)*n + COALESCE(excluded.in_ac,0)*excluded.n) / (n + excluded.n) END,
                      in_dc = CASE WHEN n + excluded.n = 0 THEN NULL ELSE (COALESCE(in_dc,0)*n + COALESCE(excluded.in_dc,0)*excluded.n) / (n + excluded.n) END,
                      out_ac = CASE WHEN n + excluded.n = 0 THEN NULL ELSE (COALESCE(out_ac,0)*n + COALESCE(excluded.out_ac,0)*excluded.n) / (n + excluded.n) END,
                      out_dc = CASE WHEN n + excluded.n = 0 THEN NULL ELSE (COALESCE(out_dc,0)*n + COALESCE(excluded.out_dc,0)*excluded.n) / (n + excluded.n) END,
                      volt = CASE WHEN n + excluded.n = 0 THEN NULL ELSE (COALESCE(volt,0)*n + COALESCE(excluded.volt,0)*excluded.n) / (n + excluded.n) END,
                      hz = CASE WHEN n + excluded.n = 0 THEN NULL ELSE (COALESCE(hz,0)*n + COALESCE(excluded.hz,0)*excluded.n) / (n + excluded.n) END,
                      mains = CASE WHEN mains IS NULL THEN excluded.mains WHEN excluded.mains IS NULL THEN mains ELSE (mains*n + excluded.mains*excluded.n) / (n + excluded.n) END,
                      n = n + excluded.n, missed = missed + excluded.missed, rejected = rejected + excluded.rejected
                    """;
                cmd.Parameters.AddWithValue("$cut", cutoff);
                cmd.ExecuteNonQuery();
            }
            int deleted;
            using (var cmd = _db.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM reading WHERE at < $cut";
                cmd.Parameters.AddWithValue("$cut", cutoff);
                deleted = cmd.ExecuteNonQuery();
            }
            tx.Commit();
            return deleted;
        }
    }

    /// <summary>
    /// Accepted readings in [from, to): raw rows and 5-minute aggregates, averaged per <paramref name="step"/> seconds
    /// (step 1 = each row as stored). Weighted by the readings each row stands for.
    /// </summary>
    public List<HistoryRow> History(long from, long to, long step, int limit = 20000)
    {
        step = Math.Max(1, step);
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = """
                SELECT (at/$s)*$s AS b,
                  SUM(n*soc)/SUM(CASE WHEN soc IS NULL THEN 0 ELSE n END),
                  SUM(n*in_ac)/SUM(CASE WHEN in_ac IS NULL THEN 0 ELSE n END),
                  SUM(n*in_dc)/SUM(CASE WHEN in_dc IS NULL THEN 0 ELSE n END),
                  SUM(n*out_ac)/SUM(CASE WHEN out_ac IS NULL THEN 0 ELSE n END),
                  SUM(n*out_dc)/SUM(CASE WHEN out_dc IS NULL THEN 0 ELSE n END),
                  SUM(n*volt)/SUM(CASE WHEN volt IS NULL THEN 0 ELSE n END),
                  SUM(n*hz)/SUM(CASE WHEN hz IS NULL THEN 0 ELSE n END),
                  SUM(n*mains)/SUM(CASE WHEN mains IS NULL THEN 0 ELSE n END),
                  MAX(mode)
                FROM (
                  SELECT at, 1 AS n, soc, in_ac, in_dc, out_ac, out_dc, volt, hz, mains, mode
                    FROM reading_m WHERE status=0 AND at >= $f AND at < $t
                  UNION ALL
                  SELECT at, n, soc, in_ac, in_dc, out_ac, out_dc, volt, hz, mains, NULL
                    FROM agg5 WHERE n > 0 AND at >= $f AND at < $t)
                GROUP BY b ORDER BY b DESC LIMIT $lim
                """;
            cmd.Parameters.AddWithValue("$s", step);
            cmd.Parameters.AddWithValue("$f", from);
            cmd.Parameters.AddWithValue("$t", to);
            cmd.Parameters.AddWithValue("$lim", limit);
            var rows = new List<HistoryRow>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
                rows.Add(new HistoryRow(r.GetInt64(0), D(r, 1), D(r, 2), D(r, 3), D(r, 4), D(r, 5), D(r, 6), D(r, 7), D(r, 8), r.IsDBNull(9) ? null : r.GetString(9)));
            rows.Reverse();
            return rows;
        }
    }

    /// <summary>Missed and rejected readings and the service's events in [from, to), oldest first.</summary>
    public List<EventRow> Events(long from, long to, int limit = 2000)
    {
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = """
                SELECT at, kind, detail FROM (
                  SELECT at, CASE status WHEN 1 THEN 'missed' ELSE 'rejected' END AS kind, COALESCE(reason, 'no answer') AS detail
                    FROM reading WHERE status <> 0 AND at >= $f AND at < $t
                  UNION ALL
                  SELECT at, kind, detail FROM event WHERE at >= $f AND at < $t)
                ORDER BY at DESC LIMIT $lim
                """;
            cmd.Parameters.AddWithValue("$f", from);
            cmd.Parameters.AddWithValue("$t", to);
            cmd.Parameters.AddWithValue("$lim", limit);
            var rows = new List<EventRow>();
            using var r = cmd.ExecuteReader();
            while (r.Read()) rows.Add(new EventRow(r.GetInt64(0), r.GetString(1), r.GetString(2)));
            rows.Reverse();
            return _dryEvents.Count == 0 ? rows : [.. rows.Concat(_dryEvents.Where(e => e.At >= from && e.At < to)).OrderBy(e => e.At).TakeLast(limit)];
        }
    }

    /// <summary>
    /// The newest <paramref name="limit"/> accepted rows in [from, to), raw and 5-minute aggregates, oldest first, one per
    /// second (two in the same second, a poll and a reading right after it, are averaged as <see cref="History"/> at step
    /// 1 averages them): what a battery-model refit reads. The averaging runs here, not in SQL, and there is no mode
    /// text, so it costs a fraction of <see cref="History"/>. Volt, hz and mode are not read.
    /// </summary>
    public List<HistoryRow> Readings(long from, long to, int limit)
    {
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = """
                SELECT at, soc, in_ac, in_dc, out_ac, out_dc, mains, n FROM (
                  SELECT at, soc, in_ac, in_dc, out_ac, out_dc, mains, 1 AS n FROM reading_m WHERE status=0 AND at >= $f AND at < $t
                  UNION ALL
                  SELECT at, soc, in_ac, in_dc, out_ac, out_dc, mains, n FROM agg5 WHERE n > 0 AND at >= $f AND at < $t)
                ORDER BY at DESC, n LIMIT $lim
                """;
            cmd.Parameters.AddWithValue("$f", from);
            cmd.Parameters.AddWithValue("$t", to);
            cmd.Parameters.AddWithValue("$lim", limit + ExtraSameSecondRows);
            var rows = new List<HistoryRow>(Math.Min(limit, 4096));
            using var r = cmd.ExecuteReader();
            // One second's rows: the sums and counts of each value (weighted by the readings a row stands for), as History.
            var sum = new double[5];
            var cnt = new double[5];
            double mains = 0, known = 0, n = 0;
            long at = long.MinValue;
            void Flush()
            {
                if (n > 0 && rows.Count < limit)
                {
                    double? Avg(int k) => cnt[k] > 0 ? sum[k] / cnt[k] : null;
                    rows.Add(new HistoryRow(at, Avg(0), Avg(1), Avg(2), Avg(3), Avg(4), null, null, known > 0 ? mains / known : null, null));
                }
                Array.Clear(sum);
                Array.Clear(cnt);
                (mains, known, n) = (0, 0, 0);
            }
            while (r.Read())
            {
                long t = r.GetInt64(0);
                if (t != at) { Flush(); at = t; }
                double w = r.GetInt64(7);
                for (int k = 0; k < 5; k++)
                    if (!r.IsDBNull(k + 1)) { sum[k] += w * r.GetDouble(k + 1); cnt[k] += w; }
                if (D(r, 6) is { } m) { mains += w * m; known += w; }
                n += w;
            }
            Flush();
            rows.Reverse();
            return rows;
        }
    }

    /// <summary>Rows <see cref="Readings"/> reads past its limit so that seconds holding two rows still fill it (one per hibernate).</summary>
    internal const int ExtraSameSecondRows = 1000;

    /// <summary>The times of the stored events of one kind in [from, to), oldest first (no limit: a kind is rare); a dry run's own are never among them, what is learned of these is kept.</summary>
    public List<long> EventTimes(string kind, long from, long to)
    {
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT at FROM event WHERE kind=$k AND at >= $f AND at < $t ORDER BY at";
            cmd.Parameters.AddWithValue("$k", kind);
            cmd.Parameters.AddWithValue("$f", from);
            cmd.Parameters.AddWithValue("$t", to);
            var times = new List<long>();
            using var r = cmd.ExecuteReader();
            while (r.Read()) times.Add(r.GetInt64(0));
            return times;
        }
    }

    /// <summary>The reason of an accepted row back-filled from the cloud's history (design.md §4a): never a live reading.</summary>
    public const string CloudHistoryReason = "cloud history";

    /// <summary>The oldest row's time, raw or aggregate; null on an empty database.</summary>
    public long? FirstAt()
    {
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT MIN(m) FROM (SELECT MIN(at) AS m FROM reading UNION ALL SELECT MIN(at) FROM agg5)";
            return cmd.ExecuteScalar() is long at ? at : null;
        }
    }

    /// <summary>
    /// The spans in [from, to) of at least <paramref name="minMinutes"/> whole minutes with no accepted reading: an
    /// accepted raw row covers its minute, a 5-minute aggregate holding one its five. Oldest first, Unix seconds.
    /// </summary>
    public List<(long From, long To)> Gaps(long from, long to, int minMinutes)
    {
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = """
                SELECT at/60, 1 FROM reading WHERE status=0 AND at >= $f AND at < $t
                UNION ALL
                SELECT at/60, 5 FROM agg5 WHERE n > 0 AND at > $f - 300 AND at < $t
                ORDER BY 1
                """;
            cmd.Parameters.AddWithValue("$f", from);
            cmd.Parameters.AddWithValue("$t", to);
            var gaps = new List<(long, long)>();
            long cursor = (from + 59) / 60, end = to / 60;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                long minute = r.GetInt64(0);
                if (minute - cursor >= minMinutes) gaps.Add((cursor * 60, minute * 60));
                cursor = Math.Max(cursor, minute + r.GetInt64(1));
            }
            if (end - cursor >= minMinutes) gaps.Add((cursor * 60, end * 60));
            return gaps;
        }
    }

    /// <summary>
    /// Adds the cloud's points as accepted rows marked <see cref="CloudHistoryReason"/>, each only where no accepted row
    /// (live, aggregated or added before) lies in its 5 minutes. Inserts only: no row is ever changed. Returns the rows added.
    /// </summary>
    public int AddCloudHistory(IEnumerable<HistoryPoint> points)
    {
        lock (_gate)
        {
            using var tx = _db.BeginTransaction();
            using var cmd = _db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO reading(at,status,soc,in_ac,in_dc,out_ac,out_dc,reason)
                SELECT $at,0,$soc,$ia,$id,$oa,$od,$why
                WHERE NOT EXISTS (SELECT 1 FROM reading WHERE status=0 AND at >= $at AND at < $at + 300)
                  AND NOT EXISTS (SELECT 1 FROM agg5 WHERE n > 0 AND at > $at - 300 AND at < $at + 300)
                """;
            foreach (var n in (string[])["$at", "$soc", "$ia", "$id", "$oa", "$od", "$why"])
                cmd.Parameters.Add(new SqliteParameter { ParameterName = n });
            cmd.Parameters[6].Value = CloudHistoryReason;
            int added = 0;
            foreach (var p in points)
            {
                cmd.Parameters[0].Value = p.At.ToUnixTimeSeconds();
                cmd.Parameters[1].Value = p.Soc;
                cmd.Parameters[2].Value = Db(p.InAc);
                cmd.Parameters[3].Value = Db(p.InDc);
                cmd.Parameters[4].Value = Db(p.OutAc);
                cmd.Parameters[5].Value = Db(p.OutDc);
                added += cmd.ExecuteNonQuery();
            }
            tx.Commit();
            return added;
        }
    }

    /// <summary>The connection's page cache setting (negative = KiB), for tests.</summary>
    internal long CacheSize()
    {
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "PRAGMA cache_size";
            return (long)cmd.ExecuteScalar()!;
        }
    }

    /// <summary>Row counts (raw readings, aggregates), for health and tests.</summary>
    public (int Raw, int Agg) Counts()
    {
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT (SELECT COUNT(*) FROM reading), (SELECT COUNT(*) FROM agg5)";
            using var r = cmd.ExecuteReader();
            r.Read();
            return (r.GetInt32(0), r.GetInt32(1));
        }
    }
}
