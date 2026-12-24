using System.Globalization;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;
using Microsoft.Data.Sqlite;

namespace LogAnalyzer.Dfir.Windows.Parsers;

/// <summary>
/// Chromium "History" database (Chrome, Edge, Brave…): page visits and downloads with their URL chain. Read from a
/// working copy inside the case (an SQLite open can write a journal next to the file); the stored evidence is never opened.
/// </summary>
public sealed class BrowserHistoryParser : EvidenceParserBase
{
    private const int MaxChain = 50;
    private readonly int _maxRows;

    public BrowserHistoryParser() : this(EvidenceSqlite.MaxRows) { }

    /// <summary>Internal for the tests: a smaller limit than <see cref="EvidenceSqlite.MaxRows"/>.</summary>
    internal BrowserHistoryParser(int maxRows) => _maxRows = Math.Min(maxRows, EvidenceSqlite.MaxRows);

    public override ParserDescriptor Descriptor { get; } = new()
    {
        ParserId = "BrowserHistoryParser", Version = "1.0", Artifact = "Istoric Chromium (Chrome, Edge) — vizite și descărcări",
        SourceTypes = ["chromium_history"], FileNames = ["History"], Fingerprints = ["sqlite"],
        SupportedOs = "Oricare (SQLite pe o copie de lucru)",
        FormatVersions = ["Schema History Chromium cu tabelele urls, visits, downloads, downloads_url_chains (Chrome / Edge moderne)"],
        Limitations =
        [
            "Fișierul de jurnal (History-journal / -wal) se folosește doar dacă a fost copiat lângă History; altfel ultimele tranzacții pot lipsi. Un jurnal care numește alt fișier rămâne numai ca probă.",
            $"Se citesc cel mult ultimele {EvidenceSqlite.MaxRows} de vizite și ultimele {EvidenceSqlite.MaxRows} de descărcări dintr-un fișier; un gol spune câte au rămas necitite.",
            $"Din fiecare adresă, titlu sau cale se citesc cel mult {EvidenceSqlite.MaxTextChars} de caractere; ce a fost scurtat se termină cu „{EvidenceSqlite.CutMark}”.",
            "Înregistrările șterse de utilizator (spațiu liber din baza SQLite) nu sunt recuperate.",
            "Firefox (places.sqlite) nu este citit de acest parser.",
            "O vizită arată că pagina a fost încărcată în browser, nu că utilizatorul a citit-o.",
        ],
        Status = ParserMaturity.Validated,
        Validation = "BrowserHistoryParserTests: History real (profil Default) comparat cu extracția independentă din investigația manuală (5 descărcări, toate vizitele din 18–20.09.2026) și bază sintetică",
    };

    private static readonly string[] States = ["in_progress", "complete", "cancelled", "interrupted", "interrupted"];

