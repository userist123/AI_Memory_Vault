using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogAnalyzer.Dfir.Detection;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>
    /// Master plan 6.8, „Laborator de reguli” tab: write or paste a Sigma, YARA or IOC rule, test it on the open case exactly as the engine would
    /// load it, keep a version as the reference and compare a new version with it, then add a rule that loads to the case's own rules.
    /// </summary>
    public partial class InvestigationViewModel
    {
        public IReadOnlyList<string> RuleKinds { get; } = ["Sigma", "YARA", "IOC (listă CSV)"];
        public ObservableCollection<string> RuleLabLines { get; } = new();
        [ObservableProperty] private int _ruleKindIndex;
        [ObservableProperty] private string _ruleName = "";
        [ObservableProperty] private string _ruleText = "";
        private const string RuleLabStart = "Scrieți sau lipiți o regulă și apăsați „Testează pe acest caz”.";
        [ObservableProperty] private string _ruleLabSummary = RuleLabStart;
        [ObservableProperty] private bool _ruleLabProblem;
        private RuleLabRun? _ruleRun, _ruleBaseline;
        private string _ruleRunText = "";

        private RuleLabKind RuleKind => RuleKindIndex switch { 1 => RuleLabKind.Yara, 2 => RuleLabKind.Ioc, _ => RuleLabKind.Sigma };

        /// <summary>Runs on a background thread: on a large case a rule takes minutes, and the page must stay usable and the test stoppable.</summary>
        [RelayCommand(IncludeCancelCommand = true)]
        private async Task TestRule(CancellationToken ct)
        {
            if (_result is not { } result) { RuleLabSummary = "Deschideți întâi un caz: regula se testează pe cronologia și probele lui."; return; }
            var (kind, name, text) = (RuleKind, RuleName, RuleText);
            RuleLabProblem = false;
            RuleLabSummary = "Se testează regula pe acest caz…";
            RuleLabLines.Clear();
            RuleLabRun run;
            try
            {
                run = await Task.Run(() =>
                {
                    var ws = result.Case;
                    IReadOnlyList<LogAnalyzer.Dfir.Model.EvidenceItem> files = [];
                    var unread = "";
                    if (kind == RuleLabKind.Yara)
                    {
                        // all of them: the lab itself says which file it could not scan and why
                        try { files = ws.LoadEvidence(); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { unread = $"Probele cazului nu au putut fi citite: {LogAnalyzer.Dfir.Language.ErrorText.Of(ex)} Regula nu a fost testată pe fișiere."; }
                    }
                    var tested = RuleLab.Test(kind, name, text, result.Timeline, files, e => File.ReadAllBytes(ws.FullPath(e.StoredPath)), ct);
                    if (unread.Length > 0) tested.Notes.Add(unread);
                    return tested;
                }, ct);
            }
            catch (OperationCanceledException) { RuleLabSummary = "Testul a fost oprit; nu există rezultat."; return; }
            catch (Exception ex) when (ex is not OutOfMemoryException) { RuleLabProblem = true; RuleLabSummary = "Testul nu a putut fi făcut: " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex); return; }
            if (!ReferenceEquals(result, _result)) { RuleLabSummary = "Între timp s-a deschis alt caz: testați regula din nou."; return; }
            _ruleRun = run;
            _ruleRunText = text;
            RuleLabProblem = !_ruleRun.Valid;
            RuleLabSummary = (RuleLabProblem ? "Refuzat: " : "Test: ") + _ruleRun.Summary + ".";
            RuleLabLines.Clear();
            foreach (var g in _ruleRun.Matches.GroupBy(m => m.EvidenceId).OrderByDescending(g => g.Count()))
                RuleLabLines.Add($"{g.Key}: {LogAnalyzer.Dfir.Language.RoText.Count(g.Count(), "potrivire", "potriviri")}");
            foreach (var m in _ruleRun.Matches.Take(300)) RuleLabLines.Add($"{LogAnalyzer.Dfir.Language.CaseClock.At(m.TimeUtc)}  {m.EvidenceId}  {m.Locator}  {LogAnalyzer.Dfir.Privacy.SecretMask.Apply(m.Match)}");
            if (_ruleRun.Matches.Count > 300) RuleLabLines.Add($"… încă {LogAnalyzer.Dfir.Language.RoText.CountFem(_ruleRun.Matches.Count - 300, "potrivire", "potriviri")}");
        }

        [RelayCommand]
        private void SaveRuleBaseline()
        {
            if (_ruleRun is not { Valid: true } || _ruleRunText != RuleText) { RuleLabSummary = "Testați întâi regula așa cum este acum; referința este ultima versiune testată fără erori."; return; }
            _ruleBaseline = _ruleRun;
            RuleLabSummary = $"Versiunea testată este acum referința ({_ruleBaseline.Summary}). Modificați regula, testați și comparați.";
        }

        [RelayCommand]
        private void CompareRuleWithBaseline()
        {
            if (_ruleBaseline is null) { RuleLabSummary = "Nu există o referință: testați o versiune și apăsați „Păstrează ca referință”."; return; }
            if (_ruleRun is not { Valid: true } || _ruleRunText != RuleText) { RuleLabSummary = "Testați întâi versiunea nouă."; return; }
            var d = RuleLab.Diff(_ruleBaseline, _ruleRun);
            RuleLabSummary = "Comparație: " + d.Summary + ".";
            RuleLabLines.Clear();
            foreach (var m in d.Added.Take(200)) RuleLabLines.Add($"+ nouă: {m.EvidenceId} {m.Locator} {LogAnalyzer.Dfir.Privacy.SecretMask.Apply(m.Match)}");
            foreach (var m in d.Removed.Take(200)) RuleLabLines.Add($"− pierdută: {m.EvidenceId} {m.Locator} {LogAnalyzer.Dfir.Privacy.SecretMask.Apply(m.Match)}");
        }

        [RelayCommand]
        private void AddRuleToCase()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.CaseLocal, out var licenseRefusal)) { RuleLabSummary = licenseRefusal; return; }   // planner #9 item 6 review r2: read-only mode
            if (_result is null) { RuleLabSummary = "Deschideți întâi un caz."; return; }
            if (_ruleRun is null || _ruleRunText != RuleText || _ruleRun.Kind != RuleKind) { RuleLabSummary = "Testați întâi regula așa cum este acum, cu tipul ales; se adaugă doar o regulă testată."; return; }
            try
            {
                var r = RuleLab.AddToCase(_result.Case, RuleKind, RuleName, RuleText, _ruleRun);
                RuleLabSummary = r.Ok ? $"Regula a fost adăugată în regulile cazului ({RuleLab.Folder(RuleKind)}/{RuleLab.SafeName(RuleName, RuleKind)}); analiza următoare a cazului o folosește." : "Refuzat: " + r.Reason;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { RuleLabSummary = "Regula nu a putut fi scrisă: " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex); }
        }
    }
}
