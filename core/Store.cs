using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Messiah.Core;

/// <summary>Messiah's memory: signals, process stories, what is normal here, and watcher snapshots.</summary>
internal sealed class Store : IDisposable
{
    private readonly SqliteConnection db;
    private readonly object gate = new();

    public Store(string path, bool readOnly = false)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
        }.ToString();
        db = new SqliteConnection(cs);
        db.Open();
        if (readOnly)
            return;
        Exec("PRAGMA journal_mode=WAL;");
        Exec("""
            CREATE TABLE IF NOT EXISTS signals(
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              ts TEXT NOT NULL, kind TEXT NOT NULL, severity INTEGER NOT NULL, learned INTEGER NOT NULL DEFAULT 0,
              pid INTEGER, process TEXT, image TEXT,
              title TEXT, what TEXT, why TEXT, todo TEXT, facts TEXT, key TEXT);
            CREATE INDEX IF NOT EXISTS signals_ts ON signals(ts);
            CREATE TABLE IF NOT EXISTS stories(
              id INTEGER PRIMARY KEY AUTOINCREMENT, ts TEXT NOT NULL, pid INTEGER, image TEXT, story TEXT);
            CREATE TABLE IF NOT EXISTS normal(
              key TEXT PRIMARY KEY, since TEXT NOT NULL, how TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS state(
              name TEXT PRIMARY KEY, value TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS seen(
              key TEXT PRIMARY KEY, since TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS measures(
              id INTEGER PRIMARY KEY AUTOINCREMENT, ts TEXT NOT NULL, kind TEXT NOT NULL, target TEXT NOT NULL,
              detail TEXT, active INTEGER NOT NULL DEFAULT 1, ended TEXT);
            CREATE TABLE IF NOT EXISTS programs(
              path TEXT PRIMARY KEY, size INTEGER NOT NULL, written TEXT NOT NULL, signer TEXT, checked TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS filechecks(
              sha TEXT PRIMARY KEY, checked TEXT NOT NULL, known INTEGER NOT NULL, bad INTEGER NOT NULL, odd INTEGER NOT NULL,
              engines INTEGER NOT NULL, name TEXT);
            CREATE TABLE IF NOT EXISTS visits(
              day TEXT NOT NULL, folder TEXT NOT NULL, image TEXT NOT NULL, files INTEGER NOT NULL, last TEXT NOT NULL,
              PRIMARY KEY(day, folder, image)) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS fileprints(
              path TEXT PRIMARY KEY, sha TEXT NOT NULL, size INTEGER NOT NULL, written TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS traffic(
              day TEXT NOT NULL, program TEXT NOT NULL, image TEXT NOT NULL, sent INTEGER NOT NULL, received INTEGER NOT NULL,
              homeSent INTEGER NOT NULL, homeReceived INTEGER NOT NULL, PRIMARY KEY(day, program)) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS talks(
              day TEXT NOT NULL, program TEXT NOT NULL, owner TEXT NOT NULL, country TEXT NOT NULL, tracker TEXT NOT NULL,
              sent INTEGER NOT NULL, received INTEGER NOT NULL, PRIMARY KEY(day, program, owner, country, tracker)) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS asks(
              day TEXT NOT NULL, program TEXT NOT NULL, what TEXT NOT NULL, image TEXT NOT NULL, times INTEGER NOT NULL,
              PRIMARY KEY(day, program, what)) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS sites(
              day TEXT NOT NULL, program TEXT NOT NULL, owner TEXT NOT NULL, country TEXT NOT NULL, site TEXT NOT NULL, n INTEGER NOT NULL,
              PRIMARY KEY(day, program, owner, country, site)) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS load(
              day TEXT NOT NULL, hour INTEGER NOT NULL, away INTEGER NOT NULL, program TEXT NOT NULL, image TEXT NOT NULL, ms INTEGER NOT NULL,
              PRIMARY KEY(day, hour, away, program)) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS aiwork(
              day TEXT NOT NULL, tool TEXT NOT NULL, kind TEXT NOT NULL, place TEXT NOT NULL, n INTEGER NOT NULL,
              PRIMARY KEY(day, tool, kind, place)) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS timeprograms(
              id INTEGER PRIMARY KEY, program TEXT NOT NULL UNIQUE, image TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS times(
              slot INTEGER NOT NULL, program INTEGER NOT NULL, sent INTEGER NOT NULL, received INTEGER NOT NULL, personal INTEGER NOT NULL,
              secrets INTEGER NOT NULL, changed INTEGER NOT NULL, deleted INTEGER NOT NULL, PRIMARY KEY(slot, program)) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS replays(
              signal INTEGER PRIMARY KEY, data TEXT NOT NULL);
            """);
        // Added after the first release: whether you have looked at the signal.
        try { Exec("ALTER TABLE signals ADD COLUMN acked INTEGER NOT NULL DEFAULT 0"); } catch { }
    }

    private void Exec(string sql, params (string, object?)[] args)
    {
        lock (gate)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = sql;
            foreach (var (n, v) in args)
                cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }
    }

    private T? Scalar<T>(string sql, params (string, object?)[] args)
    {
        lock (gate)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = sql;
            foreach (var (n, v) in args)
                cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
            var r = cmd.ExecuteScalar();
            return r is null or DBNull ? default : (T)Convert.ChangeType(r, typeof(T));
        }
    }

    public long AddSignal(Signal s, bool learned)
    {
        lock (gate)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = """
                INSERT INTO signals(ts,kind,severity,learned,pid,process,image,title,what,why,todo,facts,key)
                VALUES($ts,$kind,$sev,$learned,$pid,$process,$image,$title,$what,$why,$todo,$facts,$key);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$ts", s.Time.ToString("O"));
            cmd.Parameters.AddWithValue("$kind", s.Kind);
            cmd.Parameters.AddWithValue("$sev", (int)s.Severity);
            cmd.Parameters.AddWithValue("$learned", learned ? 1 : 0);
            cmd.Parameters.AddWithValue("$pid", s.Pid);
            cmd.Parameters.AddWithValue("$process", s.Process);
            cmd.Parameters.AddWithValue("$image", s.Image);
            cmd.Parameters.AddWithValue("$title", s.Title);
            cmd.Parameters.AddWithValue("$what", s.What);
            cmd.Parameters.AddWithValue("$why", s.Why);
            cmd.Parameters.AddWithValue("$todo", s.Todo);
            cmd.Parameters.AddWithValue("$facts", JsonSerializer.Serialize(s.Facts));
            cmd.Parameters.AddWithValue("$key", s.Key);
            var id = (long)cmd.ExecuteScalar()!;
            if (s.Replay != null)
                Exec("INSERT INTO replays(signal, data) VALUES($id, $d)", ("$id", id), ("$d", s.Replay.Write()));
            return id;
        }
    }

    public Replay? Replay(long signal) => Messiah.Core.Replay.Read(Scalar<string>("SELECT data FROM replays WHERE signal = $id", ("$id", signal)));

    public void AddTimes(long slot, IEnumerable<Times> rows)
    {
        lock (gate)
        {
            using var tx = db.BeginTransaction();
            foreach (var r in rows)
            {
                // The path is written once: a day has thousands of rows.
                Exec("INSERT INTO timeprograms(program, image) VALUES($p, $i) ON CONFLICT(program) DO UPDATE SET image=excluded.image WHERE image<>excluded.image", ("$p", r.Program), ("$i", r.Image));
                Exec("INSERT INTO times SELECT $t, id, $s, $r, $f, $k, $c, $d FROM timeprograms WHERE program = $p " +
                     "ON CONFLICT(slot, program) DO UPDATE SET sent=sent+excluded.sent, received=received+excluded.received, personal=personal+excluded.personal, " +
                     "secrets=secrets+excluded.secrets, changed=changed+excluded.changed, deleted=deleted+excluded.deleted",
                    ("$t", slot), ("$p", r.Program), ("$s", r.Sent), ("$r", r.Received), ("$f", r.Personal), ("$k", r.Secrets), ("$c", r.Changed), ("$d", r.Deleted));
            }
            tx.Commit();
        }
    }

    /// <summary>Oldest first; to is not included.</summary>
    public List<(long Slot, Times What)> TimesOf(long from, long to) =>
        Rows("SELECT t.*, p.program AS name, p.image FROM times t JOIN timeprograms p ON p.id = t.program WHERE t.slot >= $a AND t.slot < $b ORDER BY t.slot", ("$a", from), ("$b", to))
            .Select(r => ((long)r["slot"]!, new Times((string)r["name"]!, (string)r["image"]!, (long)r["sent"]!, (long)r["received"]!, (long)r["personal"]!,
                (long)r["secrets"]!, (long)r["changed"]!, (long)r["deleted"]!))).ToList();

    /// <summary>All programs together, by pieces of the day.</summary>
    public List<(long Slot, long Sent, long Received)> SumsOf(long from) =>
        Rows("SELECT slot, SUM(sent) AS s, SUM(received) AS r FROM times WHERE slot >= $a GROUP BY slot", ("$a", from)).Select(r => ((long)r["slot"]!, (long)r["s"]!, (long)r["r"]!)).ToList();

    public long? TimesFirst() => Scalar<long>("SELECT MIN(slot) FROM times") is > 0 and var slot ? slot : null;

    public void AddStory(int pid, string image, string story) =>
        Exec("INSERT INTO stories(ts,pid,image,story) VALUES($ts,$pid,$image,$story)",
            ("$ts", DateTime.Now.ToString("O")), ("$pid", pid), ("$image", image), ("$story", story));

    public bool IsNormal(string key) => Scalar<long>("SELECT COUNT(*) FROM normal WHERE key=$k", ("$k", key)) > 0;

    public void MarkNormal(string key, string how)
    {
        Exec("INSERT OR IGNORE INTO normal(key,since,how) VALUES($k,$t,$h)", ("$k", key), ("$t", DateTime.Now.ToString("O")), ("$h", how));
        leakMarks = null;
    }

    private volatile Dictionary<string, List<LeakKey.Mark>>? leakMarks;

    /// <summary>The folders of yours that are normal for this program to read and send from. Asked often, so it is remembered.</summary>
    public IReadOnlyList<LeakKey.Mark> LeakMarks(string program)
    {
        var all = leakMarks ??= Rows("SELECT key FROM normal WHERE key LIKE 'leak|%'").Select(r => LeakKey.Parse((string)r["key"]!))
            .Where(m => m != null).GroupBy(m => m!.Value.Program, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.SelectMany(m => m!.Value.Marks).ToList(), StringComparer.OrdinalIgnoreCase);
        return all.TryGetValue(program, out var marks) ? marks : Array.Empty<LeakKey.Mark>();
    }

    /// <summary>
    /// Before 2.0.11 "this is normal" for python.exe and the like meant every script. Those marks no longer count
    /// for anything, so they do not stay in the list. The same for a leak marked before 2.0.13, which meant every file
    /// of yours and not a folder. Returns how many went.
    /// </summary>
    public int DropBroadNormals()
    {
        var n = 0;
        foreach (var row in Rows("SELECT key FROM normal"))
            if (row["key"] is string old && old.StartsWith("leak|") && LeakKey.Parse(old) == null)
            {
                NormalRemove(old);
                n++;
            }
            else if (row["key"] is string key && key.Split('|') is { Length: > 1 } parts &&
                parts[0] is "sweep" or "secret" or "mass-change" or "bad-address" or "scan" or "leak" or "usb-copy" or "guard" or "bait" &&
                key.Split('|')[1].EndsWith(".exe") && ScriptId.Runs(Path.GetFileName(key.Split('|')[1])))
            {
                NormalRemove(key);
                n++;
            }
        return n;
    }

    /// <summary>"This is normal" for a stored signal. Returns its key, or null if there is no such signal.</summary>
    public string? MarkSignalNormal(long id)
    {
        var key = Scalar<string>("SELECT key FROM signals WHERE id=$id", ("$id", id));
        if (string.IsNullOrEmpty(key))
            return null;
        MarkNormal(key, "user");
        return key;
    }

    public bool HasSeen(string key) => Scalar<long>("SELECT COUNT(*) FROM seen WHERE key=$k", ("$k", key)) > 0;

    public DateTime? SeenSince(string key) => DateTime.TryParse(Scalar<string>("SELECT since FROM seen WHERE key=$k", ("$k", key)), out var t) ? t : null;

    /// <summary>True only the first time ever this key is seen on this computer.</summary>
    public bool FirstTime(string key)
    {
        lock (gate)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "INSERT OR IGNORE INTO seen(key, since) VALUES($k, $t)";
            cmd.Parameters.AddWithValue("$k", key);
            cmd.Parameters.AddWithValue("$t", DateTime.Now.ToString("O"));
            return cmd.ExecuteNonQuery() == 1;
        }
    }

    public (long Size, string Written, string? Signer)? GetProgram(string path)
    {
        lock (gate)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT size, written, signer FROM programs WHERE path=$p";
            cmd.Parameters.AddWithValue("$p", path.ToLowerInvariant());
            using var r = cmd.ExecuteReader();
            if (!r.Read())
                return null;
            return (r.GetInt64(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2));
        }
    }

    public void SetProgram(string path, long size, string written, string? signer) =>
        Exec("INSERT OR REPLACE INTO programs(path, size, written, signer, checked) VALUES($p, $s, $w, $g, $c)",
            ("$p", path.ToLowerInvariant()), ("$s", size), ("$w", written), ("$g", signer), ("$c", DateTime.Now.ToString("O")));

    public (string Sha, long Size, string Written)? GetFilePrint(string path) =>
        Rows("SELECT sha, size, written FROM fileprints WHERE path=$p", ("$p", path.ToLowerInvariant())).FirstOrDefault() is { } r
            ? ((string)r["sha"]!, (long)r["size"]!, (string)r["written"]!) : null;

    public void SetFilePrint(string path, string sha, long size, string written) =>
        Exec("INSERT OR REPLACE INTO fileprints(path, sha, size, written) VALUES($p, $h, $s, $w)",
            ("$p", path.ToLowerInvariant()), ("$h", sha), ("$s", size), ("$w", written));

    public Dictionary<string, object?>? GetFileCheck(string sha) =>
        Rows("SELECT sha, checked, known, bad, odd, engines, name FROM filechecks WHERE sha=$s", ("$s", sha)).FirstOrDefault();

    public void SetFileCheck(string sha, bool known, int bad, int odd, int engines, string? name) =>
        Exec("INSERT OR REPLACE INTO filechecks(sha, checked, known, bad, odd, engines, name) VALUES($s, $c, $k, $b, $o, $e, $n)",
            ("$s", sha), ("$c", DateTime.Now.ToString("O")), ("$k", known ? 1 : 0), ("$b", bad), ("$o", odd), ("$e", engines), ("$n", name));

    public string? GetState(string name) => Scalar<string>("SELECT value FROM state WHERE name=$n", ("$n", name));

    public void SetState(string name, string value) =>
        Exec("INSERT INTO state(name,value) VALUES($n,$v) ON CONFLICT(name) DO UPDATE SET value=excluded.value", ("$n", name), ("$v", Pick(value, "bg")));

    public IEnumerable<string> RecentSignals(int count)
    {
        lock (gate)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT id,ts,severity,learned,title,what,why,todo FROM signals ORDER BY id DESC LIMIT $n";
            cmd.Parameters.AddWithValue("$n", count);
            using var r = cmd.ExecuteReader();
            var rows = new List<string>();
            while (r.Read())
            {
                var sev = (Severity)r.GetInt32(2);
                var learned = r.GetInt32(3) == 1 ? T(" (научено)") : "";
                var ts = DateTime.Parse(r.GetString(1)).ToString("dd.MM HH:mm:ss");
                rows.Add($"#{r.GetInt64(0)} {ts} [{Signal.SeverityName(sev)}]{learned} {r.GetString(4)}\n" +
                         T($"     Какво: {r.GetString(5)}\n     Защо:  {r.GetString(6)}\n     Какво да направиш: {r.GetString(7)}"));
            }
            rows.Reverse();
            return rows;
        }
    }

    public IEnumerable<string> RecentStories(int count)
    {
        lock (gate)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT story FROM stories ORDER BY id DESC LIMIT $n";
            cmd.Parameters.AddWithValue("$n", count);
            using var r = cmd.ExecuteReader();
            var rows = new List<string>();
            while (r.Read())
                rows.Add(r.GetString(0));
            rows.Reverse();
            return rows;
        }
    }

    // --- Traffic -----------------------------------------------------------------------------------

    public void AddTraffic(DateTime day, IEnumerable<(string Program, string Image, long Sent, long Received, long HomeSent, long HomeReceived)> rows)
    {
        lock (gate)
        {
            using var tx = db.BeginTransaction();
            foreach (var r in rows)
                Exec("INSERT INTO traffic(day, program, image, sent, received, homeSent, homeReceived) VALUES($d, $p, $i, $s, $r, $hs, $hr) " +
                     "ON CONFLICT(day, program) DO UPDATE SET image=excluded.image, sent=sent+excluded.sent, received=received+excluded.received, " +
                     "homeSent=homeSent+excluded.homeSent, homeReceived=homeReceived+excluded.homeReceived",
                    ("$d", day.ToString("yyyy-MM-dd")), ("$p", r.Program), ("$i", r.Image), ("$s", r.Sent), ("$r", r.Received), ("$hs", r.HomeSent), ("$hr", r.HomeReceived));
            tx.Commit();
        }
    }

    public void AddTalks(DateTime day, IEnumerable<(string Program, string Owner, string Country, string Tracker, long Sent, long Received)> rows)
    {
        lock (gate)
        {
            using var tx = db.BeginTransaction();
            foreach (var r in rows)
                Exec("INSERT INTO talks(day, program, owner, country, tracker, sent, received) VALUES($d, $p, $o, $c, $t, $s, $r) " +
                     "ON CONFLICT(day, program, owner, country, tracker) DO UPDATE SET sent=sent+excluded.sent, received=received+excluded.received",
                    ("$d", day.ToString("yyyy-MM-dd")), ("$p", r.Program), ("$o", r.Owner), ("$c", r.Country), ("$t", r.Tracker), ("$s", r.Sent), ("$r", r.Received));
            tx.Commit();
        }
    }

    public void AddAsks(DateTime day, IEnumerable<(string Program, string Image, string What, long Times)> rows)
    {
        lock (gate)
        {
            using var tx = db.BeginTransaction();
            foreach (var r in rows)
                Exec("INSERT INTO asks(day, program, what, image, times) VALUES($d, $p, $w, $i, $n) " +
                     "ON CONFLICT(day, program, what) DO UPDATE SET times=times+excluded.times, image=excluded.image",
                    ("$d", day.ToString("yyyy-MM-dd")), ("$p", r.Program), ("$w", r.What), ("$i", r.Image), ("$n", r.Times));
            tx.Commit();
        }
    }

    public List<(string Program, string Image, string What, long Times, long Today)> Asks(DateTime from, DateTime today) =>
        Rows("SELECT program, what, MAX(image) AS image, SUM(times) AS times, SUM(CASE WHEN day >= $t THEN times ELSE 0 END) AS today FROM asks WHERE day >= $f GROUP BY 1, 2",
            ("$f", from.ToString("yyyy-MM-dd")), ("$t", today.ToString("yyyy-MM-dd")))
            .Select(r => ((string)r["program"]!, (string)r["image"]!, (string)r["what"]!, (long)r["times"]!, (long)r["today"]!)).ToList();

    /// <summary>What allowed programs read in guarded folders (see GuardVisits).</summary>
    public void AddVisits(DateTime day, IReadOnlyCollection<(string Folder, string Image, long Files, DateTime Last)> rows)
    {
        if (rows.Count == 0)
            return;
        lock (gate)
        {
            using var tx = db.BeginTransaction();
            foreach (var r in rows)
                Exec("INSERT INTO visits(day, folder, image, files, last) VALUES($d, $f, $i, $n, $l) " +
                     "ON CONFLICT(day, folder, image) DO UPDATE SET files=files+excluded.files, last=excluded.last",
                    ("$d", day.ToString("yyyy-MM-dd")), ("$f", r.Folder), ("$i", r.Image), ("$n", r.Files), ("$l", r.Last.ToString("O")));
            tx.Commit();
        }
    }

    public List<(string Folder, string Image, long Today, long Files, string Last)> Visits(DateTime from, DateTime today, DateTime? to = null) =>
        Rows("SELECT folder, image, SUM(CASE WHEN day = $t THEN files ELSE 0 END) AS today, SUM(files) AS files, MAX(last) AS last FROM visits " +
             "WHERE day >= $f AND day <= $to GROUP BY 1, 2 ORDER BY last DESC", ("$to", (to ?? today).ToString("yyyy-MM-dd")), ("$f", from.ToString("yyyy-MM-dd")), ("$t", today.ToString("yyyy-MM-dd")))
            .Select(r => ((string)r["folder"]!, (string)r["image"]!, (long)r["today"]!, (long)r["files"]!, (string)r["last"]!)).ToList();

    /// <summary>What AI tools did (see AiWork). "last" is a time, so the later one stays; the rest is added up.</summary>
    public void AddAi(DateTime day, IReadOnlyCollection<(string Tool, string Kind, string Place, long N)> rows, IReadOnlyDictionary<string, long>? last = null)
    {
        if (rows.Count == 0 && last is not { Count: > 0 })
            return;
        lock (gate)
        {
            using var tx = db.BeginTransaction();
            foreach (var r in rows.Concat((last ?? new Dictionary<string, long>()).Select(l => (Tool: l.Key, Kind: "last", Place: "", N: l.Value))))
                Exec("INSERT INTO aiwork(day, tool, kind, place, n) VALUES($d, $t, $k, $p, $n) " +
                     "ON CONFLICT(day, tool, kind, place) DO UPDATE SET n=CASE kind WHEN 'last' THEN MAX(n, excluded.n) ELSE n+excluded.n END",
                    ("$d", day.ToString("yyyy-MM-dd")), ("$t", r.Tool), ("$k", r.Kind), ("$p", r.Place), ("$n", r.N));
            tx.Commit();
        }
    }

    public List<(string Tool, string Kind, string Place, long N)> Ai(DateTime from) =>
        Rows("SELECT tool, kind, place, CASE kind WHEN 'last' THEN MAX(n) ELSE SUM(n) END AS n FROM aiwork WHERE day >= $f AND kind <> 'link' GROUP BY 1, 2, 3", ("$f", from.ToString("yyyy-MM-dd")))
            .Select(r => ((string)r["tool"]!, (string)r["kind"]!, (string)r["place"]!, (long)r["n"]!)).ToList();

    public string? AiFirst() => Scalar<string>("SELECT MIN(day) FROM aiwork WHERE kind <> 'service'");
    public string? AiLink(string link) => Scalar<string>("SELECT tool FROM aiwork WHERE kind = 'link' AND place = $p ORDER BY day DESC LIMIT 1", ("$p", link));

    public void AddSites(DateTime day, IEnumerable<(string Program, string Owner, string Country, string Site, long N)> rows)
    {
        lock (gate)
        {
            using var tx = db.BeginTransaction();
            foreach (var r in rows)
                Exec("INSERT INTO sites(day, program, owner, country, site, n) VALUES($d, $p, $o, $c, $s, $n) ON CONFLICT(day, program, owner, country, site) DO UPDATE SET n=n+excluded.n",
                    ("$d", day.ToString("yyyy-MM-dd")), ("$p", r.Program), ("$o", r.Owner), ("$c", r.Country), ("$s", r.Site), ("$n", r.N));
            tx.Commit();
        }
    }

    public List<(string Owner, string Country, string Site, long N)> Sites(DateTime from, IEnumerable<string> programs) =>
        programs.Distinct().SelectMany(p => Rows("SELECT owner, country, site, SUM(n) AS n FROM sites WHERE day >= $f AND program = $p GROUP BY 1, 2, 3", ("$f", from.ToString("yyyy-MM-dd")), ("$p", p)))
            .GroupBy(r => ((string)r["owner"]!, (string)r["country"]!, (string)r["site"]!)).Select(g => (g.Key.Item1, g.Key.Item2, g.Key.Item3, g.Sum(r => (long)r["n"]!))).ToList();

    public string? TalksFirst() => Scalar<string>("SELECT MIN(day) FROM talks");

    public List<(string Owner, string Country, string Tracker, long Sent, long Received)> Talks(DateTime from, IEnumerable<string> programs) =>
        programs.Distinct().SelectMany(p => Rows("SELECT owner, country, tracker, SUM(sent) AS sent, SUM(received) AS received FROM talks WHERE day >= $f AND program = $p GROUP BY 1, 2, 3",
            ("$f", from.ToString("yyyy-MM-dd")), ("$p", p)))
            .Select(r => ((string)r["owner"]!, (string)r["country"]!, (string)r["tracker"]!, (long)r["sent"]!, (long)r["received"]!)).ToList();

    /// <summary>The same the other way round: each company with the programs that talked to it.</summary>
    public List<(string Owner, string Country, string Program, long Sent, long Received)> TalksByCompany(DateTime from) =>
        Rows("SELECT owner, country, program, SUM(sent) AS sent, SUM(received) AS received FROM talks WHERE day >= $f GROUP BY 1, 2, 3", ("$f", from.ToString("yyyy-MM-dd")))
            .Select(r => ((string)r["owner"]!, (string)r["country"]!, (string)r["program"]!, (long)r["sent"]!, (long)r["received"]!)).ToList();

    public List<(string Owner, string Country, string Site, long N)> SitesByCompany(DateTime from) =>
        Rows("SELECT owner, country, site, SUM(n) AS n FROM sites WHERE day >= $f GROUP BY 1, 2, 3", ("$f", from.ToString("yyyy-MM-dd")))
            .Select(r => ((string)r["owner"]!, (string)r["country"]!, (string)r["site"]!, (long)r["n"]!)).ToList();

    public Dictionary<string, long> TrackersByProgram(DateTime from) =>
        Rows("SELECT program, COUNT(DISTINCT tracker) AS n FROM talks WHERE day >= $f AND tracker <> '' GROUP BY 1", ("$f", from.ToString("yyyy-MM-dd")))
            .ToDictionary(r => (string)r["program"]!, r => (long)r["n"]!);

    private const string TrafficSums = "SUM(sent) AS sent, SUM(received) AS received, SUM(homeSent) AS homeSent, SUM(homeReceived) AS homeReceived";

    public string? TrafficFirst() => Scalar<string>("SELECT MIN(day) FROM traffic");

    /// <summary>The newest path stands for the program (its version folder changes with updates).</summary>
    public List<Dictionary<string, object?>> TrafficPrograms(DateTime from, DateTime? until = null)
    {
        var rows = Rows($"SELECT program, image, MAX(day) AS last, {TrafficSums} FROM traffic WHERE day >= $f AND ($u IS NULL OR day < $u) GROUP BY program " +
                        "ORDER BY SUM(sent + received + homeSent + homeReceived) DESC LIMIT 500", ("$f", from.ToString("yyyy-MM-dd")), ("$u", until?.ToString("yyyy-MM-dd")));
        return rows;
    }

    public List<Dictionary<string, object?>> TrafficDays(DateTime from, bool byMonth, string? program) =>
        Rows($"SELECT substr(day, 1, $n) AS day, {TrafficSums} FROM traffic WHERE day >= $f AND ($p IS NULL OR program = $p) GROUP BY 1 ORDER BY 1",
            ("$n", byMonth ? 7 : 10), ("$f", from.ToString("yyyy-MM-dd")), ("$p", program));

    // --- Load --------------------------------------------------------------------------------------

    /// <summary>Processor time by hour. The row without a program says how long was measured.</summary>
    public void AddLoad(DateTime hour, IEnumerable<(bool Away, string Program, string Image, long Ms)> rows)
    {
        lock (gate)
        {
            using var tx = db.BeginTransaction();
            foreach (var r in rows)
                Exec("INSERT INTO load(day, hour, away, program, image, ms) VALUES($d, $h, $a, $p, $i, $m) ON CONFLICT(day, hour, away, program) DO UPDATE SET image=excluded.image, ms=ms+excluded.ms",
                    ("$d", hour.ToString("yyyy-MM-dd")), ("$h", hour.Hour), ("$a", r.Away ? 1 : 0), ("$p", r.Program), ("$i", r.Image), ("$m", r.Ms));
            tx.Commit();
        }
    }

    public string? LoadFirst() => Scalar<string>("SELECT MIN(day) FROM load");

    public List<(bool Away, string Program, string Image, long Ms)> Load(DateTime from) =>
        Rows("SELECT away, program, MAX(image) AS image, SUM(ms) AS ms FROM load WHERE day >= $f GROUP BY away, program", ("$f", from.ToString("yyyy-MM-dd")))
            .Select(r => ((long)r["away"]! == 1, (string)r["program"]!, (string)r["image"]!, (long)r["ms"]!)).ToList();

    public List<(string At, bool Away, string Program, long Ms)> LoadOf(DateTime from, string program, bool byDay) =>
        Rows($"SELECT {(byDay ? "day" : "CAST(hour AS TEXT)")} AS at, away, program, SUM(ms) AS ms FROM load WHERE day >= $f AND (program = '' OR program = $p) GROUP BY 1, 2, 3",
                ("$f", from.ToString("yyyy-MM-dd")), ("$p", program))
            .Select(r => ((string)r["at"]!, (long)r["away"]! == 1, (string)r["program"]!, (long)r["ms"]!)).ToList();

    // --- Cleaning up -------------------------------------------------------------------------------

    /// <summary>
    /// Old records go, so the database stops growing: stories, gray and learned signals after 90 days, yellow and red
    /// after a year, traffic after 13 months, whom a program talked to after one. What you marked normal and when a start-up entry first came stay.
    /// </summary>
    public (int Signals, int Stories, int Traffic) Clean(DateTime now)
    {
        const string kept = " AND kind <> 'autorun' AND NOT EXISTS (SELECT 1 FROM normal n WHERE n.key = signals.key)";
        lock (gate)
        {
            Delete("DELETE FROM talks WHERE day < $t", now.AddDays(-Traffic.KeepTalkDays).ToString("yyyy-MM-dd"));
            Delete("DELETE FROM sites WHERE day < $t", now.AddDays(-Traffic.KeepTalkDays).ToString("yyyy-MM-dd"));
            Delete("DELETE FROM aiwork WHERE day < $t", now.AddDays(-AiWork.KeepDays).ToString("yyyy-MM-dd"));
            Delete("DELETE FROM load WHERE day < $t", now.AddDays(-Messiah.Core.Load.KeepDays).ToString("yyyy-MM-dd"));
            Delete("DELETE FROM visits WHERE day < $t", now.AddDays(-GuardVisits.KeepDays).ToString("yyyy-MM-dd"));
            Delete("DELETE FROM asks WHERE day < $t", now.AddDays(-Messiah.Core.Asks.KeepDays).ToString("yyyy-MM-dd"));
            Delete("DELETE FROM fileprints WHERE sha NOT IN (SELECT sha FROM filechecks WHERE checked >= $t)", now.AddDays(-90).ToString("O"));
            var signals = Delete("DELETE FROM signals WHERE ts < $t AND (severity = 0 OR learned = 1)" + kept, now.AddDays(-90).ToString("O")) +
                          Delete("DELETE FROM signals WHERE ts < $t" + kept, now.AddYears(-1).ToString("O"));
            Exec("DELETE FROM replays WHERE signal NOT IN (SELECT id FROM signals)");
            Exec("DELETE FROM times WHERE slot < $t", ("$t", now.AddDays(-Traffic.KeepSlotDays).ToUniversalTime().Ticks / TimeSpan.TicksPerMinute / Traffic.SlotMinutes));
            Exec("DELETE FROM timeprograms WHERE id NOT IN (SELECT program FROM times)");
            return (signals, Delete("DELETE FROM stories WHERE ts < $t", now.AddDays(-90).ToString("O")),
                Delete("DELETE FROM traffic WHERE day < $t", now.AddMonths(-Traffic.KeepMonths).ToString("yyyy-MM-dd")));
        }
    }

    private int Delete(string sql, string before)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$t", before);
        return cmd.ExecuteNonQuery();
    }

    // --- For the window ----------------------------------------------------------------------------

    private List<Dictionary<string, object?>> Rows(string sql, params (string, object?)[] args)
    {
        lock (gate)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = sql;
            foreach (var (n, v) in args)
                cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
            using var r = cmd.ExecuteReader();
            var rows = new List<Dictionary<string, object?>>();
            while (r.Read())
            {
                var row = new Dictionary<string, object?>();
                for (var i = 0; i < r.FieldCount; i++)
                    row[r.GetName(i)] = r.IsDBNull(i) ? null : r.GetValue(i);
                rows.Add(row);
            }
            return rows;
        }
    }

    private const string SignalColumns = "id, ts, kind, severity, learned, acked, pid, process, image, title, what, why, todo, facts, key";

    /// <summary>Newest first. before: only older than this id (paging); after: only newer (polling).</summary>
    /// <summary>until: only older than this moment (to jump to a day).</summary>
    public List<Dictionary<string, object?>> Signals(long before, long after, int limit, int minSeverity, bool withLearned, string? until = null)
    {
        var rows = Rows($"SELECT {SignalColumns} FROM signals WHERE ($b <= 0 OR id < $b) AND id > $a AND severity >= $s " +
                        "AND ($l = 1 OR learned = 0) AND ($u = '' OR ts < $u) ORDER BY id DESC LIMIT $n",
            ("$b", before), ("$a", after), ("$s", minSeverity), ("$l", withLearned ? 1 : 0), ("$u", until ?? ""), ("$n", Math.Clamp(limit, 1, 500)));
        foreach (var row in rows)
            row["normal"] = row["key"] is string k && IsNormal(k);
        return rows;
    }

    /// <summary>Yellow and red signals since a moment, without the learned ones: only what decides if they pop up.</summary>
    public List<(DateTime Time, string Kind, long Severity)> ForNotify(DateTime since) =>
        Rows("SELECT ts, kind, severity FROM signals WHERE ts >= $t AND learned = 0 AND severity > 0", ("$t", since.ToString("O")))
            .Select(r => (DateTime.Parse((string)r["ts"]!), (string)r["kind"]!, (long)r["severity"]!)).ToList();

    /// <summary>For the start-up view: when signals with keys under a prefix were first and last raised.</summary>
    public List<Dictionary<string, object?>> KeyHistory(string prefix) =>
        Rows("SELECT key, MIN(ts) AS first, MAX(ts) AS last, MAX(id) AS id FROM signals WHERE key LIKE $p ESCAPE '!' GROUP BY key",
            ("$p", prefix.Replace("!", "!!").Replace("%", "!%").Replace("_", "!_") + "%"));

    /// <summary>All signals since a moment, oldest first (for the report; at most 5000).</summary>
    public List<Dictionary<string, object?>> SignalsSince(DateTime since) =>
        Rows($"SELECT {SignalColumns} FROM signals WHERE ts >= $t ORDER BY id LIMIT 5000", ("$t", since.ToString("O")));

    /// <summary>Yellow and red signals of these kinds after one, the oldest first.</summary>
    public List<Dictionary<string, object?>> SignalsOfKinds(IEnumerable<string> kinds, long after) =>
        Rows($"SELECT id, kind, key, what, facts FROM signals WHERE id > $a AND severity > 0 AND learned = 0 AND kind IN ({string.Join(",", kinds.Select(k => $"'{k}'"))}) ORDER BY id", ("$a", after));

    /// <summary>
    /// Everything stored that mentions a program, an address, a site or a file: signals (with learned ones), stories of
    /// finished processes, measures and what you marked normal. Case is ignored for Latin letters (SQLite LIKE).
    /// </summary>
    public Dictionary<string, object?> Search(string q)
    {
        var like = "%" + q.Replace("!", "!!").Replace("%", "!%").Replace("_", "!_") + "%";
        const string esc = " ESCAPE '!'";
        var signals = Rows($"SELECT {SignalColumns} FROM signals WHERE title LIKE $q{esc} OR what LIKE $q{esc} OR process LIKE $q{esc} " +
                           $"OR image LIKE $q{esc} OR key LIKE $q{esc} ORDER BY id DESC LIMIT 300", ("$q", like));
        foreach (var row in signals)
            row["normal"] = row["key"] is string k && IsNormal(k);
        return new()
        {
            ["signals"] = signals,
            ["stories"] = Rows($"SELECT ts, pid, image, story FROM stories WHERE image LIKE $q{esc} OR story LIKE $q{esc} ORDER BY id DESC LIMIT 40", ("$q", like)),
            ["measures"] = Rows($"SELECT id, ts, kind, target, detail, active, ended FROM measures WHERE target LIKE $q{esc} OR detail LIKE $q{esc} ORDER BY id DESC LIMIT 20", ("$q", like)),
            ["normal"] = Rows($"SELECT n.key, n.since, n.how, (SELECT title FROM signals s WHERE s.key=n.key ORDER BY id DESC LIMIT 1) AS title " +
                              $"FROM normal n WHERE n.key LIKE $q{esc} ORDER BY n.since DESC LIMIT 20", ("$q", like)),
            ["programs"] = Rows($"SELECT path, signer, checked FROM programs WHERE path LIKE $q{esc} OR signer LIKE $q{esc} ORDER BY checked DESC LIMIT 20", ("$q", like)),
        };
    }

    public Dictionary<string, object?>? SignalById(long id) =>
        Rows($"SELECT {SignalColumns} FROM signals WHERE id=$id", ("$id", id)).FirstOrDefault();

    public List<Dictionary<string, object?>> SignalsBetween(DateTime from, DateTime to) =>
        Rows($"SELECT {SignalColumns} FROM signals WHERE ts >= $f AND ts < $t ORDER BY id LIMIT 5000", ("$f", from.ToString("O")), ("$t", to.ToString("O")));

    /// <summary>The programs that ended in a period, the ones with the most runs first.</summary>
    public List<(string Image, long Times, string Last)> StoriesBetween(DateTime from, DateTime to) =>
        Rows("SELECT image, COUNT(*) AS n, MAX(ts) AS last FROM stories WHERE ts >= $f AND ts < $t AND image <> '' GROUP BY image ORDER BY n DESC LIMIT 200", ("$f", from.ToString("O")), ("$t", to.ToString("O")))
            .Select(r => ((string)r["image"]!, (long)r["n"]!, (string)r["last"]!)).ToList();

    public long CountLike(string kind, string process, DateTime since) =>
        (long)Rows("SELECT COUNT(*) AS n FROM signals WHERE kind=$k AND process=$p AND ts >= $t", ("$k", kind), ("$p", process), ("$t", since.ToString("O"))).Single()["n"]!;

    public long LastSignalId() => Scalar<long>("SELECT COALESCE(MAX(id), 0) FROM signals");

    /// <summary>Red and yellow signals you have not looked at yet (learned ones never need you): how many, and a sum that
    /// changes when they do.</summary>
    public (long Count, long Sum) Unseen()
    {
        var r = Rows("SELECT COUNT(*) AS n, COALESCE(SUM(id), 0) AS s FROM signals WHERE acked=0 AND learned=0 AND severity>0").Single();
        return ((long)r["n"]!, (long)r["s"]!);
    }

    /// <summary>These signals, the red and the newest first.</summary>
    public List<Dictionary<string, object?>> Waiting(int limit) =>
        Rows($"SELECT {SignalColumns} FROM signals WHERE acked=0 AND learned=0 AND severity>0 ORDER BY severity DESC, id DESC LIMIT $n", ("$n", limit));

    /// <summary>The yellow and red signals of one day, and the programs first seen on the internet then; the newest first.</summary>
    public List<Dictionary<string, object?>> SignalsOfDay(DateTime day) =>
        Rows("SELECT id, ts, kind, severity, acked, process, image, title FROM signals WHERE ts >= $d AND ts < $e AND ((severity > 0 AND learned = 0) OR kind = 'first-net') ORDER BY id DESC",
            ("$d", day.ToString("yyyy-MM-dd")), ("$e", day.AddDays(1).ToString("yyyy-MM-dd")));

    /// <summary>How many yellow and red signals came in each hour of a day.</summary>
    public Dictionary<(int Hour, int Severity), long> SignalHours(DateTime day) =>
        Rows("SELECT substr(ts, 12, 2) AS h, severity, COUNT(*) AS n FROM signals WHERE ts >= $d AND ts < $e AND severity > 0 AND learned = 0 GROUP BY 1, 2",
                ("$d", day.ToString("yyyy-MM-dd")), ("$e", day.AddDays(1).ToString("yyyy-MM-dd")))
            .ToDictionary(r => (int.Parse((string)r["h"]!), (int)(long)r["severity"]!), r => (long)r["n"]!);

    /// <summary>Everything recorded in one hour, the strongest first.</summary>
    public List<Dictionary<string, object?>> SignalsOfHour(DateTime hour) =>
        Rows($"SELECT {SignalColumns} FROM signals WHERE ts >= $a AND ts < $b ORDER BY CASE WHEN learned = 1 THEN 0 ELSE severity END DESC, id DESC LIMIT 40",
            ("$a", hour.ToString("yyyy-MM-ddTHH")), ("$b", hour.AddHours(1).ToString("yyyy-MM-ddTHH")));

    /// <summary>The newest first; what you marked as normal is not in the way.</summary>
    public List<Dictionary<string, object?>> SignalsAbout(DateTime from, IEnumerable<string> kinds) =>
        Rows($"SELECT id, ts, kind, severity, learned, acked, process, image, title, key FROM signals WHERE ts >= $d AND kind IN ({string.Join(",", kinds.Select(k => $"'{k}'"))}) ORDER BY id DESC LIMIT 2000",
            ("$d", from.ToString("yyyy-MM-dd")));

    public void AckAll(IEnumerable<long> ids)
    {
        foreach (var some in ids.Chunk(500))
            Exec($"UPDATE signals SET acked=1 WHERE id IN ({string.Join(",", some)})");
    }

    /// <summary>What still waits, per program file and severity, with the newest of each (SQLite takes the other columns from the MAX row).</summary>
    public List<Dictionary<string, object?>> WaitingBy() =>
        Rows("SELECT image, severity, COUNT(*) AS n, MAX(id) AS id, title, kind, ts FROM signals WHERE acked=0 AND learned=0 AND severity>0 AND image<>'' GROUP BY image, severity");

    /// <summary>Start-up entries and services that wait: they name no program, only what they start.</summary>
    public List<Dictionary<string, object?>> WaitingEntries() =>
        Rows("SELECT severity, id, title, kind, ts, key FROM signals WHERE acked=0 AND learned=0 AND severity>0 AND COALESCE(image, '')='' AND kind='autorun'");

    /// <summary>The waiting signals of one program (its older versions too), the strongest and newest first.</summary>
    public List<Dictionary<string, object?>> WaitingFor(IReadOnlySet<string> programs) =>
        Of(programs, "acked=0");

    /// <summary>The same, and after them those of today that were looked at already and are not marked as normal.</summary>
    public List<Dictionary<string, object?>> RecentFor(IReadOnlySet<string> programs, DateTime day) =>
        Of(programs, "(acked=0 OR ts >= $d)", ("$d", day.ToString("yyyy-MM-ddTHH:mm:ss")))
            .Where(r => (long)r["acked"]! == 0 || !IsNormal((string)r["key"]!)).OrderBy(r => (long)r["acked"]!).ToList();

    private List<Dictionary<string, object?>> Of(IReadOnlySet<string> programs, string which, params (string, object?)[] args) =>
        Rows($"SELECT id, ts, kind, severity, title, image, acked, key FROM signals WHERE learned=0 AND severity>0 AND {which} ORDER BY severity DESC, id DESC", args)
            .Where(r => r["image"] is string { Length: > 0 } image ? programs.Contains(Rules.Stable(image))
                : Picture.Beside(r["key"] as string) is { } folder && programs.Any(p => Path.GetDirectoryName(p) == folder)).ToList();

    /// <summary>Seen, but only up to the newest one that was shown: one that came in meanwhile still waits.</summary>
    public int AckFor(IReadOnlySet<string> programs, long upTo)
    {
        var ids = WaitingFor(programs).Select(r => (long)r["id"]!).Where(id => id <= upTo).ToList();
        AckAll(ids);
        return ids.Count;
    }

    public void Ack(long id) =>
        Exec(id > 0 ? "UPDATE signals SET acked=1 WHERE id=$id" : "UPDATE signals SET acked=1 WHERE acked=0", ("$id", id));

    public List<Dictionary<string, object?>> NormalList() =>
        Rows("SELECT n.key, n.since, n.how, (SELECT title FROM signals s WHERE s.key=n.key ORDER BY id DESC LIMIT 1) AS title " +
             "FROM normal n ORDER BY n.since DESC");

    public void NormalRemove(string key)
    {
        Exec("DELETE FROM normal WHERE key=$k", ("$k", key));
        leakMarks = null;
    }

    public long AddMeasure(string kind, string target, string detail)
    {
        Exec("INSERT INTO measures(ts, kind, target, detail) VALUES($t, $k, $g, $d)",
            ("$t", DateTime.Now.ToString("O")), ("$k", kind), ("$g", target), ("$d", detail));
        return Scalar<long>("SELECT MAX(id) FROM measures");
    }

    public List<Dictionary<string, object?>> Measures(bool activeOnly) =>
        Rows("SELECT id, ts, kind, target, detail, active, ended FROM measures WHERE ($a = 0 OR active = 1) ORDER BY id DESC LIMIT 200",
            ("$a", activeOnly ? 1 : 0));

    public void EndMeasure(long id) =>
        Exec("UPDATE measures SET active=0, ended=$t WHERE id=$id", ("$t", DateTime.Now.ToString("O")), ("$id", id));

    public List<Dictionary<string, object?>> SeenWith(string prefix) =>
        Rows("SELECT key, since FROM seen WHERE key LIKE $p ORDER BY since DESC", ("$p", prefix + "%"));

    public List<Dictionary<string, object?>> StoriesFor(string image, int limit) =>
        Rows("SELECT ts, pid, story FROM stories WHERE image=$i ORDER BY id DESC LIMIT $n", ("$i", image), ("$n", limit));

    /// <summary>For the advisor (read only): has Messiah seen this program, address or key before, and how often.</summary>
    public Dictionary<string, object?> Profile(string subject)
    {
        var like = "%" + subject.Replace("!", "!!").Replace("%", "!%").Replace("_", "!_") + "%";
        const string esc = " ESCAPE '!'";
        var counts = Rows("SELECT severity, COUNT(*) AS n, MIN(ts) AS first, MAX(ts) AS last, SUM(learned) AS learned FROM signals " +
                          "WHERE image=$s OR key LIKE $l" + esc + " GROUP BY severity", ("$s", subject), ("$l", like));
        return new Dictionary<string, object?>
        {
            ["subject"] = subject,
            ["signals"] = counts,
            ["recent"] = Rows("SELECT id, ts, kind, severity, title FROM signals WHERE image=$s OR key LIKE $l" + esc +
                              " ORDER BY id DESC LIMIT 5", ("$s", subject), ("$l", like)),
            ["normal"] = Rows("SELECT key, since, how FROM normal WHERE key LIKE $l" + esc + " LIMIT 10", ("$l", like)),
            ["seen"] = Rows("SELECT key, since FROM seen WHERE key LIKE $l" + esc + " ORDER BY since LIMIT 10", ("$l", like)),
            ["program"] = Rows("SELECT size, written, signer, checked FROM programs WHERE path=$s", ("$s", subject)).FirstOrDefault(),
        };
    }

    public void Dispose() => db.Dispose();
}