    protected override void ParseCore(EvidenceItem item, string fullPath, IEventSink sink, ParseResult result, CancellationToken ct)
    {
        // Security audit #14: the working copy lives in <case>\Work (or the per-user work folder outside a case), never in %TEMP%; removed in finally.
        var work = LogAnalyzer.Dfir.IO.WorkFolders.NewWorkDirectory(fullPath, "sqlite");
        try
        {
            var copy = EvidenceSqlite.WorkingCopy(fullPath, work, "History", result);
            using var c = EvidenceSqlite.Open(copy, ct: ct);
            var tables = Strings(c, "SELECT name FROM sqlite_master WHERE type='table'").ToHashSet(StringComparer.OrdinalIgnoreCase);
            if ((EvidenceSqlite.Refusal(c, "visits", byRowid: true) ?? EvidenceSqlite.Refusal(c, "urls")) is { } refused)
            {
                result.Status = EvidenceStatus.Failed;
                result.Error = $"Istoricul nu a fost citit: {refused}.";
                result.Gaps.Add(new EvidenceGap("History", EvidenceStatus.Failed, refused, "Vizitele și descărcările din acest fișier nu au fost citite", "Fișierul History original, verificat cu o unealtă dedicată", "Posibil"));
                return;
            }
            if (!tables.Contains("visits") || !tables.Contains("urls"))
                throw new InvalidDataException("Baza nu are tabelele visits/urls: nu este un istoric Chromium.");

            EvidenceSqlite.ReadRows(c,
                $"SELECT v.id, v.visit_time, (SELECT {EvidenceSqlite.TextSql("url")} FROM urls WHERE id = v.url), (SELECT {EvidenceSqlite.TextSql("title")} FROM urls WHERE id = v.url), " +
                "v.transition, v.visit_duration, v.from_visit FROM visits v ORDER BY v.rowid DESC",
                "SELECT count(*) FROM visits", "History", "vizită", "vizite", _maxRows, r =>
                {
                    var url = EvidenceSqlite.Text(r, 2);
                    long transition = r.IsDBNull(4) ? 0 : r.GetInt64(4);
                    return new TimelineEvent
                    {
                        Time = ChromeTime(r.IsDBNull(1) ? 0 : r.GetInt64(1), "visit_time"), TimeSemantics = "page visit (visits.visit_time)",
                        Source = "BrowserVisit", EvidenceId = item.EvidenceId, Dns = Host(url),
                        Summary = $"Vizită: {url}", TemporalType = TemporalType.Historical,
                        Classification = Classification.Direct, Confidence = Confidence.High, Locator = $"visits.id={r.GetInt64(0)}",
                        Fields =
                        {
                            ["Url"] = url, ["Title"] = EvidenceSqlite.Text(r, 3),
                            ["Transition"] = transition.ToString(CultureInfo.InvariantCulture), ["TransitionCore"] = (transition & 0xFF).ToString(CultureInfo.InvariantCulture),
                            ["VisitDurationUs"] = r.IsDBNull(5) ? "" : r.GetInt64(5).ToString(CultureInfo.InvariantCulture),
                            ["FromVisit"] = r.IsDBNull(6) ? "" : r.GetInt64(6).ToString(CultureInfo.InvariantCulture),
                        },
                    };
                }, sink, result, ct);

            if (EvidenceSqlite.Refusal(c, "downloads", byRowid: true) is { } noDownloads)
            {
                result.Gaps.Add(new EvidenceGap("downloads", EvidenceStatus.Failed, noDownloads, "Descărcările din acest fișier nu au fost citite", "Folderul Downloads, Zone.Identifier", "Posibil"));
                return;
            }
            if (!tables.Contains("downloads"))
            {
                result.Gaps.Add(new EvidenceGap("downloads", EvidenceStatus.NotAvailable, "tabela downloads lipsește", "Descărcările nu sunt disponibile", "Folderul Downloads, Zone.Identifier", "Nu"));
                return;
            }
            var noChains = EvidenceSqlite.Refusal(c, "downloads_url_chains");
            if (noChains is not null)
                result.Gaps.Add(new EvidenceGap("downloads_url_chains", EvidenceStatus.Failed, noChains, "Lanțul adreselor fiecărei descărcări nu a fost citit", "Zone.Identifier al fișierului descărcat", "Posibil"));
            using var ofChain = c.CreateCommand();
            ofChain.CommandText = $"SELECT {EvidenceSqlite.TextSql("url")} FROM downloads_url_chains WHERE id = $id ORDER BY chain_index LIMIT {MaxChain + 1}";
            var chainId = ofChain.Parameters.Add("$id", SqliteType.Integer);
            List<string> Chain(long id)
            {
                var links = new List<string>();
                if (noChains is not null || !tables.Contains("downloads_url_chains")) return links;
                chainId.Value = id;
                using var r = ofChain.ExecuteReader();
                while (r.Read()) links.Add(EvidenceSqlite.Text(r, 0));
                if (links.Count > MaxChain) links[MaxChain] = EvidenceSqlite.CutMark;
                return links;
            }
            var cols = Strings(c, "SELECT name FROM pragma_table_info('downloads')").ToHashSet(StringComparer.OrdinalIgnoreCase);
            string T(string n) => cols.Contains(n) ? EvidenceSqlite.TextSql(n) : "NULL";
            string N(string n) => cols.Contains(n) ? EvidenceSqlite.NumberSql(n) : "NULL";
            EvidenceSqlite.ReadRows(c,
                $"SELECT id, {T("target_path")}, {N("start_time")}, {N("end_time")}, {N("received_bytes")}, {N("total_bytes")}, {N("state")}, " +
                $"{N("danger_type")}, {N("opened")}, {N("last_access_time")}, {T("referrer")}, {T("tab_url")}, {T("tab_referrer_url")}, {T("mime_type")} FROM downloads ORDER BY rowid DESC",
                "SELECT count(*) FROM downloads", "History", "descărcare", "descărcări", _maxRows, r =>
                {
                    string S(int i) => EvidenceSqlite.Text(r, i);
                    long L(int i) => r.IsDBNull(i) ? 0 : r.GetInt64(i);
                    long id = r.GetInt64(0);
                    var target = S(1);
                    var chain = Chain(id);
                    int state = (int)L(6);
                    var end = ChromeTime(L(3), "end_time");
                    var access = ChromeTime(L(9), "last_access_time");
                    return new TimelineEvent
                    {
                        Time = ChromeTime(L(2), "start_time"), TimeSemantics = "download started (downloads.start_time)",
                        Source = "BrowserDownload", EvidenceId = item.EvidenceId, Path = target, Process = WinPath.GetFileName(target),
                        Dns = Host(chain.LastOrDefault() ?? S(11)),
                        Summary = $"Descărcare: {target} de pe {S(11)} ({S(4)} octeți, {(state >= 0 && state < States.Length ? States[state] : state.ToString(CultureInfo.InvariantCulture))})",
                        TemporalType = TemporalType.Historical, Classification = Classification.Direct, Confidence = Confidence.High,
                        Locator = $"downloads.id={id}",
                        Fields =
                        {
                            ["TabUrl"] = S(11), ["TabReferrer"] = S(12), ["Referrer"] = S(10), ["UrlChain"] = string.Join(" -> ", chain),
                            ["ReceivedBytes"] = S(4), ["TotalBytes"] = S(5),
                            ["State"] = state >= 0 && state < States.Length ? States[state] : state.ToString(CultureInfo.InvariantCulture),
                            ["DangerType"] = S(7), ["Opened"] = S(8), ["Mime"] = S(13),
                            ["EndTimeUtc"] = end.Utc?.UtcDateTime.ToString("o", CultureInfo.InvariantCulture) ?? "",
                            ["LastAccessUtc"] = access.Utc?.UtcDateTime.ToString("o", CultureInfo.InvariantCulture) ?? "",
                        },
                    };
                }, sink, result, ct);
        }
        catch (SqliteException ex) when (EvidenceSqlite.LimitReached(ex) is { } why)
        {
            ct.ThrowIfCancellationRequested();
            result.Status = result.Records > 0 ? EvidenceStatus.Partial : EvidenceStatus.Failed;
            result.Error = $"Citire oprită: {why}.";
            result.Gaps.Add(new EvidenceGap("History", result.Status, why, "Restul istoricului nu a fost citit", "Fișierul History, cu o unealtă dedicată", "Posibil"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            LogAnalyzer.Dfir.IO.WorkFolders.TryDelete(work);
        }
    }

    /// <summary>Chromium time: microseconds since 1601-01-01 UTC; 0 means "not set" (never "now"), a value past the year 9999 is no time.</summary>
    public static Timestamp ChromeTime(long us, string column) =>
        us is <= 0 or > Timestamp.MaxFileTime / 10 ? Timestamp.Unknown(us.ToString(CultureInfo.InvariantCulture))
                : Timestamp.FromUtc(DateTime.FromFileTimeUtc(us * 10), us.ToString(CultureInfo.InvariantCulture), $"Chromium {column} (µs since 1601 UTC)");

    private static string Host(string url) => Uri.TryCreate(url.StartsWith("blob:", StringComparison.Ordinal) ? url[5..] : url, UriKind.Absolute, out var u) ? u.Host : "";

    private static IEnumerable<string> Strings(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        using var r = cmd.ExecuteReader();
        while (r.Read()) yield return r.GetString(0);
    }
}
