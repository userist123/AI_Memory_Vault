using System.Collections.Generic;
using System.Linq;
using System.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>
    /// The analysis reads the newest events (<see cref="AdReportScope.ReadLimit"/>). When more are loaded, what „Active Directory” and „Conturi locale și USB” look for (accounts, groups, policies, Kerberos,
    /// storage media) is a few events that may be older than those: it is looked for in all of them, and every sentence of the two pages and of their files says what was read for it.
    /// </summary>
    public partial class MainViewModel
    {
        /// <summary>What the two engines found in all the loaded events.</summary>
        /// <param name="Total">The events of the working database when they were read; a file of other events is not made from these findings.</param>
        /// <param name="AdCut">Which events of the domain were left out for the limit of the memory, in a sentence; "" = none. The same for the station.</param>
        /// <param name="Sources">One event of each log that a figure needs (security, Kerberos, devices), when it is loaded.</param>
        internal sealed record WholeSession(int Total, AdAuditSummary Ad, List<KerberosAdFinding> Kerberos, StandaloneSamSummary Station, List<StandaloneSamFinding> StationRows, string AdCut, string StationCut,
            AdReportScope.WholeStore Store, IReadOnlyList<ParsedEvent> Sources);

        /// <summary>Of the analysis whose results the pages show; null when it read every loaded event.</summary>
        private WholeSession? _wholeSession;

        /// <summary>Which events the numbers of „Conturi locale și USB” were counted in; the page of the domain has <see cref="AdAnalysisScopeText"/>.</summary>
        [ObservableProperty] private string _stationAnalysisScopeText = string.Empty;
        /// <summary>Under the number of events read, on both pages.</summary>
        [ObservableProperty] private string _analysedEventsNote = AllLoaded;
        /// <summary>Where the tables without a row that are made only of the newest events were looked for: „Niciun acces semnalat în …”.</summary>
        [ObservableProperty] private string _newestEventsPlace = LoadedLogs;
        /// <summary>Where the signs against the domain were looked for.</summary>
        [ObservableProperty] private string _adSignsPlace = LoadedLogs;

        /// <summary>While the analysis runs, which over a whole session takes longer than over its newest events, and when the rows were replaced meanwhile.</summary>
        internal const string NotYetAnalysed = "Evenimentele de acum nu sunt încă analizate: cifrele și tabelele de mai jos sunt cele de dinainte.";
        internal const string AllLoaded = "Din toate jurnalele încărcate", LoadedLogs = "jurnalele încărcate";

        /// <summary>Reads the working database: not on the window's thread. The events of one engine are let go before those of the other are read.</summary>
        private WholeSession SearchWholeSession(int total)
        {
            // records taken from a case timeline are shown, not counted
            IEnumerable<ParsedEvent> Loaded(IReadOnlyList<int> ids) => _databaseService.GetAllEvents(ids, CancellationToken.None).Where(e => e.XmlData != AdvancedCaseData.CaseTimelineMarker);
            (AdAuditSummary, List<KerberosAdFinding>, string) OfTheDomain()
            {
                var matter = KerberosAdAttackEngine.Relevant(Loaded(KerberosAdAttackEngine.EventIds)).NewestFirst();
                return (_kerberosEngine.GetAuditSummary(matter), _kerberosEngine.AnalyzeEvents(matter), matter.Cut);
            }
            (StandaloneSamSummary, List<StandaloneSamFinding>, string, ParsedEvent?) OfTheStation()
            {
                var matter = StandaloneSamAuditEngine.Relevant(Loaded(StandaloneSamAuditEngine.EventIds), Loaded(StandaloneSamAuditEngine.NamingEventIds)).NewestFirst();
                _samAuditEngine.MaintenancePolicy = StationMaintenancePolicy(matter);
                return (_samAuditEngine.GetSummary(matter), _samAuditEngine.Analyze(matter), matter.Cut, matter.FirstOrDefault(AdReportScope.IsDeviceEvent));
            }
            var (ad, kerberos, adCut) = OfTheDomain();
            var (station, rows, stationCut, device) = OfTheStation();
            var (security, ticket) = (Loaded(SecurityLogEventIds).FirstOrDefault(), Loaded([4768, 4769, 4771]).FirstOrDefault());
            return new(total, ad, kerberos, station, rows, adCut, stationCut, new(security is not null, ticket is not null, device is not null, $"{adCut} {stationCut}".Trim()),
                new[] { security, ticket, device }.OfType<ParsedEvent>().ToList());
        }

        /// <summary>The sentences of the two pages, by what was read for them.</summary>
        private void ShowWhatWasAnalysed(int read, bool securityAmongNewest, WholeSession? whole)
        {
            _wholeSession = whole;
            _newestWithoutSecurity = whole is not null && !securityAmongNewest;
            var newest = whole is null ? "" : $"cele mai noi {RoText.Number(read)} din {RoText.Count(whole.Total, "eveniment", "evenimente")}";
            (AnalysedEventsNote, NewestEventsPlace) = whole is null ? (AllLoaded, LoadedLogs) : ($"Cele mai noi din {RoText.Number(whole.Total)}", newest);
            AdSignsPlace = whole is null ? LoadedLogs : $"toate cele {RoText.Count(whole.Total, "eveniment", "evenimente")} încărcate";
            if (whole is null)
                AdAnalysisScopeText = StationAnalysisScopeText = read == 0 && _workspaceCaseId.Length > 0
                    ? "Cazul deschis nu are evenimente citite din fișiere de jurnal Windows (.evtx): cifrele de aici se numără din jurnale și nu s-a numărat nimic."
                    : read == 1 ? "Analizat 1 eveniment." : $"Analizate {RoText.Count(read, "eveniment", "evenimente")}.";
            else
            {
                AdAnalysisScopeText = $"Indiciile Kerberos / AD, conturile, grupurile de administratori și politicile sunt căutate în {AdSignsPlace}. Conectările, atributele, fișierele, modificările DNS și potrivirile YARA, numai în {newest}. {whole.AdCut}".TrimEnd();
                StationAnalysisScopeText = $"Conturile, administratorii, politica de audit, drepturile și mediile de stocare sunt căutate în {AdSignsPlace}. Sesiunile, programele din Windows folosite suspect și potrivirile YARA, numai în {newest}. {whole.StationCut}".TrimEnd();
            }
        }
    }
}
