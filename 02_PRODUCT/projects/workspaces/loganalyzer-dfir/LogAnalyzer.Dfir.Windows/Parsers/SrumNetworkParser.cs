using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;
using LogAnalyzer.Dfir.Windows.Native;

namespace LogAnalyzer.Dfir.Windows.Parsers;

/// <summary>
/// SRUM Network Data Usage ({973F5D5C-…}) per application, per hour, with bytes sent/received, and Application Resource Usage ({D10CA2FE-…}) summed per application, account and day
/// (<see cref="SrumResourceUse"/>).
/// Works on a temporary working copy because attaching an ESE database writes beside it.
/// A SRUM row's timestamp is the end of an aggregation interval (≈1 h), not the moment of transfer.
/// </summary>
public sealed class SrumNetworkParser : EvidenceParserBase
{
    public const string NetworkTable = "{973F5D5C-1D90-4944-BE8E-24B94231A174}";
    public override ParserDescriptor Descriptor { get; } = new()
    {
        ParserId = "SrumNetworkParser", Version = "1.1", Artifact = "SRUM — utilizarea rețelei, a procesorului și a discului per aplicație (SRUDB.dat)",
        SourceTypes = ["srum"], FileNames = ["SRUDB.dat"], Fingerprints = ["ese"],
        SupportedOs = "Windows (deschide baza ESE prin esent.dll, pe o copie de lucru)",
        FormatVersions = ["ESE, tabela Network Data Usage {973F5D5C-1D90-4944-BE8E-24B94231A174}", $"ESE, tabela Application Resource Usage {SrumResourceUse.Table}"],
        Limitations =
        [
            "Se citesc tabelele Network Data Usage (octeți per aplicație și interfață), Network Connectivity (durata conectării per interfață) și Application Resource Usage (octeți citiți și scriși pe disc per aplicație); celelalte tabele SRUM nu sunt citite.",
            "Application Resource Usage intră în cronologie adunată: un rând pentru fiecare program, cont și zi (UTC), cu numărul de ore; o oră este socotită în ziua în care a început; nu spune ce fișiere au fost citite sau scrise și nici când a pornit programul.",
            "Prim-planul și fundalul sunt împărțirea făcută de Windows și nu arată singure că o persoană a folosit programul; pe unele servere (2019, 2022) contoarele de octeți sunt toate 0.",
            "Ora unui rând este sfârșitul intervalului de agregare (aproximativ 1 h), nu momentul transferului.",
            $"Un rând cu o dată imposibilă (dinaintea anului {SrumDates.MinYear}, când SRUM nu exista, sau cu peste o zi după colectare și după analiză) nu este folosit; raportul spune câte sunt și ce date au.",
            "O bază „murdară” fără jurnalele ESE poate pierde ultimele înregistrări.",
            "O bază fără tabela Network Data Usage (de exemplu cea de pe Windows Server 2025) este raportată ca lacună cu motiv, nu ca eșec.",
        ],
        Status = ParserMaturity.Validated,
        Validation = "CorpusRegressionTests (srum), InvestigationTests pe corpusul VendorAgent; tabela Application Resource Usage: numai însumarea, pe date sintetice (SrumResourceUseTests)",
    };

    public sealed record SrumNetRow(DateTime TimestampUtc, int AppId, string App, int UserId, string User, long InterfaceLuid, long BytesSent, long BytesRecvd);

    /// <summary>One row of the Network Connectivity table: how long (seconds) an interface was connected to a profile in the interval ending at <see cref="TimestampUtc"/>.</summary>
    /// <param name="ConnectStartUtc">When the connection began, if the time written can be true (<see cref="SrumDates.CanBe"/>).</param>
    /// <param name="ConnectStartWritten">That time as it is written (FILETIME); 0 = none.</param>
    public sealed record SrumConnRow(DateTime TimestampUtc, long InterfaceLuid, int L2ProfileId, int ConnectedSeconds, DateTime? ConnectStartUtc, long ConnectStartWritten = 0);

    public const string ConnectivityTable = "{DD6636C4-8929-4683-974E-22C046A43763}";

    public static IEnumerable<SrumNetRow> Read(string srudbPath, CancellationToken ct = default) => ReadAll(srudbPath, ct).Network;

