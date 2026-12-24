using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>One scenario, made of several events or of one that is enough, as the risk page lists it.</summary>
    public sealed record ScenarioRow(string When, string Severity, string Scenario, string Seen, int Events, string Check);

    /// <summary>The scenarios of <see cref="SigmaCorrelationEngine"/> on the page „Analiza riscului”, and the level of a registry value.</summary>
    public partial class MainViewModel
    {
        internal const string ScenariosSearched =
            "Se caută: parole greșite urmate de autentificarea reușită a aceluiași cont; comenzi care șterg copiile de siguranță sau opresc recuperarea; " +
            "serviciu nou instalat în cel mult un minut după o autentificare prin rețea.";

        public ObservableCollection<ScenarioRow> CorrelationScenarios { get; } = new();

        [ObservableProperty] private string _scenarioNote = "Nicio analiză în această sesiune. " + ScenariosSearched;

        internal static ScenarioRow Row(MultiEventCorrelationFinding f) => new(
            f.FirstEventUtc == default ? LogAnalyzer.Core.Models.EventTimeText.Unknown
                : f.FirstEventUtc == f.LastEventUtc ? LogAnalyzer.Core.Models.EventTimeText.Utc(f.FirstEventUtc)
                : $"{LogAnalyzer.Core.Models.EventTimeText.Utc(f.FirstEventUtc)} – {LogAnalyzer.Core.Models.EventTimeText.Utc(f.LastEventUtc)}",
            ExportText.Severity(f.Severity), f.AttackScenario, f.Description, f.InvolvedEventsCount, f.ContainmentActionRo);

        internal const string OneEventIsEnough = " Un scenariu cu un singur eveniment este o comandă care, și singură, șterge copiile de siguranță sau oprește recuperarea.";

        /// <summary>The sentence above the list: what was looked for, in how much, and what was not there to look at.</summary>
        /// <param name="ofOneEvent">One of the scenarios found has a single event: the sentence says what it is.</param>
        /// <param name="total">How many events are loaded, when that is more than were looked at (the newest ones).</param>
        internal static string ScenarioSentence(int found, int events, bool analysed, bool securityRead, bool ofOneEvent = false, int total = 0)
        {
            if (events == 0) return "Nu există evenimente analizate. " + ScenariosSearched;
            if (!analysed) return "Nicio analiză în această sesiune. " + ScenariosSearched;
            var missing = securityRead ? "" : " Jurnalul de securitate nu a fost încărcat: autentificările nu au putut fi verificate.";
            var read = total > events ? $"cele mai noi {RoText.Number(events)} din {RoText.Count(total, "eveniment", "evenimente")}"
                : events == 1 ? "singurul eveniment analizat" : $"cele {RoText.Count(events, "eveniment", "evenimente")} analizate";
            return (found == 0
                ? $"Niciun scenariu găsit în {read}. {ScenariosSearched} Aceasta nu dovedește că nu a existat un atac."
                : $"Scenarii găsite în {read}: {found}. Sunt de verificat, nu dovezi." + (ofOneEvent ? OneEventIsEnough : "")) + missing;
        }

        private void ShowScenarios(IReadOnlyList<MultiEventCorrelationFinding> found, int events, bool analysed, int total)
        {
            CorrelationScenarios.Clear();
            foreach (var row in found.Where(_ => analysed).OrderBy(f => f.FirstEventUtc).Select(Row)) CorrelationScenarios.Add(row);
            ScenarioNote = ScenarioSentence(CorrelationScenarios.Count, events, analysed, SecurityLogRead, CorrelationScenarios.Any(s => s.Events == 1), total);
        }

        /// <summary>The level of a registry value as the row says it (a „Medium” value used to read „Niciunul”).</summary>
        internal static string RegistryLevelText(string? level) => level switch
        {
            null or "" or "None" => "Niciunul",
            "Critical" => "Critic",
            "High" => "Ridicată",
            "Medium" => "Medie",
            "Low" => "Scăzută",
            _ => level,
        };
    }
}
