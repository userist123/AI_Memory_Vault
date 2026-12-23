using System.Globalization;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;
using Microsoft.Data.Sqlite;

namespace LogAnalyzer.Dfir.Windows.Parsers;

/// <summary>
/// The history of the camera, the microphone, the location and the capture of the screen: CapabilityAccessManager.db of Windows 11 (from 22H2), about 30 days of it. The registry
/// (<see cref="CapabilityUse"/>) keeps only the last use of each program. The tables PackagedUsageHistory and NonPackagedUsageHistory hold numbers; the names are in tables of
/// (ID, StringValue). Layout: Cyber Sundae DFIR, „CapabilityAccessManager.db Deep Dive, Part 1”. A row says which program used the device and when; it does not say what was
/// recorded, nor that a page open in a browser received the image. Read from a copy that nobody trusts, with the limits of <see cref="EvidenceSqlite"/>.
/// </summary>
public sealed class CapabilityHistoryParser : EvidenceParserBase
{
    public const string SourceTypeName = "capability_access_db", WalSourceType = "capability_access_wal", DatabaseFileName = "CapabilityAccessManager.db";
    /// <summary>The source of the rows about the location and the capture of the screen; the camera and the microphone have the one of <see cref="CapabilityUse"/>.</summary>
    public const string OtherSource = "Locație și captură de ecran";
    /// <summary>The published databases have a few hundred rows.</summary>
    public const long MaxFileBytes = 256L * 1024 * 1024;
    public const int MaxRowsPerTable = 50_000;
    private const int MaxNameIds = 64;