    /// <summary>Set when the working copy was a "dirty shutdown" database recovered with the collected ESE logs; "" when it opened as copied.</summary>
    [ThreadStatic] private static string? _lastRecovery;

    /// <summary>Both SRUM network tables. <c>ConnectivityError</c> is "" when the Network Connectivity table was read, else why not (the usage rows are still returned).</summary>
    public static (List<SrumNetRow> Network, List<SrumConnRow> Connectivity, string ConnectivityError) ReadAll(string srudbPath, CancellationToken ct = default)
    {
        var (net, conn, connError, _, _) = ReadAllWithTables(srudbPath, ct);
        return (net, conn, connError);
    }

    /// <summary>
    /// As <see cref="ReadAll"/>, plus <c>NetworkError</c>: "" when the Network Data Usage table was read, else why it is absent
    /// (JET -1305, the table does not exist in this database: lab 2026-11-16, a Windows Server 2025 SRUDB.dat has no such table).
    /// Any other error opening it still fails the read. <c>Dates</c>: the rows of the two network tables whose date cannot be true for a file collected at <paramref name="collectedUtc"/> and read now; they are not
    /// among the rows returned. The database is evidence that anyone could have written: such a row is left out and counted, it does not lose the rest of the table.
    /// </summary>
    internal static (List<SrumNetRow> Network, List<SrumConnRow> Connectivity, string ConnectivityError, string NetworkError, SrumDates Dates) ReadAllWithTables(string srudbPath, CancellationToken ct = default, SrumResourceUse? resources = null, DateTimeOffset collectedUtc = default)
    {
        var conn = new List<SrumConnRow>();
        string connError = "";
        var dates = new SrumDates(collectedUtc);
        _lastRecovery = "";
        var (rows, netError) = ReadCore(srudbPath, ct, dates, (db, names) =>
        {
            if (resources is not null) SrumResourceTable.Read(db, names, resources, ct);
            try
            {
                using var t = db.OpenTable(ConnectivityTable);
                uint cTs = t.Column("TimeStamp"), cIf = t.Column("InterfaceLuid"), cProf = t.Column("L2ProfileId"), cConn = t.Column("ConnectedTime"), cStart = t.Column("ConnectStartTime");
                foreach (var r in t.Rows())
                {
                    ct.ThrowIfCancellationRequested();
                    if (dates.Of(r.Double(cTs)) is not { } at) continue;
                    long written = r.Int64(cStart) ?? 0;
                    conn.Add(new SrumConnRow(at, r.Int64(cIf) ?? 0, r.Int32(cProf) ?? -1, r.Int32(cConn) ?? 0, StartOf(written, dates), written));
                }
            }
            catch (InvalidOperationException ex) { connError = ex.Message; }
        });
        return (rows, conn, connError, netError, dates);
    }

    internal static DateTime? StartOf(long fileTime, SrumDates dates) =>
        fileTime > 0 && fileTime < DateTime.MaxValue.ToFileTimeUtc() && DateTime.FromFileTimeUtc(fileTime) is var start && dates.CanBe(start) ? start : null;

    /// <summary>The gap of <see cref="UndatedGap"/>, by which the rules learn that rows were left out (<see cref="LogAnalyzer.Dfir.Analysis.Wp14Input.SrumLeftOut"/>).</summary>
    internal const string UndatedArtifact = "SRUM (date imposibile)";

    /// <summary>What is said when rows of the network tables were left out for their date: how many and with what kind of date. Null when none was.</summary>
    internal static EvidenceGap? UndatedGap(SrumDates dates) => dates.Refused == 0 ? null : new(UndatedArtifact, EvidenceStatus.Partial,
        $"{LogAnalyzer.Dfir.Language.RoText.Count(dates.Refused, "rând", "rânduri")} din tabelele de rețea {(dates.Refused == 1 ? "are o dată imposibilă și nu a fost folosit" : "au o dată imposibilă și nu au fost folosite")}: {dates.Kinds}",
        "Volumul de date trimis sau primit și durata conectărilor pot fi mai mari decât arată aplicația; dacă ceasul stației a fost greșit, rândurile pot arăta trafic real, dar din altă zi; dacă era dat înapoi la colectare, datele lor pot fi cele bune",
        "fișierul SRUDB.dat din caz, citit cu alt instrument, sau o altă copie SRUDB.dat a aceleiași stații", "Posibil");

