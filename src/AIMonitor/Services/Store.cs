using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace AIMonitor.Services;

/// <summary>Where things live. All per-user locations come from the profile (settings.json); the benchmark text ships
/// with the program (assets\prompts next to the .exe).</summary>
public static class Paths
{
    public static string Data => Profile.DataFolder;
    public static string Prompts => Path.Combine(AppContext.BaseDirectory, "assets", "prompts");
    public static string Receipts => Path.Combine(Data, "receipts");
    public static string Exports => Profile.ExportFolder;
    public static string Db => Path.Combine(Data, "aimonitor.db");
}

public sealed record DayTotals(int Requests, long TokensIn, long TokensOut, double PeakTokS);

/// <summary>Local history (SQLite in the data folder): requests seen, benchmark runs, cached model-file hashes.</summary>
public sealed partial class Store : IDisposable
{
    readonly SqliteConnection _db;
    readonly object _l = new();   // the window and the benchmark (background thread) share one connection
    readonly HashSet<long> _myRuns = new();   // runs this app started (guarded by _l)

    public Store()
    {
        Directory.CreateDirectory(Paths.Data);
        _db = new SqliteConnection($"Data Source={Paths.Db}");
        _db.Open();
        Exec("""
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS requests(
              id TEXT, time REAL, day TEXT, prompt_tokens INT, reused INT, output_tokens INT, first_token_s REAL,
              prompt_ms REAL, decode_ms REAL, decode_tok_s REAL, drafts_offered INT, drafts_accepted INT, benchmark INT DEFAULT 0,
              PRIMARY KEY(id, time));
            CREATE TABLE IF NOT EXISTS bench_runs(
              id INTEGER PRIMARY KEY AUTOINCREMENT, started TEXT, finished TEXT, status TEXT, label TEXT, receipt_json TEXT);
            CREATE TABLE IF NOT EXISTS bench_results(
              run_id INT, size TEXT, kind TEXT, n INT,
              write_avg REAL, write_min REAL, write_max REAL, write_sd REAL,
              read_avg REAL, read_min REAL, read_max REAL, read_sd REAL,
              ttft_avg REAL, ttft_min REAL, ttft_max REAL, ttft_sd REAL,
              client_ttft_avg REAL, prompt_tokens INT);
            CREATE TABLE IF NOT EXISTS file_hashes(path TEXT PRIMARY KEY, size INT, mtime TEXT, sha256 TEXT);
            """);
        InitChat(); InitChatExtras();
    }

    void Exec(string sql, params (string, object?)[] p)
    {
        lock (_l)
        {
            using var c = _db.CreateCommand();
        c.CommandText = sql;
        foreach (var (k, v) in p) c.Parameters.AddWithValue(k, v ?? DBNull.Value);
        c.ExecuteNonQuery();
        }
    }

    /// <summary>Record a request. Benchmark requests are marked (replacing a plain copy the poller may have saved)
    /// so they don't count in "today's" totals.</summary>
    public void AddRequest(Engines.RequestStats r, bool benchmark)
    {
        // requests from engines without their own ids get one from their start time
        var id = r.Id.Length > 0 ? r.Id : "app-" + ((long)(r.Time * 1000)).ToString();
        double? promptMs = r.PromptTokS is > 0 && r.PromptTokens is int pt ? (pt - (r.CachedTokens ?? 0)) / r.PromptTokS * 1000 : null;
        double? decodeMs = r.DecodeTokS is > 0 && r.OutputTokens is int ot ? ot / r.DecodeTokS * 1000 : null;
        Exec($"""
            INSERT OR {(benchmark ? "REPLACE" : "IGNORE")} INTO requests(id,time,day,prompt_tokens,reused,output_tokens,first_token_s,prompt_ms,decode_ms,decode_tok_s,drafts_offered,drafts_accepted,benchmark)
            VALUES($id,$t,$day,$p,$r,$o,$f,$pm,$dm,$ds,$do,$da,$b)
            """, ("$id", id), ("$t", r.Time), ("$day", r.LocalTime.ToString("yyyy-MM-dd")), ("$p", r.PromptTokens ?? 0), ("$r", r.CachedTokens ?? 0),
            ("$o", r.OutputTokens ?? 0), ("$f", r.TtftS), ("$pm", promptMs ?? 0), ("$dm", decodeMs ?? 0), ("$ds", r.DecodeTokS),
            ("$do", r.DraftsOffered ?? 0), ("$da", r.DraftsAccepted ?? 0), ("$b", benchmark ? 1 : 0));
    }

    public DayTotals Today()
    {
        lock (_l)
        {
        using var c = _db.CreateCommand();
        c.CommandText = "SELECT COUNT(*), COALESCE(SUM(prompt_tokens),0), COALESCE(SUM(output_tokens),0), COALESCE(MAX(CASE WHEN output_tokens>=32 THEN decode_tok_s END),0) FROM requests WHERE day=$d AND benchmark=0";
        c.Parameters.AddWithValue("$d", DateTime.Now.ToString("yyyy-MM-dd"));
        using var r = c.ExecuteReader(); r.Read();
        return new DayTotals(r.GetInt32(0), r.GetInt64(1), r.GetInt64(2), r.GetDouble(3));
        }
    }

