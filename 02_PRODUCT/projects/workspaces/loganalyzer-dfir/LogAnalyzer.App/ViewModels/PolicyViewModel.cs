using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Policy;
using LogAnalyzer.Dfir.Windows.Policy;
using Microsoft.Win32;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>
    /// "Politici": opens an owner policy (native or imported from GPO/LGPO/INF/audit.csv), takes it through the lifecycle and
    /// applies an approved policy only after the operator confirms the exact plan. Every step runs as the Windows account
    /// of this process; approval must come from another application account in the same Windows account (same policy store).
    /// </summary>
    /// <summary>One registered policy as the library list shows it (2026-10-23: an earlier import must stay visible after a restart).</summary>
    public sealed record PolicyLibraryItem(string Id, string Version, string Title, string StateText, string DateText, string? LibraryPath)
    {
        public bool CanOpen => LibraryPath is not null;
        public string Name => string.IsNullOrWhiteSpace(Title) ? Id : Title;
        public string Summary => $"{Name} · versiunea {Version} · {StateText} · {DateText}";

        public static string StateName(PolicyStatus s) => PolicyWords.State(s);
    }

    public partial class PolicyViewModel : ObservableObject
    {
        /// <summary>The policies registered in the store, newest first; filled from the store at start and after every step.</summary>
        public ObservableCollection<PolicyLibraryItem> Library { get; } = new();
        public bool HasLibrary => Library.Count > 0;
        /// <summary>The „Ce este / de ce contează / primul pas” card: only when nothing is open and the library is empty.</summary>
        public bool NothingOpenAndLibraryEmpty => NothingOpen && !HasLibrary;
        [ObservableProperty] private string _libraryNote = "";

        private void RefreshLibrary()
        {
            Library.Clear();
            try
            {
                foreach (var e in _bench.LibraryEntries())
                    Library.Add(new PolicyLibraryItem(e.Id, e.Version, e.Title, PolicyLibraryItem.StateName(e.Status),
                        e.LastChangeUtc is { } at ? StationClock.Shown(at, "dd.MM.yyyy HH:mm") : "—", e.LibraryPath));
                LibraryNote = Library.Count == 0 ? "" : $"Biblioteca are {RoText.Count(Library.Count, "politică înregistrată", "politici înregistrate")}. Alegeți una ca să o redeschideți.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { LibraryNote = "Biblioteca de politici nu a putut fi citită: " + ErrorText.Of(ex); }
            OnPropertyChanged(nameof(HasLibrary));
            OnPropertyChanged(nameof(NothingOpenAndLibraryEmpty));
            OnPropertyChanged(nameof(WaitingLine));
        }

        [RelayCommand]
        private void OpenLibraryEntry(PolicyLibraryItem? item)
        {
            if (item is null) return;
            if (item.LibraryPath is null) { Status = $"Copia din bibliotecă a politicii {item.Id} nu mai există; deschideți din nou fișierul sau backup-ul."; return; }
            Open(item.LibraryPath);
        }

        private readonly LogAnalyzer.Dfir.Windows.Policy.IRegistryValueWriter? _registryWriter;
        private PolicyWorkbench _bench;
        private PolicyDocument? _policy;
        private PolicyPlan? _plan;

        public ObservableCollection<ControlPlan> PlanRows { get; } = new();
        public ObservableCollection<string> Unsupported { get; } = new();
        public ObservableCollection<PolicyTransition> History { get; } = new();
        public ObservableCollection<ControlResult> Results { get; } = new();
        public ObservableCollection<LogAnalyzer.Dfir.Compliance.ControlAssessment> Compliance { get; } = new();

        [ObservableProperty] private string _storeRoot = PolicyWorkbench.DefaultRoot;
        [ObservableProperty] private string _policyInfo = "Nicio politică deschisă.";
        [ObservableProperty] private string _approvalReason = "";
        [ObservableProperty] private string _planSummary = "";
        [ObservableProperty] private bool _isBusy;
        [ObservableProperty] private string _status = LogAnalyzer.UI.Services.LanguageLevelState.Instance.IsExpert
            ? "Deschideți o politică (.lapolicy/.yaml/.json, Registry.pol, .inf, audit.csv, text LGPO sau backup GPO). Nimic nu se aplică fără aprobare și confirmarea planului."
            : "Deschideți politica primită. Nimic nu se aplică fără aprobare și confirmarea planului.";

        /// <summary>No policy is open: the page then shows the "Ce este / de ce contează / primul pas" panel (row 17).</summary>
        public bool NothingOpen => _policy is null;
        public string Operator => _bench.Operator;

        // Owner 2026-10-11: one "next step" with its reason, instead of ten buttons the operator has to know the order of.
        [ObservableProperty] private PolicyNextStep _nextStep = PolicyNextStep.For(false, null, "", false, false, 0, false);
        partial void OnApprovalReasonChanged(string value) => UpdateNextStep();

        private void UpdateNextStep()
        {
            NextStep = PolicyNextStep.For(_policy is not null, _policy is null ? null : _bench.Store.Get(_policy), _policy is null ? "" : _bench.Operator,
                                          !string.IsNullOrWhiteSpace(ApprovalReason), PlanIsForOpened, _plan?.ToChange ?? 0, _registryWriter is not null,
                                          ApplyBlockedReason.Length > 0 ? ApplyBlockedReason : null, _plan?.Unreadable ?? 0, _plan?.Controls.Count ?? 0);
            NotifyReview();
        }

        /// <summary>Why „Aplică planul…” is off, or empty. Computed when the policy or its state changes, not at every keystroke.</summary>
        [ObservableProperty] private string _applyBlockedReason = "";
        public bool CanApply => ApplyBlockedReason.Length == 0;
        partial void OnApplyBlockedReasonChanged(string value) => OnPropertyChanged(nameof(CanApply));

        private void UpdateApplyBlock() =>
            ApplyBlockedReason = _policy is null ? ""
                : _edition is not null && !_edition.Has(LogAnalyzer.Core.Services.Edition.EditionFeature.PolicyApply) ? ApplyNotInThisModule
                : _bench.ApplyRefusal(_policy) ?? "";

        [RelayCommand]
        private async Task DoNextStep()
        {
            switch (NextStep.Kind)
            {
                case PolicyStepKind.Open: OpenFile(); break;
                case PolicyStepKind.Register: Register(); break;
                case PolicyStepKind.Validate: Validate(); break;
                case PolicyStepKind.DryRun: await DryRun(); break;
                case PolicyStepKind.Approve: if (NextStep.CanAct) Approve(); else Status = NextStep.Text; break;
                case PolicyStepKind.ComputePlan: await ComputePlan(); break;
                case PolicyStepKind.Apply: ApplyPlan(); break;
                case PolicyStepKind.Assess: await AssessAgainstPolicy(); break;
                default: Status = NextStep.Text; break;
            }
            UpdateNextStep();
        }

        // Plain-language explanation of the selected plan row (owner 2026-10-12: „ce face fiecare politică în parte"): what the setting does, why it
        // matters on an isolated station, the recommended value, what the opened policy requires, what the current value means and where it is set.
        [ObservableProperty] private ControlPlan? _selectedPlanRow;
        [ObservableProperty] private PolicySettingExplanation? _selectedSettingExplanation;
        public bool HasSelectedSetting => SelectedSettingExplanation is not null;
        partial void OnSelectedPlanRowChanged(ControlPlan? value) =>
            SelectedSettingExplanation = value is null ? null : PolicySettingCatalogue.Explain(value);
        partial void OnSelectedSettingExplanationChanged(PolicySettingExplanation? value) => OnPropertyChanged(nameof(HasSelectedSetting));

        [RelayCommand]
        private void CopyExplanation()
        {
            if (SelectedSettingExplanation is null) { Status = "Alegeți întâi o setare din plan."; return; }
            try
            {
                if (LogAnalyzer.UI.Services.ExportAudit.Clipboard(LogAnalyzer.UI.Services.ExportAudit.LiveCaseId, "policy_setting_explanation", SelectedSettingExplanation.ToPlainText()) is { } refused) { Status = refused; return; }
                Status = "Explicația a fost copiată; o puteți lipi în procesul-verbal.";
            }
            catch (System.Runtime.InteropServices.COMException) { Status = "Clipboard-ul este ocupat de alt program; încercați din nou."; }
        }

        /// <param name="registryWriter">Null in the classified edition: policies can be opened, validated and compared but not applied to the registry.</param>
        /// <summary>Master plan 6.12: the offline threat-intelligence packages of the station, on this page because they are station configuration.</summary>
        public ThreatIntelPackagesViewModel ThreatIntel { get; } = new();

        public PolicyViewModel(LogAnalyzer.Dfir.Windows.Policy.IRegistryValueWriter? registryWriter = null,
                               LogAnalyzer.Core.Services.Edition.IEditionProfile? edition = null)
        {
            _edition = edition;
            _registryWriter = registryWriter;
            _bench = NewBench(null);
            try { RefreshLibrary(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* the list is a convenience */ }
        }

        private readonly LogAnalyzer.Core.Services.Edition.IEditionProfile? _edition;
        public const string ApplyNotInThisModule = "Modulul Insula nu aplică politici și nu le anulează: aici politica se deschide, se verifică și se compară cu stația. Modificările se fac manual.";

        /// <summary>Changing the station with a policy exists only where the edition has it (<see cref="LogAnalyzer.Core.Services.Edition.EditionFeature.PolicyApply"/>).</summary>
        private bool ApplyRefused()
        {
            if (_edition is null || _edition.Has(LogAnalyzer.Core.Services.Edition.EditionFeature.PolicyApply)) return false;
            Status = ApplyNotInThisModule;
            return true;
        }

        private PolicyWorkbench NewBench(string? root) =>
            new(root, LogAnalyzer.Dfir.Windows.Policy.WindowsSettingProviders.All(_registryWriter));

        partial void OnStoreRootChanged(string value)
        {
            try { _bench = NewBench(value); Refresh(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { Status = "Depozitul nu poate fi citit: " + ErrorText.Of(ex); }
        }

        [RelayCommand]
        private void OpenFile()
        {
            var dlg = new OpenFileDialog
            {
                Title = "Deschideți o politică",
                Filter = "Politici (*.lapolicy;*.yaml;*.yml;*.json;*.pol;*.inf;*.csv;*.txt;*.zip)|*.lapolicy;*.yaml;*.yml;*.json;*.pol;*.inf;*.csv;*.txt;*.zip|Toate fișierele|*.*",
            };
            if (dlg.ShowDialog() == true) Open(dlg.FileName);
        }

        [RelayCommand]
        private void OpenFolder()
        {
            var dlg = new OpenFolderDialog { Title = "Alegeți folderul unui backup GPO" };
            if (dlg.ShowDialog() == true) Open(dlg.FolderName);
        }

        /// <summary>A native policy file is only read; every other format (or a GPO backup folder) is imported, which writes a copy in the library.</summary>
        public static bool OpeningWrites(string path) =>
            Directory.Exists(path) || Path.GetExtension(path).ToLowerInvariant() is not (".lapolicy" or ".yaml" or ".yml" or ".json");

        private void Open(string path)
        {
            if (OpeningWrites(path) && !LogAnalyzer.Core.Services.LicenseGate.RequireWritable(out var licenseRefusal)) { Status = licenseRefusal; return; }
            Import(path);
        }

        /// <summary>The plan read for a tested or approved policy just opened, so that whoever approves or applies sees the settings at once.</summary>
        public Task Opening { get; private set; } = Task.CompletedTask;

        private void Import(string path)
        {
            var before = _policy;
            ImportStep(path);
            if (!ReferenceEquals(before, _policy)) Opening = ShowOpenedPlan();
        }

        private void ImportStep(string path) => Step(() =>
        {
            var opened = _bench.Open(path);
            _policy = opened.Policy;
            _plan = null;
            Unsupported.Clear();
            foreach (var u in opened.Unsupported) Unsupported.Add(u);
            PlanRows.Clear();
            Results.Clear();
            PlanSummary = "";
            ApprovalReason = "";
            ConformityLine = "";
            return $"Deschisă: {RoText.Count(opened.Policy.Controls.Count, "setare", "setări")}, {RoText.Count(opened.Unsupported.Count, "element neacceptat (listat)", "elemente neacceptate (listate)")}. {(OpeningWrites(path) ? "Copie în bibliotecă" : "Fișier")}: {opened.LibraryPath}";
        });

        [RelayCommand] private void Register() => WithPolicy(p => { _bench.Register(p); return "Înregistrată ca ciornă."; });
        [RelayCommand] private void Validate() => WithPolicy(p => { _bench.Validate(p); return "Validare structurală trecută: politica este „Validată”."; });

        [RelayCommand]
        private async Task DryRun()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.RequireWritable(out var licenseRefusal)) { Status = licenseRefusal; return; }   // marks the policy TESTED in the store
            if (_policy is null) { Status = "Ca să faceți acest pas, deschideți întâi politica: butonul „Deschide politica…” de sus."; return; }
            var p = _policy;
            IsBusy = true;
            try
            {
                var plan = await Task.Run(() => _bench.Plan(p));
                if (!ReferenceEquals(p, _policy)) return;
                ShowPlan(plan);
                Step(() => { _bench.Store.MarkTested(p, _bench.Operator, plan.Controls.Count - plan.Unreadable, plan.Unreadable); return "Rulare de probă: toate setările au fost citite. Politica este „Testată”.";});
            }
            finally { IsBusy = false; }
        }

        [RelayCommand]
        private void Approve()
        {
            if (_policy is not null && !PlanIsForOpened)
            {
                Status = "Calculați întâi planul („Calculează planul”): se aprobă numai o politică ale cărei setări le-ați văzut.";
                return;
            }
            WithPolicy(p => { _bench.Approve(p, ApprovalReason); return $"Aprobată de {_bench.Operator}. Aplicarea planului o face alt administrator."; });
        }

        [RelayCommand]
        private async Task ComputePlan()
        {
            if (_policy is null) { Status = "Ca să faceți acest pas, deschideți întâi politica: butonul „Deschide politica…” de sus."; return; }
            var p = _policy;
            IsBusy = true;
            try
            {
                var plan = await Task.Run(() => _bench.Plan(p));
                if (!ReferenceEquals(p, _policy)) return;
                ShowPlan(plan);
                Status = $"Plan calculat (doar citire). SHA-256 plan: {plan.Sha256[..16]}…";
            }
            finally { IsBusy = false; }
        }

        [RelayCommand]
        private void ApplyPlan()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.RequireWritable(out var licenseRefusal)) { Status = licenseRefusal; return; }
            if (ApplyRefused()) return;
            if (_policy is not null)
            {
                // refused before the question: nobody is asked to confirm a change that cannot be made
                UpdateApplyBlock();
                if (ApplyBlockedReason.Length > 0) { Status = ApplyBlockedReason; UpdateNextStep(); return; }
            }
            if (_policy is null || _plan is null) { Status = "Ca să aplicați, calculați întâi planul: butonul „Calculează planul” arată exact ce se va schimba."; return; }
            if (_plan.ToChange == 0) { Status = "Planul nu are nicio modificare de aplicat."; return; }
            var text = $"Se vor modifica {RoText.Count(_plan.ToChange, "setare", "setări")} pe {_plan.Station} ca {_bench.Operator}.\n" +
                       $"Politica {_plan.PolicyId} {_plan.PolicyVersion}\nSHA-256 politică: {_plan.PolicySha256}\nSHA-256 plan: {_plan.Sha256}\n\n" +
                       string.Join("\n", _plan.Controls.Where(c => c.Action == PlannedAction.Set).Take(15).Select(c => $"• {c.Setting.Display}: {c.Reason}")) +
                       (_plan.ToChange > 15 ? $"\n… și încă {_plan.ToChange - 15}" : "") + "\n\nConfirmați aplicarea exact a acestui plan?";
            if (MessageBox.Show(text, "Confirmare aplicare politică", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            { Status = "Aplicare anulată de operator."; return; }
            var plan = _plan;
            WithPolicy(p =>
            {
                var exec = _bench.Apply(p, plan, plan.Sha256);
                ShowResults(exec);
                _plan = null;
                ConformityLine = "";
                PlanSummary = "Tabelul „Plan” de mai jos este cel dinaintea aplicării.";
                return $"Execuția {exec.ExecutionId}: {PolicyWords.Execution(exec.Status)}; politica {(exec.PolicyCompliantAfter ? "este" : "NU este")} integral conformă după re-citire.";
            });
            if (_plan is null) Opening = ShowOpenedPlan(afterChange: true);
        }

        [RelayCommand]
        private void RollbackLast()
        {
            if (ApplyRefused()) return;
            var changed = false;
            WithPolicy(p =>
            {
                var said = RollbackConfirmed(p, out changed);
                if (changed) { _plan = null; ConformityLine = ""; PlanSummary = "Tabelul „Plan” de mai jos este cel dinaintea anulării."; }
                return said;
            });
            if (changed) Opening = ShowOpenedPlan(afterChange: true);
        }

        private string RollbackConfirmed(PolicyDocument p, out bool changed)
        {
            changed = false;
            var last = _bench.Executions(p).FirstOrDefault(e => e.Kind == "apply") ?? throw new PolicyLifecycleException("Nu există nicio aplicare a acestei politici.");
            if (MessageBox.Show(RollbackQuestion(p, last), "Anularea aplicării", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                return "Nu s-a anulat nimic.";
            var rb = _bench.Rollback(p, last.ExecutionId);
            changed = true;
            ShowResults(rb);
            return $"Anularea aplicării ({rb.ExecutionId}): {PolicyWords.Execution(rb.Status)}.";
        }

        [RelayCommand] private Task AssessAgainstPolicy() => Assess(null);

        [RelayCommand]
        private async Task AssessAgainstBenchmark()
        {
            var dlg = new OpenFileDialog { Title = "Maparea benchmark → controale de politică (YAML)", Filter = "Mapare (*.yaml;*.yml)|*.yaml;*.yml|Toate fișierele|*.*" };
            if (dlg.ShowDialog() == true) await Assess(dlg.FileName);
        }

        private async Task Assess(string? mapping)
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.RequireWritable(out var licenseRefusal)) { Status = licenseRefusal; return; }
            if (_policy is null) { Status = "Ca să faceți acest pas, deschideți întâi politica: butonul „Deschide politica…” de sus."; return; }
            var p = _policy;
            IsBusy = true;
            try
            {
                var (a, assessmentPath, oscalPath) = await Task.Run(() => _bench.Assess(p, mapping));
                Compliance.Clear();
                foreach (var c in a.Controls.OrderBy(c => c.Result == LogAnalyzer.Dfir.Compliance.ComplianceResult.Satisfied).ThenBy(c => c.BenchmarkControl))
                    Compliance.Add(mapping is null ? c with { Title = SettingName(p, c.BenchmarkControl) } : c);
                ConformityLine = Verdict(a, mapping is null);
                Status = LogAnalyzer.UI.Services.LanguageLevelState.Instance.IsExpert
                    ? $"{a.Statement} Probe: {assessmentPath}; OSCAL: {Path.GetFileName(oscalPath)}"
                    : "Dovada verificării a fost salvată în folderul de probe al politicilor.";
            }
            catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException or PolicyLifecycleException or YamlDotNet.Core.YamlException)
            {
                Status = "Oprit: " + ErrorText.Of(ex);
            }
            finally { IsBusy = false; }
        }

        [RelayCommand]
        private void OpenEvidenceFolder()
        {
            Directory.CreateDirectory(_bench.EvidenceDir);
            if (LogAnalyzer.UI.Services.ShellOpen.OpenFolder(_bench.EvidenceDir) is { } notOpened) Status = notOpened;
        }

        private void ShowPlan(PolicyPlan plan)
        {
            _plan = plan;
            PlanRows.Clear();
            foreach (var c in plan.Controls) PlanRows.Add(c);
            SelectedPlanRow = PlanRows.FirstOrDefault();
            UpdateNextStep();
            PlanSummary = $"Conforme {plan.Compliant} · de modificat {plan.ToChange} · manual {plan.Manual} · necitite {plan.Unreadable}";
        }

        private void ShowResults(ExecutionRecord e)
        {
            Results.Clear();
            foreach (var r in e.Results) Results.Add(_policy is null ? r : r with { Setting = SettingName(_policy, r.ControlId, r.Setting) });
        }

        private void WithPolicy(Func<PolicyDocument, string> action)
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.RequireWritable(out var licenseRefusal)) { Status = licenseRefusal; return; }
            if (_policy is null) { Status = "Ca să faceți acest pas, deschideți întâi politica: butonul „Deschide politica…” de sus."; return; }
            var p = _policy;
            Step(() => action(p));
        }

        private void Step(Func<string> action)
        {
            try { Status = action(); }
            catch (Exception ex) when (ex is PolicyLifecycleException or LogAnalyzer.Dfir.Auth.HostChangeNotAuthorizedException or FormatException or InvalidDataException or NotSupportedException or IOException
                                          or UnauthorizedAccessException or YamlDotNet.Core.YamlException)
            {
                Status = "Oprit: " + ErrorText.Of(ex);
            }
            Refresh();
        }

        private void Refresh()
        {
            OnPropertyChanged(nameof(Operator));
            UpdateApplyBlock();
            UpdateNextStep();
            History.Clear();
            OnPropertyChanged(nameof(NothingOpen));
            RefreshLibrary();
            if (_policy is null) { PolicyInfo = "Nicio politică deschisă."; return; }
            var rec = _bench.Store.Get(_policy);
            if (rec is not null) foreach (var h in rec.History) History.Add(h);
            PolicyInfo = $"{_policy.Id} {_policy.Version} — {_policy.Title} · autor {_policy.Author} · SHA-256 {_policy.Sha256[..16]}… · " +
                         $"stare: {(rec is null ? "neînregistrată" : PolicyWords.State(rec.Status))}" +
                         (rec?.RegisteredBy is { } by ? $" · înregistrată de {by}" : "");
        }
    }
}