    /// <summary>True only for "the table does not exist" (JET_errObjectNotFound, -1305), as <see cref="EseReadOnlyDatabase.OpenTable"/> words it.</summary>
    internal static bool IsTableMissing(InvalidOperationException ex) =>
        ex.Message.StartsWith("JetOpenTable ", StringComparison.Ordinal) && ex.Message.Contains("(JET error -1305)", StringComparison.Ordinal);

    private static (List<SrumNetRow> Rows, string NetworkError) ReadCore(string srudbPath, CancellationToken ct, SrumDates dates, Action<EseReadOnlyDatabase, IReadOnlyDictionary<int, string>> extra)
    {
        var work = LogAnalyzer.Dfir.IO.WorkFolders.NewWorkDirectory(srudbPath, "srum");   // security audit #14: never %TEMP%
        try
        {
            var copy = Path.Combine(work, "SRUDB.dat");
            File.Copy(srudbPath, copy);
            File.SetAttributes(copy, FileAttributes.Normal);
            var rows = new List<SrumNetRow>();
            string netError = "";
            using (var db = OpenOrRecover(copy, Path.GetDirectoryName(Path.GetFullPath(srudbPath))!, work, ct))
            {
                var idmap = new Dictionary<int, string>();
                using (var t = db.OpenTable("SruDbIdMapTable"))
                {
                    uint cType = t.Column("IdType"), cIdx = t.Column("IdIndex"), cBlob = t.Column("IdBlob");
                    foreach (var r in t.Rows())
                    {
                        if (r.Int32(cIdx) is not int idx) continue;
                        var blob = r.Bytes(cBlob);
                        idmap[idx] = blob is null ? "" : r.Byte(cType) == 3 ? SidToString(blob) : System.Text.Encoding.Unicode.GetString(blob).TrimEnd('\0');
                    }
                }
                EseReadOnlyDatabase.Table? netTable = null;
                try { netTable = db.OpenTable(NetworkTable); }
                catch (InvalidOperationException ex) when (IsTableMissing(ex)) { netError = ex.Message; }
                if (netTable is not null)
                using (var t = netTable)
                {
                    uint cTs = t.Column("TimeStamp"), cApp = t.Column("AppId"), cUser = t.Column("UserId"), cIf = t.Column("InterfaceLuid"),
                         cSent = t.Column("BytesSent"), cRecv = t.Column("BytesRecvd");
                    foreach (var r in t.Rows())
                    {
                        ct.ThrowIfCancellationRequested();
                        if (dates.Of(r.Double(cTs)) is not { } at) continue;
                        int app = r.Int32(cApp) ?? -1, user = r.Int32(cUser) ?? -1;
                        rows.Add(new SrumNetRow(at, app, idmap.GetValueOrDefault(app, ""),
                                                user, idmap.GetValueOrDefault(user, ""), r.Int64(cIf) ?? 0, r.Int64(cSent) ?? 0, r.Int64(cRecv) ?? 0));
                    }
                }
                extra(db, idmap);
            }
            return (rows, netError);
        }
        finally
        {
            // esent may hold its files for a moment after detach: one short retry before giving up.
            if (!LogAnalyzer.Dfir.IO.WorkFolders.TryDelete(work)) { Thread.Sleep(200); LogAnalyzer.Dfir.IO.WorkFolders.TryDelete(work); }
        }
    }

