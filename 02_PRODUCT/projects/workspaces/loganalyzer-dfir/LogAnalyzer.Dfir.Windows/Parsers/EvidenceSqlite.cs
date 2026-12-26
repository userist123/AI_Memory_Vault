using System.Buffers.Binary;
using System.Diagnostics;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace LogAnalyzer.Dfir.Windows.Parsers;

/// <summary>
/// The one way a database that comes from a station is opened: it may have been made to attack this program. Always on a working copy (never the stored
/// evidence). The file is opened for writing only so that SQLite can apply its -wal / -journal; SQL statements cannot change it (query_only). SQLite opens a
/// second file named by the data in one case only, the super-journal of a -journal: <see cref="JournalRefusal"/> stops it. ATTACH is off (limit 0) and needs an
/// SQL statement of ours, as does temp_store_directory; extensions are off, and no virtual table module of the shipped library reads files.
/// </summary>
internal static class EvidenceSqlite
{
    /// <summary>Largest text, blob or row read; a longer one stops the read with an error.</summary>
    internal const int MaxValueBytes = 32 * 1024 * 1024;

    /// <summary>Time one connection may live before its statements are interrupted.</summary>
    internal static readonly TimeSpan MaxTime = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Memory SQLite may take while one database is read, before its statements are interrupted. A real one takes a few MB; the file decides about the rest: a cache as large as
    /// the file (a field of its header), thousands of tables with thousands of columns, a table without the key by which it is read in order, which is then sorted in memory.
    /// </summary>
    internal const long MaxMemoryBytes = 512L * 1024 * 1024;

