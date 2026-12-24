using System.IO;
using System.Security.Cryptography;
using System.Xml.Linq;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.UI.Services;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Testers T13-1 … T13-4, T15-8: what a closed case says about itself, where the codes of its closing are found again, and the closing list after a new check.</summary>
[Collection("Global authentication state")]
public sealed class ClosedCaseCodesTests : IDisposable
{
    private readonly GapsTestKit _k = new();
    private readonly Action<string> _clipboard = ExportAudit.ClipboardSetter;
    private readonly List<string> _copied = [], _made = [];

    public ClosedCaseCodesTests()
    {
        var (required, ledger) = (OperatorIdentity.AuthenticationRequired, LogAnalyzer.Dfir.Policy.PolicyApprovals.Ledger);
        AuthApp.Initialize(Path.Combine(_k.Dir, "auth"));   // a copy is written in the audit of the application first
        (OperatorIdentity.AuthenticationRequired, LogAnalyzer.Dfir.Policy.PolicyApprovals.Ledger) = (required, ledger);   // Initialize sets process-wide gates: they are not under test
        ExportAudit.ClipboardSetter = _copied.Add;
        LiveCase.ResetSessionScope(); LiveCase.ScopePrompt = null; LiveCase.RootForTests = Path.Combine(_k.Dir, "LIVE-TEST");
        ReportMarking.Level = () => "";
    }

    public void Dispose()
    {
        ExportAudit.ClipboardSetter = _clipboard;
        LiveCase.ResetSessionScope(); LiveCase.RootForTests = null; ReportMarking.Level = null;
        CollectAllState.Instance.Clear();
        foreach (var root in _made.Where(Directory.Exists))
        {
            foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(root, true);
        }
        _k.Dispose();
    }

    private static InvestigationViewModel Open(CaseWorkspace ws)
    {
        var page = new InvestigationViewModel();
        Assert.True(page.ShowLoaded(CaseLoader.OpenAsync(ws.Root).GetAwaiter().GetResult().Case!));
        return page;
    }

    private static string[] Codes(IEnumerable<string> lines) => lines.Where(l => new[] { "Custodie:", "Audit:", "Flux:" }.Any(c => l.StartsWith(c, StringComparison.Ordinal))).ToArray();

    /// <summary>A case closed from its page, with the codes said at that moment.</summary>
    private (CaseWorkspace Ws, InvestigationViewModel Page, string[] Codes) Closed()
    {
        var ws = _k.Case(_k.File("a.bin", "alpha"));
        ws.Recheck();
        var page = Open(ws);
        foreach (var role in new[] { CaseRole.Investigator, CaseRole.Approver }) { page.NewParticipantRole = (int)role; page.WorkflowAddParticipantCommand.Execute(null); }
        foreach (var to in new[] { CaseStage.Triage, CaseStage.Investigation, CaseStage.Review }) Assert.True(new CaseWorkflow(ws).Move(OperatorIdentity.Who, to) is { Ok: true }, to.ToString());
        page.WorkflowCloseCommand.Execute(null);
        const string start = "Cazul este închis. Înscrieți în registrul de custodie: ";
        Assert.StartsWith(start, page.WorkflowStatus);
        return (ws, page, Codes(page.WorkflowStatus.Split(" · ")));
    }

