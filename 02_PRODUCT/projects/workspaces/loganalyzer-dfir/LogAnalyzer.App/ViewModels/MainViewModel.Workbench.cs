using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogAnalyzer.Dfir.Detection;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>Page „Amenințări și detecții”: the rule is loaded and run by the same Rule Lab as on a case.</summary>
    public partial class MainViewModel
    {
        [ObservableProperty] private string _workbenchRuleContent = "";
        [ObservableProperty] private string _workbenchRuleName = "regula_de_test";
        [ObservableProperty] private int _workbenchKindIndex;
        [ObservableProperty] private string _workbenchStatusMessage = "Scrieți, lipiți sau alegeți o regulă, apoi apăsați „Testează regula”.";
        [ObservableProperty] private string _workbenchCompileResult = "";
        [ObservableProperty] private WorkbenchRule? _selectedWorkbenchRule;
        private List<WorkbenchRule>? _workbenchRules;

        public IReadOnlyList<string> WorkbenchRuleKinds { get; } = ["Sigma", "YARA", "IOC (listă CSV)"];

        public IReadOnlyList<WorkbenchRule> WorkbenchRules => _workbenchRules ??= RuleWorkbench.Catalog([Path.Combine(AppContext.BaseDirectory, "Rules")]);

        partial void OnSelectedWorkbenchRuleChanged(WorkbenchRule? value)
        {
            if (value is null) return;
            WorkbenchKindIndex = value.KindIndex;
            WorkbenchRuleName = value.FileStem;
            WorkbenchRuleContent = value.Text;
        }

        // a result belongs to the text it was computed from
        partial void OnWorkbenchRuleContentChanged(string value)
        {
            WorkbenchStatusMessage = "Regula netestată în forma de acum.";
            WorkbenchCompileResult = "";
        }

        [RelayCommand(IncludeCancelCommand = true)]
        private async Task TestWorkbenchRule(CancellationToken ct)
        {
            var (name, text) = (WorkbenchRuleName, WorkbenchRuleContent);
            var kind = WorkbenchKindIndex switch { 1 => RuleLabKind.Yara, 2 => RuleLabKind.Ioc, _ => RuleLabKind.Sigma };
            var open = Investigation.CurrentResult;
            WorkbenchStatusMessage = "Se testează regula…";
            WorkbenchCompileResult = "";
            WorkbenchResult result;
            try
            {
                result = await Task.Run(() =>
                {
                    if (open?.Case is { } ws)
                    {
                        IReadOnlyList<EvidenceItem> files = [];
                        var note = "";
                        if (kind == RuleLabKind.Yara)
                        {
                            try { files = ws.LoadEvidence().Where(e => ws.TryFullPath(e.StoredPath, out var p) && File.Exists(p) && new FileInfo(p).Length <= 64L * 1024 * 1024).ToList(); }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { note = $" Fișierele probă nu au putut fi citite ({ex.Message})."; }
                        }
                        var corpus = $"Date testate: cazul {ws.Info.CaseId}, {open.Timeline.Count:N0} evenimente din cronologie"
                            + (kind == RuleLabKind.Yara ? $", {files.Count} fișiere probă de cel mult 64 MB" : "") + "." + note;
                        return RuleWorkbench.Run(kind, name, text, open.Timeline, files, e => File.ReadAllBytes(ws.FullPath(e.StoredPath)), corpus, fromCase: true, ct);
                    }
                    var timeline = RuleWorkbench.ToTimeline(_databaseService.GetEvents(RuleWorkbench.MaxEvents, 0, null, null, null));
                    int total = _databaseService.GetEventsCount(null, null, null);
                    var session = $"Date testate: {timeline.Count:N0} din {total:N0} evenimente din baza de lucru a aplicației (niciun caz deschis; cele mai recente, cel mult {RuleWorkbench.MaxEvents:N0}), "
                        + $"din care {timeline.Count(e => e.Source != "Import"):N0} au canal de jurnal, singurele pe care o regulă Sigma le poate citi.";
                    return RuleWorkbench.Run(kind, name, text, timeline, [], _ => [], session, fromCase: false, ct);
                }, ct);
            }
            catch (OperationCanceledException) { result = new("Testul a fost oprit; nu există rezultat.", "", true); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { result = new($"Testul nu a putut fi făcut: {ex.Message}", "", true); }
            if (text != WorkbenchRuleContent) return;   // the text changed while the test ran
            WorkbenchStatusMessage = result.Status;
            WorkbenchCompileResult = result.Details;
        }
    }
}