    /// <summary>The capabilities that are read, with the words of the sentences: what was used, what a refused program had asked for, what a row does not say.</summary>
    private static readonly Dictionary<string, (string Device, string Used, string Asked, string NotSaid)> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["webcam"] = (CapabilityUse.Camera, "Camera a fost folosită", "camera", "nu ce s-a filmat"),
        ["microphone"] = (CapabilityUse.Microphone, "Microfonul a fost folosit", "microfonul", "nu ce s-a înregistrat"),
        ["location"] = ("", "Locația stației a fost folosită", "locația stației", "nu locul"),
        ["graphicsCaptureProgrammatic"] = ("", "Dreptul de a captura ecranul a fost folosit", "dreptul de a captura ecranul", "nu ce se vedea pe ecran"),
        ["graphicsCaptureWithoutBorder"] = ("", "Dreptul de a captura ecranul fără chenar de avertizare a fost folosit", "dreptul de a captura ecranul fără chenar de avertizare", "nu ce se vedea pe ecran"),
    };

    private readonly int _maxRows;
    public CapabilityHistoryParser() : this(MaxRowsPerTable) { }
    /// <summary>For the tests of the limit; never above <see cref="MaxRowsPerTable"/>.</summary>
    internal CapabilityHistoryParser(int maxRows) => _maxRows = Math.Min(maxRows, MaxRowsPerTable);

    public override ParserDescriptor Descriptor { get; } = new()
    {
        ParserId = "CapabilityHistoryParser", Version = "1.0", Artifact = "Istoricul folosirii camerei, microfonului, locației și capturii ecranului (CapabilityAccessManager.db)",
        SourceTypes = [SourceTypeName], FileNames = [DatabaseFileName], Fingerprints = ["sqlite"], MaxInputBytes = MaxFileBytes,
        SupportedOs = "Oricare (SQLite pe o copie de lucru)",
        FormatVersions = ["Windows 11 22H2 – 25H2: tabelele PackagedUsageHistory și NonPackagedUsageHistory cu tabelele lor de nume"],
        Limitations =
        [
            "Windows ține aproximativ 30 de zile; folosirile mai vechi lipsesc.",
            "Un rând arată programul care a folosit camera sau microfonul, nu ce s-a filmat ori s-a înregistrat și nici că o pagină deschisă în browser a primit imaginea.",
            "Contul este dat prin identificatorul lui (SID), fără nume.",
            "Fișierul -wal ține adesea o parte din rânduri; fără el, ultimele folosiri pot lipsi. Când îl aduce operatorul, programul nu poate ști dacă este din același moment cu baza.",
            $"Se citesc cel mult ultimele {RoText.Number(MaxRowsPerTable)} de rânduri din fiecare tabelă; un gol spune câte au rămas necitite.",
        ],
        Status = ParserMaturity.Tested,
        Validation = "CapabilityHistoryTests: baze sintetice cu forma din Windows 11 22H2 și 24H2, baze și jurnale ostile, limite",
    };

    protected override void ParseCore(EvidenceItem item, string fullPath, IEventSink sink, ParseResult result, CancellationToken ct)
    {
        var work = WorkFolders.NewWorkDirectory(fullPath, "sqlite");
        try
        {
            using var c = EvidenceSqlite.Open(Copy(item, fullPath, work, result, ct), ct: ct);
            if ((EvidenceSqlite.Refusal(c, "Capabilities") ?? Missing(c, "Capabilities", "ID", "StringValue")) is { } refused)
            {
                NotRead(result, "Capabilities", refused, "Nu se știe ce programe au folosit camera, microfonul sau locația");
                result.Status = EvidenceStatus.Failed;
                result.Error = $"Istoricul nu a fost citit: {refused}.";
                return;
            }
            var ids = CapabilityIds(c);
            foreach (var (table, nameColumn, names) in new[] { ("NonPackagedUsageHistory", "BinaryFullPath", "BinaryFullPaths"), ("PackagedUsageHistory", "PackageFamilyName", "PackageFamilyNames") })
                ReadTable(c, table, nameColumn, names, ids, item, sink, result, ct);
        }
        catch (SqliteException ex) when (EvidenceSqlite.LimitReached(ex) is { } why)
        {
            ct.ThrowIfCancellationRequested();
            result.Status = result.Records > 0 ? EvidenceStatus.Partial : EvidenceStatus.Failed;
            result.Error = $"Citire oprită: {why}.";
            result.Gaps.Add(new EvidenceGap(DatabaseFileName, result.Status, why, "Restul istoricului nu a fost citit", $"Fișierul {DatabaseFileName}, cu o unealtă dedicată", "Posibil"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            WorkFolders.TryDelete(work);
        }
    }

    // ---- the copy ----

    /// <summary>The working copy with its -wal. A -wal that is not of this database can turn it into one that never existed: when the pair does not pass the check of SQLite, the database is read alone, and that is said.</summary>
    private static string Copy(EvidenceItem item, string fullPath, string work, ParseResult result, CancellationToken ct)
    {
        var spec = new SearchSqliteSpec(DatabaseFileName, ["Capabilities", "NonPackagedUsageHistory", "PackagedUsageHistory"], "", "", "", MaxFileBytes);
        var wal = new FileInfo(fullPath + "-wal");
        bool tooLarge = wal.Exists && wal.Length > MaxFileBytes;
        if (wal.Exists && !tooLarge)
        {
            var pair = EvidenceSqlite.WorkingCopy(fullPath, Directory.CreateDirectory(Path.Combine(work, "pereche")).FullName, DatabaseFileName, result);
            if (!File.Exists(pair + "-wal")) return Alone(pair);   // a -wal that could not be copied, or a damaged one, has its own gap
            if (SearchSqliteCopy.QuickCheck(spec, pair, ct) is null) return pair;
            result.Gaps.RemoveAll(g => g.Artifact == DatabaseFileName + "-wal");   // not even the part before its damage is applied
        }
        if (wal.Exists)
        {
            result.MalformedRecords++;
            result.Gaps.Add(new EvidenceGap(DatabaseFileName + "-wal", EvidenceStatus.Partial, tooLarge ? $"fișierul are peste {RoText.Number(MaxFileBytes / (1024 * 1024))} MB și nu a fost aplicat bazei" : "fișierul nu se potrivește cu baza și nu a fost aplicat",
                "Ultimele folosiri, aflate numai în acest fișier, pot lipsi", $"{DatabaseFileName} și {DatabaseFileName}-wal copiate în același moment", "Posibil"));
        }
        else if (!item.Notes.Contains(NoWalNote, StringComparison.Ordinal))
            result.Gaps.Add(new EvidenceGap(DatabaseFileName + "-wal", EvidenceStatus.Partial, "baza a fost adusă fără fișierul -wal de lângă ea", "Ultimele folosiri, aflate numai în acel fișier, pot lipsi",
                $"Importați {DatabaseFileName} împreună cu {DatabaseFileName}-wal din același folder", "Posibil"));
        var alone = Path.Combine(work, DatabaseFileName);
        File.Copy(fullPath, alone);
        File.SetAttributes(alone, FileAttributes.Normal);
        return Alone(alone);

        string Alone(string copy)
        {
            if (SearchSqliteCopy.QuickCheck(spec, copy, ct, requireTables: false) is { } unsound)
                result.Gaps.Add(new EvidenceGap(DatabaseFileName, EvidenceStatus.Partial, unsound, "Unele rânduri pot lipsi sau pot fi citite greșit", $"Alt exemplar al fișierului {DatabaseFileName}", "Posibil"));
            return copy;
        }
    }

    /// <summary>Written by the collector when the station had no -wal beside the database: then nothing is missing.</summary>
    internal const string NoWalNote = "Lângă bază nu era niciun fișier -wal.";

    // ---- the tables ----

    private static HashSet<string> Columns(SqliteConnection c, string table)
    {
        using var cmd = c.CreateCommand();
        cmd.Parameters.AddWithValue("$n", table);
        cmd.CommandText = "SELECT substr(name, 1, 64) FROM pragma_table_info($n) LIMIT 256";
        using var r = cmd.ExecuteReader();
        var all = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (r.Read()) if (!r.IsDBNull(0)) all.Add(r.GetString(0));
        return all;
    }

    /// <summary>What a table lacks of the known form; null when it has everything.</summary>
    private static string? Missing(SqliteConnection c, string table, params string[] columns)
    {
        var there = Columns(c, table);
        if (there.Count == 0) return $"tabela „{table}” lipsește: baza nu are forma cunoscută";
        var none = columns.Where(x => !there.Contains(x)).ToList();
        return none.Count == 0 ? null : $"tabela „{table}” nu are {(none.Count == 1 ? "coloana" : "coloanele")} {string.Join(", ", none)}: baza nu are forma cunoscută";
    }

    private static void NotRead(ParseResult result, string table, string reason, string impact) =>
        result.Gaps.Add(new EvidenceGap(table, EvidenceStatus.Failed, reason, impact, $"Fișierul {DatabaseFileName}, cu o unealtă dedicată; cheia ConsentStore din registru ține ultima folosire", "Posibil"));

    private static Dictionary<long, string> CapabilityIds(SqliteConnection c)
    {
        using var cmd = c.CreateCommand();
        var marks = Known.Keys.Select((k, i) => { cmd.Parameters.AddWithValue("$c" + i, k.ToLowerInvariant()); return "$c" + i; }).ToList();
        cmd.CommandText = $"SELECT ID, substr(StringValue, 1, 64) FROM Capabilities WHERE typeof(ID) = 'integer' AND lower(substr(StringValue, 1, 64)) IN ({string.Join(", ", marks)}) LIMIT {MaxNameIds}";
        using var r = cmd.ExecuteReader();
        var ids = new Dictionary<long, string>();
        while (r.Read()) ids[r.GetInt64(0)] = r.GetString(1);
        return ids;
    }

    private void ReadTable(SqliteConnection c, string table, string nameColumn, string names, Dictionary<long, string> ids, EvidenceItem item, IEventSink sink, ParseResult result, CancellationToken ct)
    {
        if ((EvidenceSqlite.Refusal(c, table, byRowid: true) ?? Missing(c, table, "ID", "LastUsedTimeStart", "LastUsedTimeStop", "Capability", nameColumn, "UserSid", "AccessBlocked")) is { } refused)
        {
            result.MalformedRecords++;
            NotRead(result, table, refused, table == "PackagedUsageHistory" ? "Folosirile de către aplicațiile din Magazin lipsesc" : "Folosirile de către programele obișnuite lipsesc");
            return;
        }
        if (ids.Count == 0) return;   // no program used any of them in the days kept
        var columns = Columns(c, table);
        // a name is taken only from a real table of (ID, StringValue); without it the program or the account is „necunoscut”, never guessed
        string Name(string lookup, string column) => columns.Contains(column) && EvidenceSqlite.Refusal(c, lookup) is null && Missing(c, lookup, "ID", "StringValue") is null
            ? $"(SELECT {EvidenceSqlite.TextSql("StringValue")} FROM {lookup} WHERE ID = h.{column} LIMIT 1)" : "NULL";
        string where = $"WHERE h.Capability IN ({string.Join(", ", ids.Keys.Select(k => k.ToString(CultureInfo.InvariantCulture)))})";
        int badTimes = 0;
        EvidenceSqlite.ReadRows(c,
            $"SELECT h.rowid, {EvidenceSqlite.NumberSql("h.LastUsedTimeStart")}, {EvidenceSqlite.NumberSql("h.LastUsedTimeStop")}, h.Capability, CASE typeof(h.AccessBlocked) WHEN 'integer' THEN h.AccessBlocked WHEN 'null' THEN NULL ELSE '?' END, " +
            $"{Name(names, nameColumn)}, {Name("Users", "UserSid")}, {Name("AppNames", "AppName")}, {Name("ServiceNames", "ServiceName")} FROM {table} h {where} ORDER BY h.rowid DESC",
            $"SELECT count(*) FROM {table} h {where}", DatabaseFileName, "folosire", "folosiri", _maxRows,
            r => Event(r, table, ids[r.GetInt64(3)], item, ref badTimes), sink, result, ct);
        if (badTimes > 0)
            result.Gaps.Add(new EvidenceGap(DatabaseFileName, EvidenceStatus.Partial, $"{RoText.Count(badTimes, "folosire are", "folosiri au")} în bază o oră care nu poate fi reală (în afara calendarului, dinaintea anului {CapabilityUse.MinYear} sau din viitor)",
                "Ora aceea nu este folosită; numărul scris în bază este păstrat în rând", "", "Nu"));
    }

    // ---- a row ----

    /// <summary>The time in a column, and the number written when it is not 0. A value that is not a number, or not a time that can be real, is unknown and is told.</summary>
    private static (Timestamp Time, bool Bad, string Written) TimeOf(SqliteDataReader r, int column, string name)
    {
        if (r.IsDBNull(column)) return (Timestamp.Unknown(), false, "");
        if (r.GetValue(column) is not long ft) return (Timestamp.Unknown("?"), true, "?");
        if (ft == 0) return (Timestamp.Unknown(), false, "");
        var written = ft.ToString(CultureInfo.InvariantCulture);
        var t = Timestamp.FromFileTime(ft, $"FILETIME din {name} (UTC)");
        return t.Utc is { } utc && utc.Year >= CapabilityUse.MinYear && utc <= DateTimeOffset.UtcNow.AddDays(1) ? (t, false, written) : (Timestamp.Unknown(written), true, written);
    }

    private static TimelineEvent Event(SqliteDataReader r, string table, string capability, EvidenceItem item, ref int badTimes)
    {
        var known = Known[capability];
        object refusal = r.IsDBNull(4) ? 0L : r.GetValue(4);
        // only 1 is a refusal; a value that Windows does not write there says neither that the program used the device nor that it was refused
        bool packaged = table == "PackagedUsageHistory", blocked = refusal is 1L, unread = refusal is not (0L or 1L);
        var (start, startBad, startWritten) = TimeOf(r, 1, "LastUsedTimeStart");
        var (stop, stopBad, stopWritten) = TimeOf(r, 2, "LastUsedTimeStop");
        if (startBad || stopBad) badTimes++;
        string Clean(int column) => r.IsDBNull(column) ? "" : DefenderDetectionHistoryParser.Safe(EvidenceSqlite.Text(r, column));
        string name = Clean(5), sid = Clean(6), app = Clean(7), service = Clean(8);
        var program = name.Length == 0 ? "un program al cărui nume nu este în bază" : packaged ? name : WinPath.GetFileName(name) is { Length: > 0 } n ? n : name;
        var who = (packaged && name.Length > 0 ? "aplicația " : "") + program + (service.Length > 0 ? $" (serviciul {service})" : "");
        var account = sid switch
        {
            "" => "contul nu este scris în bază",
            "S-1-5-18" or "S-1-5-19" or "S-1-5-20" => $"un cont al sistemului ({sid})",
            _ => $"contul {sid}",
        };
        var time = start.IsKnown ? start : stop.IsKnown ? stop : startBad ? start : stop;
        string said;
        if (blocked)
            // the published notes say that a refused request has no start; the hour is the one the row has
            said = $"Windows a refuzat o cerere: {who} a cerut {known.Asked}, {account}, {(time.IsKnown ? CaseClock.At(time.Utc) : "fără o oră care să poată fi citită")}. Un refuz nu este o folosire.";
        else
        {
            string When()
            {
                if (start.Utc is not { } from) return stop.Utc is { } only ? $"până la {CaseClock.At(only)}, fără o oră de pornire care să poată fi citită" : "fără ore care să poată fi citite";
                var begun = $"de la {CaseClock.At(from)}";
                if (stop.Utc is not { } to) return begun + (stopBad ? ", fără o oră de oprire care să poată fi citită" : ", fără oprire notată (era în folosire la copierea bazei sau programul se oprise brusc)");
                if (to < from) return begun + $", cu o oră de oprire dinaintea pornirii ({CaseClock.At(to)}), deci cel puțin una dintre ore nu este reală";
                long minutes = (long)Math.Round((to - from).TotalMinutes);
                return begun + $" până la {CaseClock.At(to)} ({((to - from).TotalMinutes < 1 ? "sub un minut" : RoText.Count(minutes, "minut", "minute"))})";
            }
            var used = !unread ? known.Used : known.Used + (known.Used.EndsWith('ă') ? " sau numai cerută" : " sau numai cerut");
            said = $"{used} de {who}, {account}, {When()}{(unread ? "; valoarea care spune dacă Windows a refuzat cererea (AccessBlocked) nu poate fi citită" : "")}. Arată programul, {known.NotSaid}.";
        }
        var e = new TimelineEvent
        {
            Time = time, TimeSemantics = blocked ? "cerere refuzată, notată de Windows" : unread ? "o folosire sau numai o cerere, notată de Windows" : start.IsKnown ? "începutul unei folosiri, notat de Windows" : "sfârșitul unei folosiri, notat de Windows",
            Source = known.Device.Length > 0 ? CapabilityUse.EventSource : OtherSource, EvidenceId = item.EvidenceId, Path = packaged ? "" : name, Process = name.Length == 0 ? "" : program,
            Summary = said, TemporalType = TemporalType.Historical, Classification = Classification.Direct, Confidence = Confidence.High,
            Locator = $"{table}.rowid={r.GetInt64(0).ToString(CultureInfo.InvariantCulture)}",
            Fields = new(StringComparer.OrdinalIgnoreCase)
            {
                [CapabilityUse.HistoryField] = capability, ["Program"] = name, ["Sid"] = sid, ["AppName"] = app, ["ServiceName"] = service, ["AccessBlocked"] = blocked ? "true" : unread ? "?" : "false",
                ["StartWritten"] = startWritten, ["StopWritten"] = stopWritten, ["StopUtc"] = stop.UtcIso,
            },
        };
        // the rule about cameras and microphones counts uses by this field: a refused request is not one; a row that does not say it stays in the rule
        if (known.Device.Length > 0 && !blocked) e.Fields[CapabilityUse.DeviceField] = known.Device;
        return e;
    }
}
