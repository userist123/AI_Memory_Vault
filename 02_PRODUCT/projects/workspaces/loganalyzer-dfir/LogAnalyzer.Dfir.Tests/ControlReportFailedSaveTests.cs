using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Audit;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>A save that fails halfway leaves nothing that passes for a report; a damaged file is never "the latest".</summary>
public class ControlReportFailedSaveTests
{
    private static ControlReport Report()
    {
        var at = DateTimeOffset.UtcNow;
        var r = new ControlReport { Facts = new StationFacts { Host = "LAB-PC", CollectedUtc = at, PeriodStartUtc = at.AddDays(-30) } };
        r.Checks.Add(new ControlCheck("P01", "Parole", "Lungimea parolei", ControlStatus.Neconform, "prea scurtă", [], ""));
        return r;
    }

    /// <summary>The first report of a case is read-only once it is saved.</summary>
    private static void Clean(string root)
    {
        if (!Directory.Exists(root)) return;
        foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(root, true);
    }

    private static CaseWorkspace Case(string root) =>
        CaseWorkspace.Create(root, new CaseInfo { CaseId = "CASE-CTRL", Name = "control", CreatedAtUtc = DateTimeOffset.UtcNow, Scope = TestScopes.Valid() });

    [Fact]
    public void A_save_that_fails_while_the_pdf_is_written_leaves_no_new_file()
    {
        var root = Path.Combine(Path.GetTempPath(), "la-failed-save-" + Guid.NewGuid().ToString("N"));
        try
        {
            var ws = Case(root);
            var report = Report();
            var folder = Path.GetDirectoryName(ControlReportPdf.SaveToCase(report, ws, "inspector").Pdf)!;
            var before = Directory.GetFiles(folder).Order().ToList();

            ControlReportPdf.TextObserver.Value = _ => throw new IOException("disc plin");
            try { Assert.Throws<IOException>(() => ControlReportPdf.SaveToCase(report, ws, "inspector")); }
            finally { ControlReportPdf.TextObserver.Value = null; }

            Assert.Equal(before, Directory.GetFiles(folder).Order().ToList());
            var (json, pdf) = ControlReportPdf.SaveToCase(report, ws, "inspector");
            Assert.EndsWith("control_report_2.json", json);
            Assert.EndsWith("_2.pdf", pdf);
        }
        finally { Clean(root); }
    }

    [Fact]
    public void A_truncated_newer_json_does_not_hide_the_good_older_one_and_is_said()
    {
        var root = Path.Combine(Path.GetTempPath(), "la-damaged-" + Guid.NewGuid().ToString("N"));
        try
        {
            var json = ControlReportPdf.SaveToCase(Report(), Case(root), "inspector").Json;
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(json)!, "control_report_2.json"), File.ReadAllText(json)[..40]);

            var list = ControlArchive.List(root, out var problems, out var olderUsed);

            Assert.Equal("P01", Assert.Single(Assert.Single(list).Checks).Id);
            Assert.Empty(problems);
            Assert.Contains("control_report_2.json este deteriorat", Assert.Single(olderUsed));
        }
        finally { Clean(root); }
    }

    [Fact]
    public void A_version_that_could_not_be_registered_is_kept_but_never_read_as_the_latest()
    {
        var root = Path.Combine(Path.GetTempPath(), "la-unregistered-" + Guid.NewGuid().ToString("N"));
        try
        {
            var ws = Case(root);
            var report = Report();
            var folder = Path.GetDirectoryName(ControlReportPdf.SaveToCase(report, ws, "inspector").Pdf)!;
            Directory.CreateDirectory(Path.Combine(folder, "report_manifest_2.json"));   // the manifest of version 2 cannot be written
            report.Checks[0] = report.Checks[0] with { Status = ControlStatus.Conform };

            var error = Assert.Throws<ControlReportNotRegisteredException>(() => ControlReportPdf.SaveToCase(report, ws, "inspector"));
            Assert.True(File.Exists(error.Pdf));

            var list = ControlArchive.List(root, out var problems, out var said);
            Assert.Equal(ControlStatus.Neconform, Assert.Single(Assert.Single(list).Checks).Status);
            Assert.Empty(problems);
            Assert.Contains("control_report_2.json nu a fost înregistrat", Assert.Single(said));

            var (json, _) = ControlReportPdf.SaveToCase(report, ws, "inspector");
            Assert.EndsWith("control_report_3.json", json);
            Assert.Equal(ControlStatus.Conform, Assert.Single(Assert.Single(ControlArchive.List(root, out _)).Checks).Status);
            Assert.False(File.Exists(Path.Combine(folder, "neinregistrat_3.txt")));
        }
        finally { Clean(root); }
    }
}