    /// <summary>
    /// Opens the working copy; a "dirty shutdown" database (JET -550, the snapshot caught SRUM mid-write) is recovered first with the ESE logs
    /// collected beside it: only the srum_log items of the case evidence index whose SHA-256 still matches (review 2026-11-05: an unchecked
    /// planted .log would have changed the recovered rows), copied into the working folder and replayed there by esentutl /r with every path
    /// (logs, system files, database) pointing to that folder, so nothing outside it is touched. Outside a case there is no index: no recovery.
    /// </summary>
    private static EseReadOnlyDatabase OpenOrRecover(string copy, string evidenceDir, string work, CancellationToken ct)
    {
        try { return new EseReadOnlyDatabase(copy); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("JET error -550", StringComparison.Ordinal))
        {
            var (logs, problem) = VerifiedSrumLogs(evidenceDir, ct);
            if (problem.Length > 0 || logs.Count == 0)
                throw new InvalidOperationException(ex.Message + " Baza SRUM copiată este „murdară” și nu poate fi recuperată: " +
                    (problem.Length > 0 ? problem : "jurnalele ESE nu au fost colectate lângă ea."));
            foreach (var l in logs)
            {
                var d = Path.Combine(work, Path.GetFileName(l.Path));
                File.Copy(l.Path, d, overwrite: true);
                File.SetAttributes(d, FileAttributes.Normal);
                // review round 2 LOW-3: the copy that is replayed is the one checked (no window between the hash and the copy)
                using var fs = new FileStream(d, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (!Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(fs)).Equals(l.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(ex.Message + $" Baza SRUM copiată este „murdară” și nu poate fi recuperată: jurnalul {l.EvidenceId} s-a schimbat în timpul copierii.");
            }
            var run = LogAnalyzer.Dfir.Windows.Acquisition.ToolRunner.Run(LogAnalyzer.Dfir.Windows.Acquisition.ToolRunner.System32("esentutl.exe"),
                ["/r", "SRU", "/l", work, "/s", work, "/d", work, "/i", "/o"], work, "esentutl_srum_recovery", TimeSpan.FromMinutes(5), ct);
            try
            {
                var db = new EseReadOnlyDatabase(copy);
                _lastRecovery = $"baza SRUM copiată era „murdară” (JET -550); recuperată pe copia de lucru cu jurnalele ESE {string.Join(", ", logs.Select(l => l.EvidenceId))} " +
                                $"(amprente verificate; esentutl /r, cod {run.ExitCode}); originalul din caz nu a fost modificat";
                return db;
            }
            catch (InvalidOperationException again)
            {
                throw new InvalidOperationException($"{again.Message} Recuperarea cu jurnalele ESE colectate (esentutl /r, cod {run.ExitCode}) nu a reușit: probabil lipsesc generațiile de jurnal cerute de bază.");
            }
        }
    }

    /// <summary>The srum_log items of the case that sit beside the database and still have their acquisition hash; a changed one stops the recovery.</summary>
    internal static (List<(string Path, string EvidenceId, string Sha256)> Logs, string Problem) VerifiedSrumLogs(string evidenceDir, CancellationToken ct)
    {
        var logs = new List<(string, string, string)>();
        if (LogAnalyzer.Dfir.IO.WorkFolders.CaseRootOf(Path.Combine(evidenceDir, "SRUDB.dat")) is not { } root) return (logs, "copia nu este într-un caz, deci jurnalele nu pot fi verificate.");
        var index = Path.Combine(root, "Evidence", "evidence_index.jsonl");
        if (!File.Exists(index)) return (logs, "indexul probelor cazului lipsește.");
        var dir = Path.GetFullPath(evidenceDir).TrimEnd(Path.DirectorySeparatorChar);
        foreach (var e in LogAnalyzer.Dfir.IO.Json.ReadLines<EvidenceItem>(index).Where(e => e.SourceType == LogAnalyzer.Dfir.Windows.Acquisition.SrumCollector.SrumLogSourceType))
        {
            ct.ThrowIfCancellationRequested();
            string full;
            try { full = Path.GetFullPath(Path.Combine(root, e.StoredPath)); }
            catch (Exception pex) when (pex is ArgumentException or NotSupportedException or PathTooLongException) { continue; }
            if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;   // never outside the case
            if (!string.Equals(Path.GetDirectoryName(full), dir, StringComparison.OrdinalIgnoreCase)) continue;
            if (!File.Exists(full)) return (logs, $"jurnalul {e.EvidenceId} lipsește din caz.");
            string sha;
            using (var fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read)) sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(fs));
            if (!sha.Equals(e.Sha256, StringComparison.OrdinalIgnoreCase)) return (logs, $"jurnalul {e.EvidenceId} ({Path.GetFileName(full)}) a fost modificat după colectare (SHA-256 diferit).");
            logs.Add((full, e.EvidenceId, sha));
        }
        return (logs, "");
    }