    private static string[] Files(CaseWorkspace ws) => Directory.EnumerateFiles(ws.Root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
        .Select(f => f + " " + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))).ToArray();

    [Fact]
    public void The_codes_of_the_closing_are_found_again_after_a_reload_and_a_restart_and_nothing_is_written_in_the_case()
    {
        var (ws, page, codes) = Closed();
        Assert.Equal(3, codes.Length);
        Assert.Equal(codes, Codes(page.ClosureText.Split(Environment.NewLine)));   // in the card of the result at once
        page.WorkflowRefreshCommand.Execute(null);
        Assert.Equal(codes, Codes(page.ClosureText.Split(Environment.NewLine)));   // they vanished at „Reîncarcă”

        foreach (var shown in new[] { page, Open(ws) })
        {
            _copied.Clear();
            var before = Files(ws);
            shown.CloseCaseCommand.Execute(null);
            Assert.Equal(before, Files(ws));
            Assert.StartsWith("ÎNCHIDERE CAZ " + ws.Info.CaseId, shown.ClosureText);
            Assert.Equal(codes, Codes(shown.ClosureText.Split(Environment.NewLine)));
            Assert.EndsWith("(Copiat în clipboard.)", shown.ClosureText);
            Assert.Equal(codes, Codes(Assert.Single(_copied).Split(Environment.NewLine)));
        }
    }

    [Fact]
    public void A_read_only_case_without_a_closing_says_why_there_are_no_codes()
    {
        var ws = _k.Case(_k.File("a.bin", "alpha"));
        var stored = ws.FullPath(ws.LoadEvidence()[0].StoredPath);
        File.SetAttributes(stored, FileAttributes.Normal);
        File.WriteAllText(stored, "altceva");
        var page = Open(ws);
        Assert.True(page.IsReadOnlyCase);
        page.CloseCaseCommand.Execute(null);
        Assert.Equal("Cazul este deschis doar pentru citire, deci amprente noi nu se iau: luarea lor se scrie în caz. Codurile închiderii nu se pot arăta: cazul nu este închis.", page.ClosureText);
        Assert.Empty(_copied);
    }

    [Fact]
    public void A_closed_case_says_its_state_and_what_is_still_written_and_a_reopened_one_drops_the_codes()
    {
        var (ws, page, _) = Closed();
        const string audited = "deschiderile, reverificările și rapoartele se adaugă în jurnalul de audit, după înregistrarea închiderii. Aprobatorul îl poate redeschide";
        Assert.StartsWith("Cazul este închis. Probele, constatările și deciziile nu se mai schimbă; " + audited, page.ReadOnlyNotice);
        Assert.Contains("; nu i se mai schimbă probele, constatările și deciziile; " + audited, Open(ws).ReadOnlyNotice);
        Assert.EndsWith(" · stare: sigilat (închis)", page.Summary);
        Assert.DoesNotContain("caz deschis", page.Summary);
        Assert.False(page.IsWorkflowOpen);

        page.WorkflowReopenCommand.Execute(null);
        page.ReopenReason = "probă nouă";
        page.WorkflowReopenConfirmCommand.Execute(null);
        Assert.StartsWith("Cazul este redeschis", page.WorkflowStatus);
        Assert.EndsWith(" · stare: activ", page.Summary);
        Assert.Equal(("", ""), (page.ClosureText, page.ReadOnlyNotice));
    }

    [Fact]
    public async Task The_closing_list_says_the_verdict_of_the_check_made_after_a_run_and_after_a_new_analysis()
    {
        var page = new InvestigationViewModel { ProfileIndex = 0 };
        page.AddBrought([_k.File("adus/hosts", "127.0.0.1 localhost")]);
        page.CollectFromThisStation = false;
        page.ScopePurpose = "incident"; page.ScopeApprover = "Ion Popescu"; page.ScopeSystems = "STATIE-B";
        page.ScopeFrom = DateTime.UtcNow.AddDays(-1); page.ScopeTo = DateTime.UtcNow;
        page.LegalBasisIndex = 0; page.NetworkIndex = 1; page.ClassificationIndex = 1;
        await page.RunCommand.ExecuteAsync(null);
        _made.Add(page.CurrentResult!.Case.Root);
        foreach (var again in new[] { false, true })
        {
            if (again) await page.ReanalyzeCommand.ExecuteAsync(null);
            var line = page.WorkflowChecklist.Single(i => i.Id == "integrity");
            Assert.Equal((ChecklistStatus.Pass, page.CurrentResult.Case.LastRecheck!.Summary), (line.Status, line.Detail));   // „nereverificat în această sesiune”, then the number before
        }
    }

    [Fact]
    public void The_answer_of_the_closing_can_be_copied_and_the_buttons_stand_where_they_can_be_used()
    {
        var view = XDocument.Load(Path.Combine(DesignSweepTests.AppDir(), "Views", "InvestigationView.xaml"));
        XElement One(string attribute, string start) => Assert.Single(view.Descendants(), e => ((string?)e.Attribute(attribute))?.StartsWith(start, StringComparison.Ordinal) == true);
        var answer = One("Text", "{Binding WorkflowStatus");
        Assert.Equal(("TextBox", "True"), (answer.Name.LocalName, (string?)answer.Attribute("IsReadOnly")));
        // in a closed case the decision and its sentence sent to a box that is not shown there
        foreach (var part in new[] { One("Command", "{Binding WorkflowReviewChosenCommand}").Parent!, One("Text", "Alegeți în tabel una sau mai multe constatări") })
            Assert.Equal("{Binding IsWorkflowOpen, Converter={StaticResource BoolToVis}}", (string?)part.Attribute("Visibility"));
        // T15-8: beside the button the name broke in the middle of a word at 125 %
        var takeOut = One("Content", "Scoate din caz…");
        Assert.Equal(("StackPanel", "TextBlock"), (takeOut.Parent!.Name.LocalName, Assert.Single(takeOut.ElementsBeforeSelf()).Name.LocalName));
    }
}
