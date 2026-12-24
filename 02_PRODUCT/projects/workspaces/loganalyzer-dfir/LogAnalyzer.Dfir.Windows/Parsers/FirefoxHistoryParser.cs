using System.Globalization;
using System.Text.Json;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;
using Microsoft.Data.Sqlite;

namespace LogAnalyzer.Dfir.Windows.Parsers;

/// <summary>
/// Firefox places.sqlite: page visits (moz_historyvisits + moz_places) and downloads (moz_annos
/// downloads/destinationFileURI and downloads/metaData). Read from a working copy inside the case, like the Chromium parser.
/// </summary>
public sealed class FirefoxHistoryParser : EvidenceParserBase
{
    private readonly int _maxRows;

    public FirefoxHistoryParser() : this(EvidenceSqlite.MaxRows) { }

    /// <summary>Internal for the tests: a smaller limit than <see cref="EvidenceSqlite.MaxRows"/>.</summary>
    internal FirefoxHistoryParser(int maxRows) => _maxRows = Math.Min(maxRows, EvidenceSqlite.MaxRows);

    public override ParserDescriptor Descriptor { get; } = new()
    {
        ParserId = "FirefoxHistoryParser", Version = "1.0", Artifact = "Istoric Firefox (places.sqlite) — vizite și descărcări",
        SourceTypes = ["firefox_places"], FileNames = ["places.sqlite"], Fingerprints = ["sqlite"],
        SupportedOs = "Oricare (SQLite pe o copie de lucru)",
        FormatVersions = ["places.sqlite cu moz_places, moz_historyvisits, moz_annos (Firefox 57 și ulterior)"],
        Limitations =
        [
            "Jurnalul (places.sqlite-wal / -journal) se folosește doar dacă a fost copiat lângă bază. Un jurnal care numește alt fișier rămâne numai ca probă.",
            $"Se citesc cel mult ultimele {EvidenceSqlite.MaxRows} de vizite și ultimele {EvidenceSqlite.MaxRows} de descărcări dintr-un fișier; un gol spune câte au rămas necitite.",
            $"Din fiecare adresă, titlu sau cale se citesc cel mult {EvidenceSqlite.MaxTextChars} de caractere; ce a fost scurtat se termină cu „{EvidenceSqlite.CutMark}”.",
            "Descărcările se iau din moz_annos; cele șterse din bibliotecă nu mai apar.",
            "Înregistrările șterse (spațiu liber SQLite) nu sunt recuperate.",
        ],
        Status = ParserMaturity.Validated,
        Validation = "FirefoxHistoryParserTests: places.sqlite real comparat cu o citire independentă prin modulul sqlite3 din Python (toate vizitele și descărcările) și bază sintetică",
    };

