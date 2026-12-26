using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogAnalyzer.Core.Services.Details;
using LogAnalyzer.Dfir.Coverage;
using LogAnalyzer.Dfir.Identity;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Windows.Audit;
using LogAnalyzer.Dfir.Windows.Investigation;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>A kind of event as the table shows it: its numbers, the first sentence of what it means, and the whole text for the one who stops on it.</summary>
    public sealed record EventCountRow(EventCount Kind, string Meaning, string? WholeMeaning);

    /// <summary>
    /// The two summaries of a case: „Autentificări pe cont și adresă” in „Identități” and „Câte evenimente din fiecare fel” in „Acoperire în timp”. They read every event of the case, so they are
    /// made on a background thread; the page is filled only if the same case is still on it.
    /// </summary>
    public partial class InvestigationViewModel
    {
        private const string Counting = "Se numără…";
        private EventCounts? _eventCounts;

        [ObservableProperty] private IReadOnlyList<LogonRow> _logonRows = [];
        [ObservableProperty] private string _logonLine = NoCaseText;
        [ObservableProperty] private string _logonExportLine = "";
        [ObservableProperty] private IReadOnlyList<EventCountRow> _eventCountRows = [];
        [ObservableProperty] private string _eventCountLine = NoCaseText;
        [ObservableProperty] private string _eventCountExportLine = "";

        /// <summary>The work that the last <see cref="FillSummaries"/> started, for the tests.</summary>
        internal Task SummariesMade { get; private set; } = Task.CompletedTask;

        internal void FillSummaries()
        {
            (LogonRows, EventCountRows, _eventCounts) = ([], [], null);
            LogonExportLine = EventCountExportLine = "";
            LogonLine = EventCountLine = _result is null ? NoCaseText : Counting;
            SummariesMade = _result is { } r ? MakeSummaries(r) : Task.CompletedTask;
        }

        private async Task MakeSummaries(InvestigationResult r)
        {
            // copies: the lists belong to the page and to the analysis, which can go on while the numbers are made
            var (identity, timeline, parsing) = (r.Identity, r.Timeline.ToArray(), r.Parsing.ToArray());
            try
            {
                var (logons, events, rows) = await Task.Run(() =>
                {
                    var made = EventCounts.Build(timeline, parsing);
                    return (identity is null ? null : LogonSummary.Build(identity, CodeExplainer.LogonTypeWords), made, made.Rows.Take(EventCounts.MaxRows).Concat(made.Rows.Skip(EventCounts.MaxRows).Where(k => k.Log == EventCounts.Others)).Select(RowOf).ToList());
                });
                if (!ReferenceEquals(_result, r)) return;
                LogonRows = logons?.Rows ?? [];
                LogonLine = logons is null ? "Autentificările nu se pot număra: cazul nu are identitățile reconstituite. Analizați din nou cazul, din „Rulări și diferențe”." : TextOf(logons);
                // a reopened case without its timeline: nothing was counted, which is not the same as nothing happened
                bool noTimeline = timeline.Length == 0 && r.TimelineCsv.Length == 0;
                (_eventCounts, EventCountRows) = noTimeline ? (null, []) : (events, rows);
                EventCountLine = noTimeline ? "Evenimentele nu se pot număra: cronologia cazului (Analysis/timeline.csv) lipsește. Analizați din nou cazul, din „Rulări și diferențe”." : events.Line;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (ReferenceEquals(_result, r)) LogonLine = EventCountLine = "Tabelul nu a putut fi făcut: " + ErrorText.Of(ex);
            }
        }

        private static string TextOf(LogonSummary s) => string.Join(Environment.NewLine, new[] { s.Line, s.LeftLine }.Concat(s.Notes).Append(s.Rows.Count > 0 ? LogonSummary.Legend : "").Where(t => t.Length > 0));

        private static EventCountRow RowOf(EventCount k) => new(k, EventInOneSentence.Of(k.Channel, k.Provider, k.EventId), EventInOneSentence.Whole(k.Channel, k.Provider, k.EventId) is { Length: > 0 } whole ? whole : null);

        /// <summary>All the rows, also those that the table has no room for.</summary>
        [RelayCommand]
        private void ExportLogons() => LogonExportLine = ExportSummary("Autentificari", _result?.Identity is { } identity ? LogonSummary.Build(identity, CodeExplainer.LogonTypeWords, int.MaxValue, byStation: true) : null, s => s.Rows.Count, (s, path) => s.WriteCsv(path)) ?? LogonExportLine;

        [RelayCommand]
        private void ExportEventCounts() => EventCountExportLine = ExportSummary("Feluri_de_evenimente", _eventCounts, c => c.Rows.Count, (c, path) => c.WriteCsv(path, k => EventInOneSentence.Of(k.Channel, k.Provider, k.EventId))) ?? EventCountExportLine;

        /// <summary>Asks where, then writes the table through the audit of exports. Returns what to say on the page; null when the person gave up.</summary>
        private string? ExportSummary<T>(string name, T? table, Func<T, int> rows, Action<T, string> write) where T : class
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.ReportPv, out var licenseRefusal)) return licenseRefusal;
            if (_result is not { } r) return "Deschideți întâi un caz.";
            if (table is null || rows(table) == 0) return "Tabelul este gol: nu este nimic de exportat.";
            var dlg = new Microsoft.Win32.SaveFileDialog { FileName = $"{name}_{r.Case.Info.CaseId}.csv", Filter = "CSV (*.csv)|*.csv" };
            if (dlg.ShowDialog() != true) return null;
            try
            {
                return LogAnalyzer.UI.Services.ExportAudit.Run(r.Case.Info.CaseId, "csv", rows(table), dlg.FileName, () => write(table, dlg.FileName))
                    ?? $"Tabelul a fost salvat ({RoText.Count(rows(table), "rând", "rânduri")}): {dlg.FileName}";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "Tabelul nu a putut fi salvat: " + ErrorText.Of(ex); }
        }
    }
}