    public long StartRun(string receiptJson)
    {
        lock (_l)
        {
        using var c = _db.CreateCommand();
        c.CommandText = "INSERT INTO bench_runs(started,status,receipt_json) VALUES($s,'running',$j); SELECT last_insert_rowid();";
        c.Parameters.AddWithValue("$s", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        c.Parameters.AddWithValue("$j", receiptJson);
        var id = (long)c.ExecuteScalar()!;
        _myRuns.Add(id);
        return id;
        }
    }

    public void FinishRun(long id, string status, string receiptJson) =>
        Exec("UPDATE bench_runs SET finished=$f,status=$s,receipt_json=$j WHERE id=$id",
            ("$f", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")), ("$s", status), ("$j", receiptJson), ("$id", id));

    public void AddResult(long runId, BenchStat s) =>
        Exec("""
            INSERT INTO bench_results VALUES($run,$size,$kind,$n,$wa,$wmin,$wmax,$wsd,$ra,$rmin,$rmax,$rsd,$ta,$tmin,$tmax,$tsd,$cta,$pt)
            """, ("$run", runId), ("$size", s.Size), ("$kind", s.Kind), ("$n", s.N),
            ("$wa", s.Write.Avg), ("$wmin", s.Write.Min), ("$wmax", s.Write.Max), ("$wsd", s.Write.Sd),
            ("$ra", s.Read?.Avg), ("$rmin", s.Read?.Min), ("$rmax", s.Read?.Max), ("$rsd", s.Read?.Sd),
            ("$ta", s.Ttft.Avg), ("$tmin", s.Ttft.Min), ("$tmax", s.Ttft.Max), ("$tsd", s.Ttft.Sd),
            ("$cta", s.ClientTtftAvg), ("$pt", s.PromptTokens));

    public sealed record RunRow(long Id, string Started, string Status, string ReceiptJson);

    public List<RunRow> Runs(int limit = 50)
    {
        lock (_l)
        {
        var list = new List<RunRow>();
        using var c = _db.CreateCommand();
        c.CommandText = "SELECT id, started, status, receipt_json FROM bench_runs ORDER BY id DESC LIMIT $n";
        c.Parameters.AddWithValue("$n", limit);
        using var r = c.ExecuteReader();
        while (r.Read())
        {   // a run left "running" by an app that was closed mid-run shows as interrupted (read-only: the row itself isn't changed)
            var id = r.GetInt64(0); var status = r.GetString(2);
            if (status == "running" && !_myRuns.Contains(id)) status = "interrupted";
            list.Add(new RunRow(id, r.GetString(1), status, r.IsDBNull(3) ? "" : r.GetString(3)));
        }
        return list;
        }
    }

    public List<BenchStat> Results(long runId)
    {
        lock (_l)
        {
        var list = new List<BenchStat>();
        using var c = _db.CreateCommand();
        c.CommandText = "SELECT * FROM bench_results WHERE run_id=$r";
        c.Parameters.AddWithValue("$r", runId);
        using var r = c.ExecuteReader();
        double? D(int i) => r.IsDBNull(i) ? null : r.GetDouble(i);
        while (r.Read())
        {
            var read = D(8) is double ra ? new Spread(ra, D(9) ?? ra, D(10) ?? ra, D(11) ?? 0) : null;
            list.Add(new BenchStat(r.GetString(1), r.GetString(2), r.GetInt32(3),
                new Spread(r.GetDouble(4), r.GetDouble(5), r.GetDouble(6), r.GetDouble(7)), read,
                new Spread(r.GetDouble(12), r.GetDouble(13), r.GetDouble(14), r.GetDouble(15)), D(16) ?? 0, r.GetInt32(17)));
        }
        return list;
        }
    }

    /// <summary>SHA-256 of a model file, cached by path + size + modified time (hashing 37 GB takes a minute or two).</summary>
    public string HashFile(string path, Action<string>? progress, CancellationToken ct)
    {
        var fi = new FileInfo(path);
        var mtime = fi.LastWriteTimeUtc.ToString("o");
        lock (_l)
        using (var c = _db.CreateCommand())
        {
            c.CommandText = "SELECT sha256 FROM file_hashes WHERE path=$p AND size=$s AND mtime=$m";
            c.Parameters.AddWithValue("$p", path); c.Parameters.AddWithValue("$s", fi.Length); c.Parameters.AddWithValue("$m", mtime);
            if (c.ExecuteScalar() is string cached) return cached;
        }
        using var sha = SHA256.Create();
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20, FileOptions.SequentialScan);
        var buf = new byte[4 << 20]; long done = 0; int n; var last = DateTime.MinValue;
        while ((n = fs.Read(buf, 0, buf.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            sha.TransformBlock(buf, 0, n, null, 0); done += n;
            if ((DateTime.Now - last).TotalMilliseconds > 500) { progress?.Invoke($"Hashing {Path.GetFileName(path)}: {done * 100 / Math.Max(1, fi.Length)}%"); last = DateTime.Now; }
        }
        sha.TransformFinalBlock(buf, 0, 0);
        var hex = Convert.ToHexString(sha.Hash!).ToLowerInvariant();
        Exec("INSERT OR REPLACE INTO file_hashes VALUES($p,$s,$m,$h)", ("$p", (object?)path), ("$s", fi.Length), ("$m", mtime), ("$h", hex));
        return hex;
    }

    public void Dispose() => _db.Dispose();
}
