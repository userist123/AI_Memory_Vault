using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogAnalyzer.Core.Services.Connectivity;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Windows.Audit;
using LogAnalyzer.Dfir.Windows.Domain;
using Microsoft.Win32;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>"Investigație domeniu și e-mail": live AD inventory and checks, one-user investigation, mailbox analysis.</summary>
    public partial class DomainInvestigationViewModel : ObservableObject
    {
        private DomainSnapshot? _snapshot;
        private UserInvestigationResult? _user;
        /// <summary>What the last user investigation read; the report describes that run, not what the fields say now.</summary>
        private UserInvestigationCoverage? _coverage;
        private MailInvestigationResult? _mail;

        private const int MaxMailShown = 5000, MaxMailPrinted = 2000;

        public ObservableCollection<ControlCheck> DomainChecks { get; } = new();
        public ObservableCollection<ActionEntry> UserTimeline { get; } = new();
        public ObservableCollection<ControlCheck> MailChecks { get; } = new();
        public ObservableCollection<MailMessage> MailMessages { get; } = new();

        [ObservableProperty] private string _domainServer = "";
        [ObservableProperty] private string _domainStatus;
        [ObservableProperty] private string _userName = "";
        [ObservableProperty] private string _domainControllers = "";
        [ObservableProperty] private int _days = 30;
        [ObservableProperty] private string _userSummary = "";
        /// <summary>Why the table of one user is empty: nothing was searched yet, nothing could be read, or nothing was found in what was read (T11-26).</summary>
        [ObservableProperty] private string _userTimelineHint = NoUserYetHint;
        internal const string NoUserYetHint = "Nicio acțiune în tabel. Scrieți numele contului la „Utilizator” și apăsați „Investighează utilizatorul”.";
        [ObservableProperty] private string _mailbox = "";
        [ObservableProperty] private string _internalDomains = "";
        [ObservableProperty] private string _mailSummary = "";
        [ObservableProperty] private string _status = "";
        [ObservableProperty] private bool _isBusy;

        public bool NetworkAllowed => !AppModeContext.IsAirGapped;
        /// <summary>Exchange Online is on the internet: only the Internet edition offers its script.</summary>
        public bool OnlineScriptAllowed => StationPostureContext.Current == StationPosture.Internet;
        public string OnPremScriptLabel => OnlineScriptAllowed ? "1b. Script Exchange local" : "1. Script Exchange local";
        [ObservableProperty] private int _selectedSection;
        // T6-24: the message of one tab (an Active Directory that could not be read) does not stay under another
        partial void OnSelectedSectionChanged(int value) { if (!IsBusy) Status = ""; }

        /// <summary>A station in no domain and no controller written: said first, with what can be done instead; null otherwise.</summary>
        internal static string? NoDomainLine(bool joined, string server) => joined || !string.IsNullOrWhiteSpace(server) ? null
            : "Stația nu face parte dintr-un domeniu, deci nu există un Active Directory de citit. Dacă rețeaua are un controler de domeniu, scrieți numele lui în câmpul „Controler de domeniu”. " +
              "Altfel, conturile acestei stații se verifică din „Control stație” și din „Conturi locale și USB”.";
        public string OnlineScriptNote => OnlineScriptAllowed ? "" : "Scriptul pentru Exchange Online există numai în ediția Continent: această ediție nu lucrează cu servicii din internet.";
        public string ModeNote => NetworkAllowed
            ? "Modul rețea: interogările către controlerele de domeniu sunt permise (citire, cu contul Windows curent)."
            : "Modul izolat de rețea: interogările de rețea (LDAP, jurnale de pe controlere) sunt blocate. Modul rețea vine doar din politica semnată a stației (o emite administratorul); argumentele de pornire nu îl schimbă. Analiza e-mailului din fișiere exportate funcționează.";

        public DomainInvestigationViewModel()
        {
            _domainStatus = DirectoryCollector.IsDomainJoined(out var d) ? $"Stația face parte din domeniul {d}." : "Stația NU face parte dintr-un domeniu; indicați un controler de domeniu dacă e cazul.";
            if (DirectoryCollector.IsDomainJoined(out var dom)) InternalDomains = dom;
        }

        [RelayCommand]
        private async Task InventoryDomain()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.CollectLan, out var licenseRefusal)) { Status = licenseRefusal; return; }
            if (NetworkAllowed && NoDomainLine(DirectoryCollector.IsDomainJoined(out _), DomainServer) is { } noDomain) { Status = noDomain; return; }
            if (LogAnalyzer.UI.Services.LiveCase.GetConfirmed() is null) { Status = LogAnalyzer.UI.Services.LiveCase.ScopeRequiredMessage; return; }
            IsBusy = true;
            Status = "Se citește Active Directory…";
            try
            {
                var server = string.IsNullOrWhiteSpace(DomainServer) ? null : DomainServer.Trim();
                _snapshot = await Task.Run(() => DirectoryCollector.Collect(server));
                var checks = DomainEvaluator.Evaluate(_snapshot);
                DomainChecks.Clear();
                foreach (var c in checks.OrderBy(c => c.Status == ControlStatus.Neconform ? 0 : c.Status == ControlStatus.DeVerificat ? 1 : 2)) DomainChecks.Add(c);
                DomainControllers = string.Join(", ", _snapshot.Computers.Where(c => c.IsDomainController).Select(c => c.SamAccountName.TrimEnd('$')));
                DomainStatus = $"{_snapshot.DomainName}: {_snapshot.Users.Count} utilizatori, {_snapshot.Computers.Count} calculatoare, server {_snapshot.Server}.";
                var inventory = Save("domain_inventory", new { _snapshot, checks });
                // The inventory goes into the Evidence Graph; every edge points back at the stored inventory.
                var graph = LogAnalyzer.Dfir.Windows.Domain.DomainGraph.Build(_snapshot, checks, inventory.EvidenceId);
                var (graphJson, _) = graph.Snapshot(LogAnalyzer.UI.Services.LiveCase.Get().Info.CaseId);
                SaveText("domain_graph", graphJson, inventory.EvidenceId);
                Status = $"Inventar complet: {checks.Count(c => c.Status == ControlStatus.Neconform)} NECONFORM, {checks.Count(c => c.Status == ControlStatus.DeVerificat)} DE VERIFICAT. " +
                         $"Graf: {graph.Entities.Count} entități, {graph.Relationships.Count} relații.";
            }
            catch (NetworkBlockedException ex) { Status = ex.Message + " " + ModeNote; }
            // any failure of the collector is a message on the page, never a closed application (lab VM 2026-11-07: an unbindable COM call closed it)
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // lab VM 2026-11-07: the English Windows message alone did not say what to do; the usual cause is the app running under a local account
                bool local = Environment.UserDomainName.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase);
                Status = "Active Directory nu a putut fi citit. " +
                         (local ? $"Aplicația citește domeniul cu contul Windows cu care rulează, iar „{Environment.UserName}” este un cont local al acestui calculator, nu al domeniului: porniți aplicația cu un cont al domeniului (clic dreapta pe aplicație, „Executare ca alt utilizator”). "
                                : "Verificați că stația vede controlerul de domeniu (rețea, DNS) sau scrieți numele lui în câmpul „Controler de domeniu”. ") +
                         $"Detaliu tehnic: {LogAnalyzer.Dfir.Language.ErrorText.Of(ex)}";
            }
            finally { IsBusy = false; }
        }

        [RelayCommand]
        private async Task InvestigateUser()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.CollectLan, out var licenseRefusal)) { Status = licenseRefusal; return; }
            if (string.IsNullOrWhiteSpace(UserName)) { Status = "Introduceți numele de utilizator (sAMAccountName)."; return; }
            if (LogAnalyzer.UI.Services.LiveCase.GetConfirmed() is null) { Status = LogAnalyzer.UI.Services.LiveCase.ScopeRequiredMessage; return; }
            IsBusy = true;
            Status = $"Se investighează {UserName}…";
            // a run that fails leaves nothing of the previous person on the page or in the report
            _user = null;
            _coverage = null;
            UserTimeline.Clear();
            UserSummary = "";
            UserTimelineHint = NoUserYetHint;
            try
            {
                var dcs = DomainControllers.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                var until = DateTimeOffset.UtcNow;
                var since = until.AddDays(-Math.Max(1, Days));
                var name = UserName.Trim();
                _user = await Task.Run(() => UserInvestigation.Investigate(name, _snapshot, dcs, since));
                _coverage = UserInvestigationCoverage.From(_user, dcs, since, until);
                UserTimelineHint = _coverage.EmptyTimelineText() ?? _coverage.Status();
                foreach (var t in _user.Timeline.OrderByDescending(t => t.TimeUtc)) UserTimeline.Add(t);
                UserSummary = (_coverage.AnythingRead ? "" : _coverage.Status() + "\n") +
                              (_user.Account is null ? "Contul nu este în inventarul încărcat (rulați întâi inventarul domeniului).\n" : "") +
                              string.Join("\n", _user.Observations) +
                              (_user.Gaps.Count > 0 ? "\nGoluri: " + string.Join("; ", _user.Gaps.Select(g => $"{g.Artifact}: {g.Reason}")) : "");
                Save($"user_{name}", _user);
                Status = _coverage.Status();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Status = "Investigația utilizatorului nu s-a încheiat: " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex);
            }
            finally { IsBusy = false; }
        }

        [RelayCommand]
        private void GenerateOnlineScript() => SaveScript(online: true);

        [RelayCommand]
        private void GenerateOnPremScript() => SaveScript(online: false);

        private void SaveScript(bool online)
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.CollectLan, out var licenseRefusal)) { Status = licenseRefusal; return; }
            if (online && !OnlineScriptAllowed) { Status = OnlineScriptNote; return; }
            if (!Mailbox.Contains('@')) { Status = "Introduceți adresa cutiei poștale."; return; }
            var liveCase = LogAnalyzer.UI.Services.LiveCase.GetConfirmed();
            if (liveCase is null) { Status = LogAnalyzer.UI.Services.LiveCase.ScopeRequiredMessage; return; }
            var outDir = Path.Combine(liveCase.Root, "Mail", Mailbox.Replace('@', '_'));
            var start = DateTimeOffset.UtcNow.AddDays(-Math.Max(1, Days));
            var script = online ? MailInvestigation.ExchangeOnlineScript(Mailbox.Trim(), start, DateTimeOffset.UtcNow, outDir)
                                : MailInvestigation.ExchangeOnPremScript(Mailbox.Trim(), start, DateTimeOffset.UtcNow, outDir);
            var dlg = new SaveFileDialog { FileName = online ? "Investigatie_ExchangeOnline.ps1" : "Investigatie_ExchangeLocal.ps1", Filter = "PowerShell (*.ps1)|*.ps1" };
            if (dlg.ShowDialog() != true) return;
            File.WriteAllText(dlg.FileName, script, new System.Text.UTF8Encoding(true));
            Status = $"Script salvat: {dlg.FileName}. Rulați-l ca administrator de e-mail; rezultatele ajung în {outDir}. Apoi apăsați „Importă exportul”.";
        }

        [RelayCommand]
        private async Task ImportMail()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.CollectLan, out var licenseRefusal)) { Status = licenseRefusal; return; }
            if (LogAnalyzer.UI.Services.LiveCase.GetConfirmed() is null) { Status = LogAnalyzer.UI.Services.LiveCase.ScopeRequiredMessage; return; }
            var dlg = new OpenFolderDialog { Title = "Folderul cu message_trace.csv / inbox_rules.csv / mailbox_forwarding.csv" };
            if (dlg.ShowDialog() != true) return;
            var domains = InternalDomains.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (domains.Length == 0 && Mailbox.Contains('@')) domains = new[] { Mailbox.Split('@')[1] };
            IsBusy = true;
            try
            {
                _mail = await Task.Run(() => MailInvestigation.ImportAndAnalyze(dlg.FolderName, Mailbox.Trim(), domains));
                MailChecks.Clear();
                foreach (var c in _mail.Checks) MailChecks.Add(c);
                MailMessages.Clear();
                foreach (var m in _mail.Messages.OrderByDescending(m => m.TimeUtc).Take(MaxMailShown)) MailMessages.Add(m);
                MailSummary = $"{RoText.Count(_mail.Messages.Count, "mesaj", "mesaje")}, {RoText.Count(_mail.Rules.Count, "regulă", "reguli")}, {RoText.Count(_mail.Forwarding.Count, "setare de redirecționare", "setări de redirecționare")}." +
                              (_mail.Messages.Count > MaxMailShown ? $" În tabel sunt numai cele mai recente {RoText.Count(MaxMailShown, "mesaj", "mesaje")}." : "");
                Save($"mail_{Mailbox.Replace('@', '_')}", _mail);
                Status = "Export importat și analizat.";
            }
            finally { IsBusy = false; }
        }

        [RelayCommand]
        private void ExportPdf()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.CollectLan, out var licenseRefusal)) { Status = licenseRefusal; return; }
            var liveCase = LogAnalyzer.UI.Services.LiveCase.GetConfirmed();
            if (liveCase is null) { Status = LogAnalyzer.UI.Services.LiveCase.ScopeRequiredMessage; return; }
            var dlg = new SaveFileDialog { FileName = $"Investigatie_{DateTime.Now:yyyyMMdd_HHmm}.pdf", Filter = "PDF (*.pdf)|*.pdf" };
            if (dlg.ShowDialog() != true) return;
            var checks = DomainChecks.Concat(MailChecks).ToList();
            var notes = new[] { DomainStatus }.Concat(_coverage?.ReportLines() ?? []).Concat(new[] { UserSummary, MailSummary }).Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
            var header = LogAnalyzer.Dfir.Reporting.ReportHeaderProfile.Load(null, out var headerProblem);
            if (headerProblem is not null) notes.Add("Antetul unității nu a putut fi citit din configurare; raportul nu îl conține.");
            var userTable = new ChecksReportPdf.Table($"Cronologia utilizatorului {_coverage?.User}", new[] { "Ora (UTC)", "Ce", "Detalii", "Probă" },
                UserTimeline.Select(t => new[] { t.TimeUtc.ToString("yyyy-MM-dd HH:mm:ss"), t.Action, t.Detail, t.Source }).ToList(), _coverage?.EmptyTimelineText());
            var mailTable = new ChecksReportPdf.Table($"Mesaje {Mailbox} (cele mai recente întâi)", new[] { "Ora (UTC)", "Expeditor", "Destinatari", "Subiect", "IP", "Status" },
                MailMessages.Take(MaxMailPrinted).Select(m => new[] { m.TimeUtc.ToString("yyyy-MM-dd HH:mm:ss"), m.Sender, m.Recipients, m.Subject, m.ClientIp, m.Status }).ToList(), Total: _mail?.Messages.Count);
            var modeNote = ModeNote;
            if (LogAnalyzer.UI.Services.ExportAudit.Run(Path.GetFileName(liveCase.Root.TrimEnd('\\', '/')), "pdf-domain", checks.Count + userTable.Rows.Count + mailTable.Rows.Count, dlg.FileName,
                    () => ChecksReportPdf.Write(dlg.FileName, "Investigație domeniu și e-mail", modeNote, LogAnalyzer.Dfir.Case.ReportSeal.For(liveCase), liveCase.Info.Scope.Marking, header, checks, notes, userTable, mailTable)) is { } refused)
            { Status = refused; return; }
            Status = "Raport salvat: " + dlg.FileName;
            if (LogAnalyzer.UI.Services.ShellOpen.OpenDocument(dlg.FileName, /* UNC: just chosen in the dialog */ allowUnc: true) is { } notOpened) Status += " " + notOpened;
        }

        /// <summary>Results are kept in the station's case as evidence (JSON with SHA-256 and custody).</summary>
        private static LogAnalyzer.Dfir.Model.EvidenceItem Save(string name, object data) =>
            SaveText(name, JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));

        private static LogAnalyzer.Dfir.Model.EvidenceItem SaveText(string name, string json, string? parentEvidenceId = null)
        {
            var ws = LogAnalyzer.UI.Services.LiveCase.Get();
            var dir = Path.Combine(ws.Root, "Investigations");
            Directory.CreateDirectory(dir);
            var safe = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            var path = Path.Combine(dir, $"{safe}_{DateTime.UtcNow:yyyyMMdd_HHmmss}.json");
            File.WriteAllText(path, json);
            return ws.RegisterStored(path, "live:" + Environment.MachineName, "investigation", name,
                parentEvidenceId is null ? LogAnalyzer.Dfir.Model.TemporalType.CurrentSnapshot : LogAnalyzer.Dfir.Model.TemporalType.Derived,
                "DomainInvestigationViewModel", LogAnalyzer.Dfir.Model.DfirInfo.ApplicationVersion, parentEvidenceId: parentEvidenceId);
        }
    }
}