    protected override void ParseCore(EvidenceItem item, string fullPath, IEventSink sink, ParseResult result, CancellationToken ct)
    {
        // Security audit #14: the working copy lives in <case>\Work (or the per-user work folder outside a case), never in %TEMP%; removed in finally.
        var work = LogAnalyzer.Dfir.IO.WorkFolders.NewWorkDirectory(fullPath, "sqlite");
        try
        {
            var copy = EvidenceSqlite.WorkingCopy(fullPath, work, "places.sqlite", result);
            using var c = EvidenceSqlite.Open(copy, ct: ct);
            var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table'";
                using var r = cmd.ExecuteReader();
                while (r.Read()) tables.Add(r.GetString(0));
            }
            if ((EvidenceSqlite.Refusal(c, "moz_places") ?? EvidenceSqlite.Refusal(c, "moz_historyvisits", byRowid: true)) is { } refused)
            {
                result.Status = EvidenceStatus.Failed;
                result.Error = $"Istoricul nu a fost citit: {refused}.";
                result.Gaps.Add(new EvidenceGap("places.sqlite", EvidenceStatus.Failed, refused, "Vizitele și descărcările din acest fișier nu au fost citite", "Fișierul places.sqlite original, verificat cu o unealtă dedicată", "Posibil"));
                return;
            }
            if (!tables.Contains("moz_places") || !tables.Contains("moz_historyvisits"))
                throw new InvalidDataException("Baza nu are moz_places/moz_historyvisits: nu este un places.sqlite Firefox.");

            EvidenceSqlite.ReadRows(c,
                $"SELECT v.id, v.visit_date, (SELECT {EvidenceSqlite.TextSql("url")} FROM moz_places WHERE id = v.place_id), (SELECT {EvidenceSqlite.TextSql("title")} FROM moz_places WHERE id = v.place_id), " +
                "v.visit_type, v.from_visit FROM moz_historyvisits v ORDER BY v.rowid DESC",
                "SELECT count(*) FROM moz_historyvisits", "places.sqlite", "vizită", "vizite", _maxRows, r =>
                {
                    var url = EvidenceSqlite.Text(r, 2);
                    return new TimelineEvent
                    {
                        Time = UnixMicros(r.IsDBNull(1) ? 0 : r.GetInt64(1), "visit_date"), TimeSemantics = "page visit (moz_historyvisits.visit_date)",
                        Source = "BrowserVisit", EvidenceId = item.EvidenceId, Dns = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : "",
                        Summary = $"Vizită Firefox: {url}", TemporalType = TemporalType.Historical,
                        Classification = Classification.Direct, Confidence = Confidence.High, Locator = $"moz_historyvisits.id={r.GetInt64(0)}",
                        Fields =
                        {
                            ["Browser"] = "Firefox", ["Url"] = url, ["Title"] = EvidenceSqlite.Text(r, 3),
                            ["VisitType"] = r.IsDBNull(4) ? "" : r.GetInt64(4).ToString(CultureInfo.InvariantCulture),
                            ["FromVisit"] = r.IsDBNull(5) ? "" : r.GetInt64(5).ToString(CultureInfo.InvariantCulture),
                        },
                    };
                }, sink, result, ct);

            if ((EvidenceSqlite.Refusal(c, "moz_annos", byRowid: true) ?? EvidenceSqlite.Refusal(c, "moz_anno_attributes")) is { } noDownloads)
            {
                result.Gaps.Add(new EvidenceGap("moz_annos", EvidenceStatus.Failed, noDownloads, "Descărcările din acest fișier nu au fost citite", "Folderul Downloads, Zone.Identifier", "Posibil"));
                return;
            }
            if (!tables.Contains("moz_annos") || !tables.Contains("moz_anno_attributes")) return;
            const string Of = "anno_attribute_id IN (SELECT id FROM moz_anno_attributes WHERE name = ";
            EvidenceSqlite.ReadRows(c,
                $"SELECT n.id, {EvidenceSqlite.TextSql("n.content")}, n.dateAdded, (SELECT {EvidenceSqlite.TextSql("url")} FROM moz_places WHERE id = n.place_id), " +
                $"(SELECT {EvidenceSqlite.TextSql("m.content")} FROM moz_annos m WHERE m.place_id = n.place_id AND m.{Of}'downloads/metaData') ORDER BY m.id DESC LIMIT 1) " +
                $"FROM moz_annos n WHERE n.{Of}'downloads/destinationFileURI') ORDER BY n.rowid DESC",
                $"SELECT count(*) FROM moz_annos WHERE {Of}'downloads/destinationFileURI')", "places.sqlite", "descărcare", "descărcări", _maxRows, r =>
                {
                    var dest = EvidenceSqlite.Text(r, 1);
                    var path = Uri.TryCreate(dest, UriKind.Absolute, out var fu) && fu.IsFile ? fu.LocalPath : dest;
                    var source = EvidenceSqlite.Text(r, 3);
                    var (state, size, end, readable) = Details(EvidenceSqlite.Text(r, 4));
                    if (!readable) result.MalformedRecords++;   // the download itself is kept, without its state, size and end
                    return new TimelineEvent
                    {
                        Time = UnixMicros(r.IsDBNull(2) ? 0 : r.GetInt64(2), "dateAdded"), TimeSemantics = "download recorded (moz_annos.dateAdded)",
                        Source = "BrowserDownload", EvidenceId = item.EvidenceId, Path = path, Process = WinPath.GetFileName(path),
                        Dns = Uri.TryCreate(source, UriKind.Absolute, out var su) ? su.Host : "",
                        Summary = $"Descărcare Firefox: {path} de pe {source}", TemporalType = TemporalType.Historical,
                        Classification = Classification.Direct, Confidence = Confidence.High, Locator = $"moz_annos.id={r.GetInt64(0)}",
                        Fields =
                        {
                            ["Browser"] = "Firefox", ["TabUrl"] = source, ["UrlChain"] = source, ["ReceivedBytes"] = size, ["State"] = state,
                            ["EndTimeUtc"] = end, ["DestinationUri"] = dest,
                        },
                    };
                }, sink, result, ct);
        }
        catch (SqliteException ex) when (EvidenceSqlite.LimitReached(ex) is { } why)
        {
            ct.ThrowIfCancellationRequested();
            result.Status = result.Records > 0 ? EvidenceStatus.Partial : EvidenceStatus.Failed;
            result.Error = $"Citire oprită: {why}.";
            result.Gaps.Add(new EvidenceGap("places.sqlite", result.Status, why, "Restul istoricului nu a fost citit", "Fișierul places.sqlite, cu o unealtă dedicată", "Posibil"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            LogAnalyzer.Dfir.IO.WorkFolders.TryDelete(work);
        }
    }

    /// <summary>State, size and end of a download from its metaData text; a text that is not the expected JSON (or was cut) is said to be unreadable, never an exception.</summary>
    private static (string State, string Size, string End, bool Readable) Details(string json)
    {
        if (json.Length == 0) return ("", "", "", true);
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return ("", "", "", false);
            string Of(string name) => root.TryGetProperty(name, out var v) ? v.ToString() : "";
            var end = long.TryParse(Of("endTime"), NumberStyles.None, CultureInfo.InvariantCulture, out var ms) && ms <= long.MaxValue / 1000 ? UnixMicros(ms * 1000, "endTime") : Timestamp.Unknown();
            return (Of("state"), Of("fileSize"), end.Utc?.UtcDateTime.ToString("o", CultureInfo.InvariantCulture) ?? "", true);
        }
        catch (JsonException) { return ("", "", "", false); }
    }

    private static readonly long LastMicros = (DateTime.MaxValue - DateTime.UnixEpoch).Ticks / 10;

    /// <summary>Firefox time: microseconds since 1970-01-01 UTC; 0 = not set, a value past the year 9999 is no time.</summary>
    public static Timestamp UnixMicros(long us, string column) =>
        us <= 0 || us > LastMicros ? Timestamp.Unknown(us.ToString(CultureInfo.InvariantCulture))
                : Timestamp.FromUtc(DateTime.UnixEpoch.AddTicks(us * 10), us.ToString(CultureInfo.InvariantCulture), $"Firefox {column} (µs since 1970 UTC)");
}
