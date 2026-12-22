using System;
using System.IO;
using System.Linq;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>The advanced pages with an open case.</summary>
public class AdvancedPagesCaseTests
{
    private static string View(string file)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "LogAnalyzer.App"))) d = d.Parent;
        return File.ReadAllText(Path.Combine(d!.FullName, "LogAnalyzer.App", "Views", file));
    }

    [Fact]
    public void The_general_panel_rows_of_a_case_carry_the_plain_sentence_of_the_investigation_page()
    {
        var f = new Finding { FindingId = "F-1", RuleId = "R", Title = "t", Severity = Severity.High, Description = "d", Plain = "Contul X a șters jurnalul." };
        var row = Assert.Single(MainViewModel.IssuesFromFindings([f]));
        Assert.Equal(LogAnalyzer.Dfir.Language.PlainStory.Current(f), row.Plain);
        Assert.NotEqual("", row.Plain);
        Assert.Contains("Binding=\"{Binding Plain}\" Width=\"3*\" MinWidth=\"360\"", View("DashboardView.xaml"));
    }

    private static EvidenceItem Item(string id) => new()
    {
        EvidenceId = id, CaseId = "C", OriginalName = id + ".bin", StoredPath = "Evidence/" + id, Sha256 = "aa", Source = "s", SourceType = "file",
    };

    [Fact]
    public void Every_evidence_file_the_yara_test_leaves_out_is_named_with_the_reason()
    {
        const long mb = 1024 * 1024;
        var sizes = new System.Collections.Generic.Dictionary<string, long?> { ["E1"] = 10, ["E2"] = 312 * mb, ["E3"] = null, ["E4"] = 64 * mb };
        var (files, note) = MainViewModel.WorkbenchFiles([Item("E1"), Item("E2"), Item("E3"), Item("E4")], e => sizes[e.EvidenceId]);
        Assert.Equal(["E1", "E4"], files.Select(e => e.EvidenceId));
        Assert.Contains("Nu sunt testate aici (2)", note);
        Assert.Contains("E2.bin: 312 MB, peste limita de 64 MB", note);
        Assert.Contains("peste limita de 256 MB a investigației", note);
        Assert.Contains("E3.bin: fișierul nu se găsește", note);
        Assert.Equal("", MainViewModel.WorkbenchFiles([Item("E1")], _ => 1).Note);
    }
}