    /// <summary>
    /// The working copy of a database together with the -journal and the -wal beside it, which SQLite applies when it opens the copy. A side file that cannot be read,
    /// or that would do more than give the database its own pages back, is left out: it stays in the case as evidence, and a gap says so. So does a damaged -wal, which SQLite itself leaves out
    /// without a word (<see cref="WalDamage"/>).
    /// </summary>
    public static string WorkingCopy(string fullPath, string work, string name, ParseResult result)
    {
        var copy = Path.Combine(work, name);
        File.Copy(fullPath, copy);
        File.SetAttributes(copy, FileAttributes.Normal);
        foreach (var side in new[] { "-journal", "-wal" })
        {
            if (!File.Exists(fullPath + side)) continue;
            string? why;
            bool partly = false;
            try
            {
                File.Copy(fullPath + side, copy + side);
                File.SetAttributes(copy + side, FileAttributes.Normal);
                (string Why, bool Partly)? damage = side == "-wal" ? WalDamage(copy) : null;
                (why, partly) = (side == "-journal" ? JournalRefusal(copy) : damage?.Why, damage?.Partly ?? false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { why = "nu a putut fi citit: " + ErrorText.Of(ex).TrimEnd('.'); }
            if (why is null) continue;
            if (!partly) File.Delete(copy + side);
            result.MalformedRecords++;   // what is only in that file was not read: the history is read in part, never „complet”
            result.Gaps.Add(new EvidenceGap(name + side, EvidenceStatus.Partial, partly ? $"fișierul {name}{side} {why}; bazei i s-a aplicat numai partea dinainte" : $"fișierul {name}{side} a rămas numai ca probă în caz și nu a fost aplicat bazei: {why}",
                side == "-wal" ? LastRecords : "Rândurile unei scrieri neterminate pot lipsi sau pot apărea pe jumătate", $"{name} și {name}{side}, cercetate cu o unealtă dedicată pe un calculator izolat", "Posibil"));
        }
        return copy;
    }

    internal const string LastRecords = "Ultimele înregistrări, aflate numai în acest fișier, pot lipsi";

    /// <summary>A program stopped in the middle of a write, or one that gave a write up, leaves such frames in a sound file too (review R36-1): the sentence does not choose between the causes.</summary>
    private const string NotLinked = "conține, de la un punct încolo, date care nu se leagă de cele dinainte: resturile unei scrieri abandonate, o copie făcută în timpul scrierii sau o deteriorare";

    /// <summary>
    /// What SQLite would leave out of the -wal beside this copy without saying it: the database then opens as if nothing had been written after it. Null when all of it is applied, when there is no
    /// -wal, and for an empty one, which is ordinary. <c>Partly</c>: the writes before the damage are applied. The frames of an earlier round that stay at the end of the file, with other salts than the header, are
    /// ordinary too. Layout: „Database File Format”, chapter 4 „The Write-Ahead Log”.
    /// </summary>
    internal static (string Why, bool Partly)? WalDamage(string copy)
    {
        if (!File.Exists(copy + "-wal")) return null;
        using var f = new FileStream(copy + "-wal", FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        if (f.Length == 0) return null;
        static (string, bool) Damaged(string how) => ($"este deteriorat ({how})", false);
        var head = new byte[32];
        if (f.Length < head.Length) return Damaged("este mai scurt decât antetul lui");
        f.ReadExactly(head);
        static uint At(byte[] b, int at) => BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(at));
        uint magic = At(head, 0), page = At(head, 8);
        if ((magic & ~1u) != 0x377F0682 || page is < 512 or > 65_536 || !System.Numerics.BitOperations.IsPow2(page)) return Damaged("nu începe ca un fișier -wal");
        bool big = (magic & 1) != 0;
        var sum = Checksum(head.AsSpan(0, 24), (0, 0), big);
        if (sum != (At(head, 24), At(head, 28))) return Damaged("suma de control a antetului nu se potrivește");
        if (PageSizeOf(copy) is { } own && own != page) return ("nu este al acestei baze (are altă mărime a paginii)", false);

        var frame = new byte[24 + page];
        bool first = true, ended = false, written = false;
        while (f.ReadAtLeast(frame, frame.Length, throwOnEndOfStream: false) is var n && n > 0)
        {
            // a frame of zeros was never written, as after a power cut: no earlier round leaves one
            bool ofThisRound = n < 16 ? !ended : frame.AsSpan(8, 8).SequenceEqual(head.AsSpan(16, 8)) || !ended && !frame.AsSpan(8, 8).ContainsAnyExcept((byte)0);
            if (!ended && ofThisRound && n == frame.Length && At(frame, 0) != 0)
            {
                sum = Checksum(frame.AsSpan(24), Checksum(frame.AsSpan(0, 8), sum, big), big);
                if (sum == (At(frame, 16), At(frame, 20)))
                {
                    first = false;
                    written |= At(frame, 4) != 0;   // the last frame of a finished write; SQLite applies nothing without one
                    continue;
                }
            }
            if (ofThisRound || first) return written ? (NotLinked, true) : Damaged("datele de după antet nu se potrivesc cu suma lor de control");
            ended = true;
        }
        return null;
    }

    private static (uint, uint) Checksum(ReadOnlySpan<byte> data, (uint A, uint B) s, bool big)
    {
        unchecked
        {
            for (int i = 0; i + 8 <= data.Length; i += 8)
            {
                s.A += (big ? BinaryPrimitives.ReadUInt32BigEndian(data[i..]) : BinaryPrimitives.ReadUInt32LittleEndian(data[i..])) + s.B;
                s.B += (big ? BinaryPrimitives.ReadUInt32BigEndian(data[(i + 4)..]) : BinaryPrimitives.ReadUInt32LittleEndian(data[(i + 4)..])) + s.A;
            }
        }
        return s;
    }

    /// <summary>The page size in the header of the database; null when the file is shorter than its header.</summary>
    private static uint? PageSizeOf(string copy)
    {
        using var f = new FileStream(copy, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var head = new byte[100];
        if (f.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) < head.Length) return null;
        return BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(16)) is var size && size == 1 ? 65_536u : size;
    }

    /// <summary>The mark at the start of a rollback journal and at the end of one that names a super-journal.</summary>
    private static ReadOnlySpan<byte> JournalMagic => [0xd9, 0xd5, 0x05, 0xf9, 0x20, 0xa1, 0x63, 0xd7];

    /// <summary>
    /// Why the rollback journal beside this copy may not be applied; null when it may, or when there is none. The journal only has to give old pages back, but two of its
    /// fields reach further. The name at its end is taken for the common journal of several databases: after the rollback SQLite deletes that file, whatever it is, and a
    /// name on a server is a network connection. The former size of the database is where the copy is grown first: 512 bytes can ask for terabytes.
    /// </summary>
    private static string? JournalRefusal(string copy)
    {
        if (!File.Exists(copy + "-journal")) return null;
        using var f = new FileStream(copy + "-journal", FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        Span<byte> b = stackalloc byte[28];
        if (f.Length >= 8)
        {
            f.Position = f.Length - 8;
            f.ReadExactly(b[..8]);
            if (b[..8].SequenceEqual(JournalMagic)) return "la sfârșitul lui este numele altui fișier, pe care SQLite l-ar șterge după aplicare";
        }
        if (f.Length < b.Length) return null;   // shorter than a header: SQLite does not apply it
        f.Position = 0;
        f.ReadExactly(b);
        if (!b[..8].SequenceEqual(JournalMagic)) return null;
        ulong pages = BinaryPrimitives.ReadUInt32BigEndian(b[16..]), pageSize = BinaryPrimitives.ReadUInt32BigEndian(b[24..]);
        // the rule SQLite itself has for a -wal; a page size of 0 (SQLite before 2008) means the one of the database, at most 65,536
        return pages * (pageSize == 0 ? 65_536 : pageSize) > (ulong)(new FileInfo(copy).Length + f.Length + 65_536)
            ? "cere ca baza să crească mult peste mărimea ei, deci nu este al acestei baze sau a fost modificat"
            : null;
    }

    public static SqliteConnection Open(string copy, TimeSpan? maxTime = null, long maxMemory = MaxMemoryBytes, CancellationToken ct = default)
    {
        Batteries_V2.Init();
        // every database of a station passes here: whoever made the copy, a journal that reaches for another file is never opened
        if (JournalRefusal(copy) is { } why) throw new InvalidDataException($"Baza nu a fost deschisă, din cauza jurnalului de lângă ea: {why}.");
        var c = new SqliteConnection(SearchSqliteCopy.ConnectionString(copy));
        try
        {
            c.Open();
            c.EnableExtensions(false);
            raw.sqlite3_limit(c.Handle, raw.SQLITE_LIMIT_LENGTH, MaxValueBytes);
            raw.sqlite3_limit(c.Handle, raw.SQLITE_LIMIT_ATTACHED, 0);
            var watch = Stopwatch.StartNew();
            var limit = maxTime ?? MaxTime;
            long before = raw.sqlite3_memory_used();
            raw.sqlite3_progress_handler(c.Handle, 1000, _ => ct.IsCancellationRequested || watch.Elapsed > limit || raw.sqlite3_memory_used() - before > maxMemory ? 1 : 0, null);
            using var cmd = c.CreateCommand();
            // the CHECK constraints are expressions written in the file, which quick_check would calculate; an automatic index holds whole columns in memory
            cmd.CommandText = "PRAGMA trusted_schema=OFF; PRAGMA cell_size_check=ON; PRAGMA mmap_size=0; PRAGMA ignore_check_constraints=ON; PRAGMA automatic_index=OFF; PRAGMA query_only=ON;";
            cmd.ExecuteNonQuery();
            return c;
        }
        catch
        {
            c.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Why the object with this name may not be read, or null when it is an ordinary table (or is absent). A view, a virtual table or a generated column
    /// would let the file decide which SQL runs, or what a read returns, under an expected name. <paramref name="byRowid"/>: the table is read in the order of its
    /// rowid (<see cref="ReadRows"/>), which must be the real one; a column of that name would have the whole table sorted in memory.
    /// </summary>
    public static string? Refusal(SqliteConnection c, string name, bool byRowid = false)
    {
        using var cmd = c.CreateCommand();
        cmd.Parameters.AddWithValue("$n", name);
        cmd.CommandText = "SELECT type, substr(sql, 1, 64), rootpage FROM sqlite_master WHERE type IN ('table', 'view') AND name = $n COLLATE NOCASE";
        using (var r = cmd.ExecuteReader())
        {
            if (!r.Read()) return null;
            if (r.GetString(0) == "view") return $"„{name}” este o vedere (VIEW), nu o tabelă reală";
            // SQLite writes "CREATE TABLE" itself for an ordinary table; anything else (virtual table, rewritten schema) is refused
            if (r.IsDBNull(1) || !r.GetString(1).StartsWith("CREATE TABLE", StringComparison.OrdinalIgnoreCase) || r.IsDBNull(2) || r.GetInt64(2) <= 0)
                return $"„{name}” este o tabelă virtuală, nu o tabelă reală";
        }
        cmd.CommandText = "SELECT count(*) FROM pragma_table_xinfo($n) WHERE hidden IN (2, 3)";
        if (cmd.ExecuteScalar() is long n && n > 0) return $"tabela „{name}” are coloane calculate, pe care un istoric sau un index real nu le are";
        if (!byRowid) return null;
        cmd.CommandText = "SELECT (SELECT count(*) FROM pragma_table_info($n) WHERE lower(name) = 'rowid') + (SELECT count(*) FROM pragma_table_list($n) WHERE wr <> 0)";
        return cmd.ExecuteScalar() is long other && other > 0 ? $"tabela „{name}” nu are numerotarea internă a rândurilor, pe care un istoric real o are" : null;
    }

    // ---- the rows of a browser history ----

    /// <summary>Longest text kept of an address, a title or a path, as in the Windows Search parsers.</summary>
    internal const int MaxTextChars = 2_048;
    internal const string CutMark = "… (tăiat)";

    /// <summary>
    /// What one table of a history may put in memory: rows (several years of visits), and characters of text over all of them. A small file can hold millions of rows,
    /// or repeat one long address for each visit.
    /// </summary>
    internal const int MaxRows = 300_000;
    internal const long MaxTableChars = 150_000_000;

    /// <summary>SQL for a text column cut inside SQLite, one character past what is kept so that the cut is seen: a value of many MB never reaches the program.</summary>
    public static string TextSql(string column) => $"substr({column}, 1, {MaxTextChars + 1})";

    /// <summary>SQL for a column that holds a number; a text put there instead is cut.</summary>
    public static string NumberSql(string column) => $"CASE typeof({column}) WHEN 'text' THEN substr({column}, 1, 64) WHEN 'blob' THEN NULL ELSE {column} END";

    /// <summary>A text read with <see cref="TextSql"/>; one that was cut says so at its end.</summary>
    public static string Text(SqliteDataReader r, int column)
    {
        var s = r.IsDBNull(column) ? "" : r.GetString(column);
        return s.Length <= MaxTextChars ? s : s[..(char.IsHighSurrogate(s[MaxTextChars - 1]) ? MaxTextChars - 1 : MaxTextChars)] + CutMark;
    }

    /// <summary>
    /// The rows of one table as events, in the order of the table. <paramref name="select"/> gives them from the last one to the first (ORDER BY rowid DESC, which needs no
    /// sorting in memory): past the limits the first rows are the ones left out, and a gap says how many.
    /// </summary>
    public static void ReadRows(SqliteConnection c, string select, string count, string file, string one, string many, int maxRows, Func<SqliteDataReader, TimelineEvent> toEvent,
                                IEventSink sink, ParseResult result, CancellationToken ct)
    {
        var events = new List<TimelineEvent>();
        long chars = 0;
        bool more = false;
        using var cmd = c.CreateCommand();
        try
        {
            cmd.CommandText = select;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                ct.ThrowIfCancellationRequested();
                if (events.Count >= maxRows || chars >= MaxTableChars) { more = true; break; }
                var e = toEvent(r);
                events.Add(e);
                result.Records++;
                chars += e.Summary.Length + e.Path.Length + e.Fields.Values.Sum(v => (long)v.Length);
            }
        }
        finally { for (int i = events.Count - 1; i >= 0; i--) sink.Add(events[i]); }
        if (!more) return;
        cmd.CommandText = count;
        long total = Convert.ToInt64(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture), left = total - events.Count;
        result.MalformedRecords++;   // rows that were not read: the file is read in part
        result.Gaps.Add(new EvidenceGap(file, EvidenceStatus.Partial,
            $"fișierul are {RoText.Count(total, one, many)}, peste limita pentru un fișier; au fost citite ultimele {RoText.Number(events.Count)} după numărul de ordine; necitite: {RoText.Number(left)}",
            "Rândurile necitite lipsesc din cronologie", $"Fișierul {file}, cu o unealtă dedicată", "Posibil"));
    }

    /// <summary>The Romanian sentence for a read stopped by one of the limits set here, or by the memory; null for any other SQLite error.</summary>
    public static string? LimitReached(SqliteException ex) => ex.SqliteErrorCode switch
    {
        raw.SQLITE_INTERRUPT => $"citirea a depășit limita de {MaxTime.TotalMinutes:0} minute sau de {MaxMemoryBytes / (1024 * 1024)} MB de memorie și a fost oprită",
        raw.SQLITE_TOOBIG => $"baza conține o valoare mai mare de {MaxValueBytes / (1024 * 1024)} MB, care nu se citește",
        raw.SQLITE_NOMEM => ErrorText.Of(new OutOfMemoryException()).TrimEnd('.'),
        _ => null,
    };
}
