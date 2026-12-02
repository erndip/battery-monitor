using System.Globalization;
using Microsoft.Data.Sqlite;

namespace BatteryMonitor.Core;

/// <summary>
/// SQLite history. The samples table is keyed on the timestamp (rowid alias) so
/// range scans need no extra index, and all values are integers to keep rows small.
/// Connections are pooled; WAL lets the GUI read while the collector writes.
/// </summary>
public sealed class SampleStore
{
    private const int DeleteBatch = 10_000;
    private readonly string _connectionString;

    public string FilePath { get; }

    public SampleStore(string filePath)
    {
        FilePath = filePath;
        _connectionString = new SqliteConnectionStringBuilder { DataSource = filePath, Pooling = true }.ToString();
        Initialize();
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        Execute(connection, "PRAGMA synchronous=NORMAL;");
        return connection;
    }

    private void Initialize()
    {
        using var c = Open();
        // auto_vacuum only takes effect if set before the first table is created.
        Execute(c, "PRAGMA auto_vacuum=INCREMENTAL;");
        Execute(c, "PRAGMA journal_mode=WAL;");
        Execute(c, """
            CREATE TABLE IF NOT EXISTS samples(
                ts INTEGER PRIMARY KEY,
                remaining INTEGER NOT NULL,
                full INTEGER NOT NULL,
                rate INTEGER,
                voltage INTEGER,
                flags INTEGER NOT NULL,
                runtime INTEGER,
                temp INTEGER);
            CREATE TABLE IF NOT EXISTS battery_info(
                ts INTEGER PRIMARY KEY,
                design INTEGER NOT NULL,
                full INTEGER NOT NULL,
                cycles INTEGER,
                chemistry TEXT,
                manufacturer TEXT,
                device TEXT);
            """);
    }

