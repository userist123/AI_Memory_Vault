using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.UI.Services;
using LogAnalyzer.UI.ViewModels;
using LogAnalyzer.UI.Views;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Tester T10 (23.12.2026), findings 6, 16 and 22: „Acasă”, the status bar and the activation window say what is, not what was a moment before.</summary>
[Collection("CollectAllState")]
public sealed class HomeSaysWhatIsPageTests
{
    private static string Src(params string[] parts)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "LogAnalyzer.slnx"))) return File.ReadAllText(Path.Combine([d.FullName, "LogAnalyzer.App", .. parts])).Replace("\r\n", "\n");
        throw new DirectoryNotFoundException("LogAnalyzer.slnx");
    }

    private static string Body(string code, string start)
    {
        var from = code.IndexOf(start, StringComparison.Ordinal);
        Assert.True(from >= 0, start);
        return code[from..code.IndexOf("\n        }\n", from, StringComparison.Ordinal)];
    }

    // ---- T10-6 ----

    [Fact]
    public void A_closed_case_is_shown_with_its_closing_and_an_open_one_is_open()
    {
        var vm = (HomeViewModel)RuntimeHelpers.GetUninitializedObject(typeof(HomeViewModel));   // no window and no Dispatcher: only the sentence
        vm.ClosedText = "";
        Assert.Equal("", vm.OpenCaseLine);
        vm.HasCase = true; vm.CaseTitle = "Demo (C-1)";
        Assert.Equal("Caz deschis: Demo (C-1). Rezultatul lui este mai jos, în această pagină.", vm.OpenCaseLine);
        var told = new List<string?>();
        vm.PropertyChanged += (_, e) => told.Add(e.PropertyName);
        vm.ClosedText = "închis la 23.12.2026 10:15 (România) de ioana";
        Assert.Contains(nameof(vm.OpenCaseLine), told);
        Assert.Equal("Cazul arătat: Demo (C-1), închis la 23.12.2026 10:15 (România) de ioana. Rezultatul lui este mai jos, în această pagină.", vm.OpenCaseLine);
    }

    [Fact]
    public void Home_reads_the_closing_and_the_decisions_and_reads_them_again_after_each_answer_of_the_workflow_page()
    {
        var code = Src("ViewModels", "HomeViewModel.cs");
        var refresh = Body(code, "public void Refresh()");
        Assert.Contains("CaseClosing.Of(r.Case.Root)", refresh);
        Assert.Contains("HomeAggregator.Build(AsTheCaseSays(h.Inputs, r, closing is not null))", refresh);
        Assert.Contains("Closed = closed, DecidedBySeverity = Decided(r)", Body(code, "internal static HomeInputs AsTheCaseSays("));
        Assert.Contains("ClosedText = closing?.Words ?? \"\";", refresh);
        Assert.Contains("ClosedText = \"\"", refresh[refresh.IndexOf("HomeBuilder.NoCase()", StringComparison.Ordinal)..]);
        Assert.Matches(@"_investigation\.PropertyChanged \+= .*nameof\(InvestigationViewModel\.WorkflowStatus\).*Refresh\(\);", code);
    }

    [Fact]
    public void The_status_bar_does_not_call_a_closed_case_open()
    {
        using var k = new GapsTestKit();
        var state = CollectAllState.Instance;
        try
        {
            var opened = CaseLoader.Open(k.Case(k.File("a.bin", "alpha")).Root).Case!.Result;
            state.Publish(opened, opened: true);
            Assert.StartsWith("Caz deschis: caz test (", state.LastActivity);
            opened.Case.MarkReadOnly("închis", closedOnly: true);
            state.Publish(opened, opened: true);
            Assert.StartsWith("Caz închis, arătat pentru citire: caz test (", state.LastActivity);
        }
        finally { state.Clear(); }
    }

    // ---- R18B-7 (the case itself: ClosedLiveCaseTests) ----

    [Fact]
    public void Home_says_before_a_control_that_the_case_of_the_station_is_closed_and_lists_it_as_closed_after_it()
    {
        var code = Src("ViewModels", "HomeViewModel.cs");
        var run = Body(code, "private async Task RunStationControl()");
        Assert.InRange(run.IndexOf("OpenStatus = LogAnalyzer.UI.Services.LiveCase.ClosedNotice;", StringComparison.Ordinal), 1, run.IndexOf("await q.RunQuickAsync();", StringComparison.Ordinal));
        Assert.Contains("CaseClosing.Of(root) is null ? CaseLifecycle.Active : CaseLifecycle.Sealed", Body(code, "private void RecordLiveCase()"));
    }

    // ---- T10-16 ----

    [Fact]
    public void The_line_under_the_button_holds_before_and_after_a_control()
    {
        // the period stands above it only until the first control; „Schimbă perioada” stands there always
        Assert.DoesNotContain("mai sus", HomeViewModel.WhatHappensQuickControlText);
        var link = Regex.Match(HomeViewModel.WhatHappensQuickControlText, "„(Schimbă perioada)”").Groups[1].Value;
        var page = Src("Views", "HomeView.xaml");
        var at = page.IndexOf($"<Run Text=\"{link}\"/>", StringComparison.Ordinal);
        Assert.True(link.Length > 0 && at > 0);
        var tag = page[page.LastIndexOf("<TextBlock", at, StringComparison.Ordinal)..at];
        Assert.DoesNotContain("Visibility", tag);
    }

    // ---- T10-22 ----

    [Fact]
    public void An_empty_licence_box_has_its_own_sentence()
    {
        var page = Src("Views", "ActivationWindow.xaml");
        foreach (Match quoted in Regex.Matches(ActivationWindow.EmptyBox, "„([^”]+)”")) Assert.Contains($"\"{quoted.Groups[1].Value}\"", page);   // the box and the button it names are in the window
        var press = Body(Src("Views", "ActivationWindow.xaml.cs"), "private void Activate_Click(");
        Assert.InRange(press.IndexOf("if (string.IsNullOrWhiteSpace(TxtLicenseKey.Text)) { ShowError(EmptyBox); return; }", StringComparison.Ordinal), 1, press.IndexOf("TryActivate(", StringComparison.Ordinal));
    }

    [Fact]
    public void The_refusal_of_an_earlier_attempt_is_gone_when_the_activation_is_told()
    {
        var body = Body(Src("Views", "ActivationWindow.xaml.cs"), "private void TryActivate(string input)");
        var accepted = body.IndexOf("if (_licenseService.ValidateAndSaveKey(", StringComparison.Ordinal);
        Assert.InRange(body.IndexOf("TxtStatus.Text = \"\";", StringComparison.Ordinal), accepted, body.IndexOf("Tell(", StringComparison.Ordinal));
    }
}