    /// <summary>The gap for a SRUDB.dat that has no Network Data Usage table: the data never existed in this database, so no other copy of it helps.</summary>
    internal static EvidenceGap NetworkTableMissingGap(string why) =>
        new("SRUM Network Data Usage", EvidenceStatus.Partial,
            $"sursă lipsă: tabela SRUM Network Data Usage {NetworkTable} nu există în această bază ({why}); așa arată, de exemplu, o bază SRUM de pe Windows Server 2025",
            "Volumul de date trimis/primit per aplicație nu se poate lua din SRUM pentru această stație",
            "jurnalele firewall-ului, ale proxy-ului sau ale echipamentelor de rețea pentru aceeași perioadă", "Nu");

    /// <summary>
    /// The gap of a recovered database. When the notes of the item say the set is of different moments (remote package, step 3), the gap says so and the
    /// missing records become likely, not only possible: the logs replayed are not those of the moment the database was copied. When the collector of this station
    /// took the set from one shadow copy (<paramref name="oneMoment"/>), nothing is missing: it is only a note.
    /// </summary>
    internal static EvidenceGap RecoveryGap(string recovered, string itemNotes, bool oneMoment = false)
    {
        if (oneMoment)
            return new EvidenceGap("SRUM (recuperare)", EvidenceStatus.Success, recovered + "; " + LogAnalyzer.Dfir.Windows.Acquisition.SrumCollector.OneMomentNote + ", deci nu lipsește nimic din ce era scris atunci pe disc", "", "", "");
        const string better = "o copie SRUDB.dat cu oprire curată sau un set luat dintr-o singură copie de umbră";
        if (itemNotes.Contains(LogAnalyzer.Dfir.Windows.Acquisition.RemoteCollection.SrumMixedMomentNote, StringComparison.Ordinal))
            return new EvidenceGap("SRUM (recuperare)", EvidenceStatus.Partial,
                recovered + "; jurnalele ESE folosite NU sunt din același moment cu baza (" + LogAnalyzer.Dfir.Windows.Acquisition.RemoteCollection.SrumMixedMomentNote + ")",
                "Înregistrările necomise la momentul copierii bazei pot lipsi sau pot fi incomplete: jurnalele copiate sunt din alt moment", better, "Probabil");
        if (itemNotes.Contains(LogAnalyzer.Dfir.Windows.Acquisition.SrumCollector.MixedMomentNote, StringComparison.Ordinal))
            return new EvidenceGap("SRUM (recuperare)", EvidenceStatus.Partial, recovered + "; " + LogAnalyzer.Dfir.Windows.Acquisition.SrumCollector.MixedMomentNote,
                "Înregistrările necomise la momentul copierii bazei pot lipsi sau pot fi incomplete: jurnalele copiate sunt din alt moment", better, "Probabil");
        if (itemNotes.Contains(LogAnalyzer.Dfir.Windows.Acquisition.RemoteCollection.SrumUnprovenMomentNote, StringComparison.Ordinal))
            return new EvidenceGap("SRUM (recuperare)", EvidenceStatus.Partial,
                recovered + "; nu este dovedit că jurnalele ESE folosite sunt din același moment cu baza (" + LogAnalyzer.Dfir.Windows.Acquisition.RemoteCollection.SrumUnprovenMomentNote + ")",
                "Înregistrările necomise la momentul copierii pot lipsi dacă jurnalele copiate nu sunt din același moment cu baza", better, "Posibil");
        return new EvidenceGap("SRUM (recuperare)", EvidenceStatus.Partial, recovered,
                "Înregistrările necomise la momentul copierii pot lipsi dacă jurnalele copiate nu le conțin", "o copie SRUDB.dat cu oprire curată", "Posibil");
    }