    public void Insert(IReadOnlyCollection<Sample> samples)
    {
        if (samples.Count == 0) return;
        using var c = Open();
        using var tx = c.BeginTransaction();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT OR REPLACE INTO samples VALUES($ts,$rem,$full,$rate,$volt,$flags,$run,$temp)";
        var p = new[] { "$ts", "$rem", "$full", "$rate", "$volt", "$flags", "$run", "$temp" }
            .Select(n => cmd.Parameters.Add(n, SqliteType.Integer)).ToArray();
        foreach (var s in samples)
        {
            p[0].Value = s.TimestampMs;
            p[1].Value = s.RemainingMwh;
            p[2].Value = s.FullMwh;
            p[3].Value = (object?)s.RateMw ?? DBNull.Value;
            p[4].Value = (object?)s.VoltageMv ?? DBNull.Value;
            p[5].Value = (int)s.Flags;
            p[6].Value = (object?)s.RuntimeSec ?? DBNull.Value;
            p[7].Value = (object?)s.TempDeciC ?? DBNull.Value;
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public void InsertInfo(long timestampMs, BatteryInfo info)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT OR REPLACE INTO battery_info VALUES($ts,$d,$f,$c,$chem,$man,$dev)";
        cmd.Parameters.AddWithValue("$ts", timestampMs);
        cmd.Parameters.AddWithValue("$d", info.DesignMwh);
        cmd.Parameters.AddWithValue("$f", info.FullMwh);
        cmd.Parameters.AddWithValue("$c", (object?)info.CycleCount ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$chem", (object?)info.Chemistry ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$man", (object?)info.Manufacturer ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$dev", (object?)info.DeviceName ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    public BatteryInfo? LatestInfo()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT design, full, cycles, chemistry, manufacturer, device FROM battery_info ORDER BY ts DESC LIMIT 1";
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return new BatteryInfo(r.GetInt32(0), r.GetInt32(1), NullableInt(r, 2),
            r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5));
    }

    /// <summary>
    /// Returns samples in [fromMs, toMs]. If there are more than <paramref name="maxPoints"/>
    /// rows, the range is split into maxPoints/2 buckets and each bucket yields two
    /// points (the minimums at its first timestamp, the maximums at its last), which
    /// preserves peaks while bounding memory regardless of how much history exists.
    /// </summary>
    public List<Sample> Query(long fromMs, long toMs, int maxPoints)
    {
        using var c = Open();
        long count = Scalar(c, "SELECT COUNT(*) FROM samples WHERE ts BETWEEN $f AND $t", fromMs, toMs);
        var result = new List<Sample>((int)Math.Min(count, maxPoints) + 2);

        using var cmd = c.CreateCommand();
        cmd.Parameters.AddWithValue("$f", fromMs);
        cmd.Parameters.AddWithValue("$t", toMs);

        if (count <= maxPoints)
        {
            cmd.CommandText = "SELECT * FROM samples WHERE ts BETWEEN $f AND $t ORDER BY ts";
            using var r = cmd.ExecuteReader();
            while (r.Read())
                result.Add(new Sample(r.GetInt64(0), r.GetInt32(1), r.GetInt32(2), NullableInt(r, 3),
                    NullableInt(r, 4), (PowerFlags)r.GetInt32(5), NullableInt(r, 6), NullableInt(r, 7)));
            return result;
        }

        long bucketMs = Math.Max(1, (toMs - fromMs) / Math.Max(1, maxPoints / 2));
        cmd.Parameters.AddWithValue("$b", bucketMs);
        cmd.CommandText = """
            SELECT MIN(ts), MAX(ts),
                   MIN(remaining), MAX(remaining), MIN(full), MAX(full),
                   MIN(rate), MAX(rate), MIN(voltage), MAX(voltage),
                   MAX(flags & 1) | MAX(flags & 2) | MAX(flags & 4) | MAX(flags & 8),
                   MIN(runtime), MAX(runtime), MIN(temp), MAX(temp)
            FROM samples WHERE ts BETWEEN $f AND $t
            GROUP BY (ts - $f) / $b ORDER BY 1
            """;
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                long t0 = r.GetInt64(0), t1 = r.GetInt64(1);
                var flags = (PowerFlags)r.GetInt32(10);
                result.Add(new Sample(t0, r.GetInt32(2), r.GetInt32(4), NullableInt(r, 6), NullableInt(r, 8),
                    flags, NullableInt(r, 11), NullableInt(r, 13)));
                if (t1 != t0)
                    result.Add(new Sample(t1, r.GetInt32(3), r.GetInt32(5), NullableInt(r, 7), NullableInt(r, 9),
                        flags, NullableInt(r, 12), NullableInt(r, 14)));
            }
        }
        return result;
    }

    /// <summary>Deletes samples older than the cutoff in batches so the writer lock is held briefly.
    /// The most recent battery_info row is always kept.</summary>
    public long DeleteOlderThan(long cutoffMs)
    {
        using var c = Open();
        long total = 0;
        while (true)
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"DELETE FROM samples WHERE ts IN (SELECT ts FROM samples WHERE ts < $c ORDER BY ts LIMIT {DeleteBatch})";
            cmd.Parameters.AddWithValue("$c", cutoffMs);
            int n = cmd.ExecuteNonQuery();
            total += n;
            if (n < DeleteBatch) break;
        }

        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "DELETE FROM battery_info WHERE ts < $c AND ts <> (SELECT MAX(ts) FROM battery_info)";
            cmd.Parameters.AddWithValue("$c", cutoffMs);
            cmd.ExecuteNonQuery();
        }
        return total;
    }

    /// <summary>Returns freed pages to the OS and truncates the WAL so the file size reflects retention.</summary>
    public void Compact()
    {
        using var c = Open();
        Execute(c, "PRAGMA incremental_vacuum;");
        Execute(c, "PRAGMA wal_checkpoint(TRUNCATE);");
    }

    public long RowCount()
    {
        using var c = Open();
        return Scalar(c, "SELECT COUNT(*) FROM samples");
    }

    public long? OldestTimestamp()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT MIN(ts) FROM samples";
        return cmd.ExecuteScalar() is long v ? v : null;
    }

    /// <summary>Database plus write-ahead log, i.e. what is actually on disk.</summary>
    public long FileSizeBytes()
    {
        long size = 0;
        foreach (var path in new[] { FilePath, FilePath + "-wal", FilePath + "-shm" })
            if (File.Exists(path)) size += new FileInfo(path).Length;
        return size;
    }

    public void ExportCsv(string path, long fromMs, long toMs)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT * FROM samples WHERE ts BETWEEN $f AND $t ORDER BY ts";
        cmd.Parameters.AddWithValue("$f", fromMs);
        cmd.Parameters.AddWithValue("$t", toMs);
        using var r = cmd.ExecuteReader();
        using var w = new StreamWriter(path);
        var inv = CultureInfo.InvariantCulture;
        w.WriteLine("Timestamp,Charge(%),Remaining(Wh),FullCharge(Wh),Power(W),Voltage(V),PowerOnline,Charging,Discharging,Critical,Runtime(min),Temperature(C)");
        while (r.Read())
        {
            var flags = (PowerFlags)r.GetInt32(5);
            int remaining = r.GetInt32(1), full = r.GetInt32(2);
            w.WriteLine(string.Join(",",
                DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(0)).LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss", inv),
                full > 0 ? (remaining * 100.0 / full).ToString("F1", inv) : "",
                (remaining / 1000.0).ToString("F3", inv),
                (full / 1000.0).ToString("F3", inv),
                r.IsDBNull(3) ? "" : (r.GetInt32(3) / 1000.0).ToString("F3", inv),
                r.IsDBNull(4) ? "" : (r.GetInt32(4) / 1000.0).ToString("F3", inv),
                flags.HasFlag(PowerFlags.AcOnline), flags.HasFlag(PowerFlags.Charging),
                flags.HasFlag(PowerFlags.Discharging), flags.HasFlag(PowerFlags.Critical),
                r.IsDBNull(6) ? "" : (r.GetInt32(6) / 60.0).ToString("F1", inv),
                r.IsDBNull(7) ? "" : (r.GetInt32(7) / 10.0).ToString("F1", inv)));
        }
    }

    private static int? NullableInt(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetInt32(i);

    private static void Execute(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static long Scalar(SqliteConnection c, string sql, long from, long to)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$f", from);
        cmd.Parameters.AddWithValue("$t", to);
        return (long)cmd.ExecuteScalar()!;
    }

    private static long Scalar(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return (long)cmd.ExecuteScalar()!;
    }
}
