using LogAnalyzer.Core.Services;

namespace LogAnalyzer.UI.ViewModels
{
    public partial class MainViewModel
    {
        private string? _adMarking;
        private string _adMarkingShown = "";

        /// <summary>The marking of the Active Directory / local accounts reports: proposed like in the other reports until a person writes or empties it.</summary>
        public string AdReportMarking
        {
            get => _adMarking ?? (_adMarkingShown = LogAnalyzer.UI.Services.ReportMarking.Proposed);
            set => SetProperty(ref _adMarking, value ?? "");
        }

        /// <summary>Nothing is printed with a marking the field did not show: the new proposal is shown first and the person presses again.</summary>
        internal bool AdMarkingChanged()
        {
            var shown = _adMarkingShown;
            if (_adMarking is not null || AdReportMarking == shown) return false;
            OnPropertyChanged(nameof(AdReportMarking));
            StatusMessage = $"Marcajul propus s-a schimbat în „{_adMarkingShown}”. Verificați câmpul „Marcaj (nivel) pe raport” și apăsați din nou; nu s-a creat niciun fișier.";
            return true;
        }

        /// <summary>
        /// Which report the buttons make: the one of the page they are on. The isolated station has only the local accounts page; a network edition has it beside Active Directory,
        /// whether its network functions are on or off (T11-4).
        /// </summary>
        internal bool IsLocalAccountsReport => LocalAccountsReport(LogAnalyzer.Core.Services.Edition.StationPostureContext.Current, SelectedTabIndex);

        internal static bool LocalAccountsReport(LogAnalyzer.Core.Services.Edition.StationPosture module, int tab) =>
            module == LogAnalyzer.Core.Services.Edition.StationPosture.Standalone || tab == LogAnalyzer.Core.Services.Edition.RoleProfiles.TabLocalAccounts;

        private AdReportHeader AdReportHeaderNow() => new(
            AdReportMarking.Trim(),
            System.Environment.MachineName,
            LogAnalyzer.Dfir.Reporting.ReportHeaderProfile.Load(null, out _).Unit,
            LogAnalyzer.Dfir.Auth.OperatorIdentity.WhoDomainQualified,
            NetworkStation: LogAnalyzer.Core.Services.Edition.StationPostureContext.Current != LogAnalyzer.Core.Services.Edition.StationPosture.Standalone);
    }
}