    protected override void ParseCore(EvidenceItem item, string fullPath, IEventSink sink, ParseResult result, CancellationToken ct)
    {
        var resources = new SrumResourceUse(item.AcquiredAtUtc);
        var (network, connectivity, connError, netError, dates) = ReadAllWithTables(fullPath, ct, resources, item.AcquiredAtUtc);
        result.MalformedRecords += (int)Math.Min(dates.Refused, int.MaxValue);
        if (UndatedGap(dates) is { } leftOut) result.Gaps.Add(leftOut);
        if (netError.Length > 0) result.Gaps.Add(NetworkTableMissingGap(netError));
        if (_lastRecovery is { Length: > 0 } recovered)
            result.Gaps.Add(RecoveryGap(recovered, item.Notes ?? "", LogAnalyzer.Dfir.Windows.Acquisition.SrumCollector.FromOneMoment(item)));
        foreach (var c in connectivity)
        {
            sink.Add(new TimelineEvent
            {
                Time = Timestamp.FromUtc(c.TimestampUtc, c.TimestampUtc.ToString("o"), "SRUM OLE date (interval end)"),
                Source = "SRUM", EvidenceId = item.EvidenceId, Provider = "SRUM Network Connectivity",
                Summary = $"SRUM: interfața {c.InterfaceLuid} conectată {c.ConnectedSeconds} s la profilul L2 {c.L2ProfileId} în intervalul care se încheie la această oră",
                TimeSemantics = "SRUM interval end (~1h aggregate)", TemporalType = TemporalType.Historical, Classification = Classification.Direct, Confidence = Confidence.Medium,
                Locator = $"{ConnectivityTable}/InterfaceLuid={c.InterfaceLuid}/ts={c.TimestampUtc:o}",
                Fields =
                {
                    ["InterfaceLuid"] = c.InterfaceLuid.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["L2ProfileId"] = c.L2ProfileId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["ConnectedTime"] = c.ConnectedSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["ConnectStartTime"] = c.ConnectStartUtc is { } s ? s.ToString("o") : c.ConnectStartWritten == 0 ? "" : $"dată imposibilă (scris: {c.ConnectStartWritten.ToString(System.Globalization.CultureInfo.InvariantCulture)})",
                },
            });
            result.Records++;
        }
        if (connError.Length > 0)
            result.Gaps.Add(new EvidenceGap("SRUM Network Connectivity", EvidenceStatus.Partial,
                $"sursă lipsă: tabela SRUM Network Connectivity {ConnectivityTable}, de ce lipsește: {connError}",
                "Durata conectărilor nu se poate lua din SRUM", "o copie SRUDB.dat completă (cu jurnalele ESE), luată cu esentutl /vss ca administrator", "Posibil"));
        foreach (var row in network)
        {
            var app = string.IsNullOrEmpty(row.App) ? $"(unresolved AppId {row.AppId})" : row.App;
            var program = SrumResourceUse.ProgramOf(app).Name;   // „!!svchost.exe!2054/02/06:15:19:25!…” is not a path: its end is not a name
            sink.Add(new TimelineEvent
            {
                Time = Timestamp.FromUtc(row.TimestampUtc, row.TimestampUtc.ToString("o"), "SRUM OLE date (interval end)"),
                Source = "SRUM",
                EvidenceId = item.EvidenceId,
                Provider = "SRUM Network Data Usage",
                User = row.User,
                Process = program,
                Path = app,
                Summary = $"SRUM: {program} a trimis {LogAnalyzer.Dfir.Language.RoText.Number(row.BytesSent)} B și a primit {LogAnalyzer.Dfir.Language.RoText.Number(row.BytesRecvd)} B în intervalul încheiat la această oră",
                TimeSemantics = "SRUM interval end (~1h aggregate)",
                TemporalType = TemporalType.Historical,
                Classification = Classification.Direct,
                Confidence = Confidence.Medium,
                Locator = $"{NetworkTable}/AppId={row.AppId}/ts={row.TimestampUtc:o}",
                Fields =
                {
                    ["AppId"] = row.AppId.ToString(),
                    ["UserId"] = row.UserId.ToString(),
                    ["InterfaceLuid"] = row.InterfaceLuid.ToString(),
                    ["BytesSent"] = row.BytesSent.ToString(),
                    ["BytesRecvd"] = row.BytesRecvd.ToString(),
                },
            });
            result.Records++;
        }
        resources.Emit(item, sink, result, ct);
    }

    private static string SidToString(byte[] b)
    {
        if (b.Length < 8) return Convert.ToHexString(b);
        int count = b[1];
        long authority = 0;
        for (int i = 2; i < 8; i++) authority = (authority << 8) | b[i];
        var sb = new System.Text.StringBuilder($"S-{b[0]}-{authority}");
        for (int i = 0; i < count && 8 + 4 * i + 4 <= b.Length; i++) sb.Append('-').Append(BitConverter.ToUInt32(b, 8 + 4 * i));
        return sb.ToString();
    }
}
