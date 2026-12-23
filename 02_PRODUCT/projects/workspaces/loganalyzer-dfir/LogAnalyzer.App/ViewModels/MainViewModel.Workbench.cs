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

        /// <summary>The largest evidence file the YARA test of this page reads (the whole file is held in memory).</summary>
        internal const long MaxWorkbenchFileBytes = 64L * 1024 * 1024;

        /// <summary>The evidence files the YARA test reads, and the sentence that names every file left out and why (none is dropped silently).</summary>
        internal static (IReadOnlyList<EvidenceItem> Files, string Note) WorkbenchFiles(IReadOnlyList<EvidenceItem> all, Func<EvidenceItem, long?> sizeOf)
        {
            var files = new List<EvidenceItem>();
            var left = new List<string>();
            foreach (var e in all)
            {
                var size = sizeOf(e);
                if (size is <= MaxWorkbenchFileBytes) { files.Add(e); continue; }
                left.Add(size is not { } n ? $"{e.EvidenceId} {e.OriginalName}: fișierul nu se găsește în dosarul cazului"
                    : $"{e.EvidenceId} {e.OriginalName}: {(n + 1024 * 1024 - 1) / (1024 * 1024)} MB, peste limita de 64 MB a acestei pagini"
                      + (n <= RuleEngineLimit ? "; în investigația completă YARA citește fișiere de cel mult 256 MB" : "; este și peste limita de 256 MB a investigației complete"));
            }
            return (files, left.Count == 0 ? "" : $"{Environment.NewLine}Nu sunt testate aici ({left.Count}):{Environment.NewLine}{string.Join(Environment.NewLine, left)}");
        }

        private const long RuleEngineLimit = DetectionEngine.MaxYaraFileBytes;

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
                            try
                            {
                                (files, note) = WorkbenchFiles(ws.LoadEvidence(), e => ws.TryFullPath(e.StoredPath, out var p) && File.Exists(p) ? new FileInfo(p).Length : null);
                            }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { note = $" Fișierele probă nu au putut fi citite ({LogAnalyzer.Dfir.Language.ErrorText.Of(ex).TrimEnd('.')})."; }
                        }
                        var corpus = $"Date testate: cazul {ws.Info.CaseId}, {LogAnalyzer.Dfir.Language.RoText.Count(open.Timeline.Count, "eveniment", "evenimente")} din cronologie"
                            + (kind == RuleLabKind.Yara ? $", {LogAnalyzer.Dfir.Language.RoText.Count(files.Count, "fișier probă", "fișiere probă")} de cel mult 64 MB" : "") + "." + note;
                        return RuleWorkbench.Run(kind, name, text, open.Timeline, files, e => File.ReadAllBytes(ws.FullPath(e.StoredPath)), corpus, fromCase: true, ct);
                    }
                    var timeline = RuleWorkbench.ToTimeline(_databaseService.GetEvents(RuleWorkbench.MaxEvents, 0, null, null, null, ct));
                    int total = _databaseService.GetEventsCount(null, null, null, ct);
                    var session = $"Date testate: {LogAnalyzer.Dfir.Language.RoText.Number(timeline.Count)} din {LogAnalyzer.Dfir.Language.RoText.Count(total, "eveniment", "evenimente")} din baza de lucru a aplicației (niciun caz deschis; cele mai recente, cel mult {LogAnalyzer.Dfir.Language.RoText.Number(RuleWorkbench.MaxEvents)}), "
                        + $"din care {LogAnalyzer.Dfir.Language.RoText.Number(timeline.Count(e => e.Source != "Import"))} au canal de jurnal, singurele pe care o regulă Sigma le poate citi.";
                    return RuleWorkbench.Run(kind, name, text, timeline, [], _ => [], session, fromCase: false, ct);
                }, ct);
            }
            catch (OperationCanceledException) { result = new("Testul a fost oprit; nu există rezultat.", "", true); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { result = new($"Testul nu a putut fi făcut: {LogAnalyzer.Dfir.Language.ErrorText.Of(ex)}", "", true); }
            if (text != WorkbenchRuleContent) return;   // the text changed while the test ran
            WorkbenchStatusMessage = result.Status;
            WorkbenchCompileResult = result.Details;
        }
    }
}
