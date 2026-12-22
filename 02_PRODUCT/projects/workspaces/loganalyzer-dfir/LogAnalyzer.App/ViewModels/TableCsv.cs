using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LogAnalyzer.Core.Interfaces;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>One table of the screen as CSV: the same rows (filter and order) as the screen, every page of it.</summary>
    internal sealed record TableCsv(string FileStem, string Title, int Count, Func<TextWriter, int> WriteRows)
    {
        private const int PageRows = 5000;

        /// <summary>The first line says which table this is, when, how many rows and with which filters; then the column header and the rows. Returns the rows written.</summary>
        public int Write(TextWriter writer, string filters)
        {
            writer.WriteLine(MainViewModel.CsvCell(
                $"Tabel: {Title}. Exportat la {EventTimeText.Utc(DateTime.UtcNow)}. Rânduri în tabel: {Count}. {filters}"));
            return WriteRows(writer);
        }

        public static TableCsv Events(IDatabaseService db, string search, List<int> targetIds) => new(
            "Evenimente", "Evenimente (jurnale Windows)", db.GetEventsCount(search, null!, targetIds),
            w => Paged(w, "Oră (UTC),ID eveniment,Nivel,Sursă,Calculator,Mesaj",
                (limit, offset) => db.GetEvents(limit, offset, search, null!, targetIds),
                e => [EventTimeText.Utc(e.TimeCreated), e.EventId.ToString(), EventLevelText.Romanian(e.Level), e.ProviderName, e.MachineName, e.Message]));

        public static TableCsv Registry(IDatabaseService db, string search) => new(
            "Registru", "Artefacte de registru", db.GetRegistryArtifactsCount(search),
            w => Paged(w, "Tip hive,Categorie,Cale cheie,Nume valoare,Date valoare,Nivel de suspiciune",
                (limit, offset) => db.GetRegistryArtifacts(limit, offset, search),
                a => [a.HiveType, a.Category, a.KeyPath, a.ValueName, a.ValueData, MainViewModel.RegistryLevelText(a.SuspicionLevel)]));

        public static TableCsv Timeline(IDatabaseService db, string search) => new(
            "Cronologie", "Cronologie", db.GetTimelineCount(search),
            w => MainViewModel.WriteTimelineCsv(w, (limit, offset) => db.GetTimeline(limit, offset, search)));

        /// <summary>The alerts as listed (the caller passes the view's rows, so its filter and sort order are kept).</summary>
        public static TableCsv Alerts(IReadOnlyList<DetectedIssue> rows, string fileStem = "Alerte", string title = "Alerte") => new(
            fileStem, title, rows.Count,
            w => Paged(w, "Severitate,Tehnică,Titlu,Ce s-a întâmplat,Analiză și context,Ora evenimentului (UTC),Observație",
                (limit, offset) => rows.Skip(offset).Take(limit),
                i => [ExportText.Severity(i.Severity), i.MitreTechniqueId, i.Title, i.Plain, i.Explanation, EventTimeText.Utc(i.CreatedAt), i.IsTestAlert ? "alertă de test" : ""]));

        private static int Paged<T>(TextWriter writer, string header, Func<int, int, IEnumerable<T>> page, Func<T, string?[]> cells)
        {
            writer.WriteLine(header);
            int written = 0, got;
            do
            {
                got = 0;
                foreach (var row in page(PageRows, written))
                {
                    writer.WriteLine(string.Join(",", cells(row).Select(MainViewModel.CsvCell)));
                    got++;
                }
                written += got;
            }
            while (got == PageRows);
            return written;
        }
    }
}
