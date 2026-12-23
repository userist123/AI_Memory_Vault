using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LogAnalyzer.Core.Interfaces;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Infrastructure.Parsers
{
    /// <summary>
    /// A CSV brought as evidence. The kind of table is known by the names of its columns, never by their place; a value is taken only from a column whose
    /// name is known; what cannot be read is said in the <see cref="CsvImportReport"/>.
    /// </summary>
    public class TriageCsvParser : IArtifactParser
    {
        public const string UnknownStation = "necunoscută";
        private const string NoZone = "Fișierul nu spune fusul orar; ora a fost citită ca oră a României.";
        /// <summary>Said of a row whose table has no column for the time. The time of the file is when the table was made or copied, never the time of what the row says.</summary>
        internal const string NoTime = "Fără oră în fișier: rândul nu apare în cronologie.";

        /// <summary>A time without a zone is the clock of the station, read as Romania's: the hour the autumn change makes twice is the first one, the hour spring skips is moved forward.</summary>
        private static DateTime FromStation(DateTime clock)
        {
            if (clock.Year is <= 1 or >= 9999) return clock;   // the edge of the calendar: a hostile cell must not stop the file
            var zone = StationClock.Romania;
            var wall = DateTime.SpecifyKind(clock, DateTimeKind.Unspecified);
            if (zone.IsInvalidTime(wall)) wall = wall.AddHours(1);
            var offset = zone.IsAmbiguousTime(wall) ? zone.GetAmbiguousTimeOffsets(wall).Max() : zone.GetUtcOffset(wall);
            return DateTime.SpecifyKind(wall - offset, DateTimeKind.Utc);
        }

        public string ParserName => "Advanced Forensic Triage CSV Parser";
        public string SupportedFileExtension => ".csv";

        public IAsyncEnumerable<ParsedEvent> ParseArtifactAsync(string filePath, CancellationToken cancellationToken) =>
            ParseArtifactAsync(filePath, new CsvImportReport(), cancellationToken);

        /// <summary>The rows of the file; <paramref name="report"/> is complete when the enumeration ends.</summary>
        public async IAsyncEnumerable<ParsedEvent> ParseArtifactAsync(
            string filePath,
            CsvImportReport report,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            using var rows = Rows(filePath, report, cancellationToken).GetEnumerator();
            while (true)
            {
                try
                {
                    if (!rows.MoveNext()) break;
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    report.Refusal = $"citirea s-a oprit după {RoText.Count(report.Read, "rând", "rânduri")}: {ErrorText.Of(ex).TrimEnd('.')}";
                    break;
                }
                yield return rows.Current;
            }
        }

        private sealed record Table(CsvKind Kind, char Separator, List<string> Header, Dictionary<string, int> Columns);

        private static IEnumerable<ParsedEvent> Rows(string filePath, CsvImportReport report, CancellationToken ct)
        {
            if (!File.Exists(filePath)) { report.Refusal = "fișierul nu există"; yield break; }
            var file = new FileInfo(filePath);
            if (file.Length == 0) { report.Refusal = "fișierul este gol"; yield break; }
            if (Header(filePath, report, ct) is not { } table) yield break;
            report.Kind = table.Kind.Name;

            var dates = new CsvDates();
            int timeColumn = table.Kind.TimeColumns.Select(c => table.Columns.TryGetValue(c, out int i) ? i : -1).FirstOrDefault(i => i >= 0, -1);
            bool learned = false;
            void LearnColumn()
            {
                learned = true;
                foreach (var cells in Data(filePath, table, null, ct))
                    if (timeColumn < cells.Count) dates.Learn(cells[timeColumn]);
            }
            if (timeColumn >= 0)
            {
                foreach (var cells in Data(filePath, table, null, ct))
                {
                    if (timeColumn >= cells.Count) continue;
                    // only a date with „/” needs the whole column: else a large file is not read twice. An empty or unreadable cell says nothing about that
                    if (cells[timeColumn].Contains('/')) { LearnColumn(); break; }
                    if (dates.Read(cells[timeColumn], out _) is not null) break;
                }
            }

            string? dateTrouble = null;
            foreach (var cells in Data(filePath, table, report, ct))
            {
                // the Event Viewer writes the description after the last named column
                bool viewer = table.Kind.Name == "Vizualizatorul de evenimente";
                if (cells.Count < table.Header.Count || cells.Count > table.Header.Count && !viewer)
                {
                    report.Misaligned += 1 + cells.Sum(c => c.AsSpan().Count('\n'));   // a quote closed later swallows lines: each is one lost
                    continue;
                }
                var row = new CsvRow(table.Header, table.Columns, cells);
                DateTime? at = null;
                bool noZone = false;
                if (timeColumn >= 0)
                {
                    if (!learned && cells[timeColumn].Contains('/')) LearnColumn();   // the first dates were of another form
                    at = dates.Read(cells[timeColumn], out bool zone);
                    noZone = !zone && !table.Kind.TimesAreUtc;
                    const string American = "Nicio zi din coloana de dată nu este peste 12; fiindcă orele au AM/PM, datele au fost citite ca lună/zi/an.";
                    if (at is not null && dates.MonthFirstByHalfDay && cells[timeColumn].Contains('/') && !report.Notes.Contains(American)) report.Notes.Add(American);
                    if (at is null)
                    {
                        report.BadTime++;
                        if (dates.Order is SlashOrder.Unknown or SlashOrder.Contradictory && cells[timeColumn].Contains('/') && dateTrouble is null)
                            report.Notes.Add(dateTrouble = dates.Order == SlashOrder.Unknown
                                ? "Din coloana de dată nu se poate ști dacă ziua este scrisă înaintea lunii (nicio zi peste 12). Exportați cu date de forma 2026-04-03."
                                : "Coloana de dată amestecă ziua-lună cu luna-zi.");
                        continue;
                    }
                    if (noZone) at = FromStation(at.Value);
                }

                var station = row["computer", "computername", "machinename", "hostname", "pscomputername", "calculator", "statie"];
                bool any = false;
                foreach (var evt in table.Kind.Rows(row))
                {
                    any = true;
                    evt.TimeCreated = at ?? default;
                    if (at is null)
                    {
                        evt.OfficialDescription = $"{evt.OfficialDescription} {NoTime}".Trim();
                        const string whole = "Tabelul nu are o coloană cu ora: rândurile lui sunt în „Jurnale Windows (EVTX)” fără oră și nu apar în cronologie.";
                        if (!report.Notes.Contains(whole)) report.Notes.Add(whole);
                    }
                    evt.MachineName = station.Length > 0 && station != "." ? station : UnknownStation;   // Get-Process and Get-Service write „.” for „this computer”
                    // a row states what the table says; its level comes only from the rules on its fields
                    if (table.Kind.Name != "alertele exportate de acest program" && EventRules.Judge(evt) is { } judged)
                    {
                        if (judged.Rank >= 3) evt.Level = judged.Severity;
                        else if (judged.Rank == 2 && evt.Level is "Info" or "Information") evt.Level = "Warning";
                        evt.PotentialCriticality = judged.Severity;
                        evt.OfficialDescription = judged.Explanation;
                    }
                    if (noZone)
                    {
                        evt.OfficialDescription = $"{evt.OfficialDescription} {NoZone}".Trim();
                        if (!report.Notes.Contains(NoZone)) report.Notes.Add(NoZone);
                    }
                    report.Read++;
                    yield return evt;
                }
                if (!any) report.NothingToShow++;
            }

            // the ambiguity of the dates is why nothing came out: said in place of a bare count
            if (report.Read == 0 && report.BadTime > 0 && dateTrouble is not null) report.Refusal = dateTrouble.TrimEnd('.');
        }

        /// <summary>The records after the header. Repeated headers and the note of this program's own export are not rows. Lines lost are counted in <paramref name="report"/>.</summary>
        private static IEnumerable<List<string>> Data(string filePath, Table table, CsvImportReport? report, CancellationToken ct)
        {
            using var reader = CsvRecords.Open(filePath);
            var records = new CsvRecords(reader, table.Separator, ct);
            var cells = new List<string>();
            bool headerSeen = false;
            while (records.Next(cells, out long lost))
            {
                if (lost > 0) { if (report is not null) report.Cut += lost; continue; }
                if (cells.All(c => c.Length == 0) || cells.Count == 1 && Preamble(cells[0])) continue;
                if (cells.Count == table.Header.Count && cells.SequenceEqual(table.Header, StringComparer.OrdinalIgnoreCase)) { headerSeen = true; continue; }
                if (headerSeen) yield return cells;
            }
        }

        private static bool Preamble(string first) =>
            first.StartsWith("#TYPE", StringComparison.Ordinal) || first.StartsWith("sep=", StringComparison.OrdinalIgnoreCase) || first.StartsWith("Tabel: ", StringComparison.Ordinal);

        private static Table? Header(string filePath, CsvImportReport report, CancellationToken ct)
        {
            // the separator is the one the header line has most of
            char separator = ',';
            using (var raw = CsvRecords.Open(filePath))
            {
                var start = new char[CsvRecords.MaxRecord];
                int n = raw.ReadBlock(start, 0, start.Length);
                foreach (var text in new string(start, 0, n).Split('\n'))
                {
                    var trimmed = text.Trim().TrimStart('"');
                    if (trimmed.Length == 0 || Preamble(trimmed)) continue;
                    int best = 0;
                    foreach (var candidate in new[] { ',', ';', '\t' })
                    {
                        int count = 0;
                        bool quoted = false;
                        foreach (var c in text) { if (c == '"') quoted = !quoted; else if (c == candidate && !quoted) count++; }
                        if (count > best) (best, separator) = (count, candidate);
                    }
                    break;
                }
            }

            using var again = CsvRecords.Open(filePath);
            var all = new CsvRecords(again, separator, ct);
            var header = new List<string>();
            while (all.Next(header, out long lost))
            {
                if (lost > 0) { report.Refusal = CsvImportReport.ColumnsNotKnown + ": primul rând este prea lung sau are ghilimele neînchise, deci nu este un antet"; return null; }
                if (header.All(c => c.Length == 0) || Preamble(header[0])) continue;

                var columns = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int i = 0; i < header.Count; i++) columns.TryAdd(CsvRecords.Key(header[i]), i);
                bool Has(CsvKind k) => k.Needs.All(group => group.Any(columns.ContainsKey));
                var kind = CsvKind.All.FirstOrDefault(Has);
                // the same columns as a list of services: only the word in the file name tells a driver list without signatures
                if (kind is null or { Name: "servicii" } && Path.GetFileName(filePath).Contains("driver", StringComparison.OrdinalIgnoreCase) && Has(CsvKind.UnsignedDriverList))
                    kind = CsvKind.UnsignedDriverList;
                if (kind is { Name: "membri ai unui grup local" } && Path.GetFileName(filePath).Contains("LocalAdmins", StringComparison.OrdinalIgnoreCase))
                    kind = CsvKind.LocalAdmins;
                if (kind is not null) return new Table(kind, separator, header, columns);

                if (new[] { "timeutc", "source", "evidenceid", "summary" }.All(columns.ContainsKey)) { report.Refusal = CsvImportReport.CaseTimeline; return null; }
                var found = string.Join(", ", header.Take(12).Select(h => new string(h.Take(40).Where(c => !char.IsControl(c)).ToArray())));
                report.Refusal = $"{CsvImportReport.ColumnsNotKnown}. {(CsvImportReport.PageThatReads(filePath) is { } page ? page + ". " : "")}Găsite: {found}{(header.Count > 12 ? $" și încă {header.Count - 12}" : "")}";
                report.UnknownColumns = true;
                return null;
            }
            report.Refusal = "fișierul nu are niciun antet";
            return null;
        }
    }
}
