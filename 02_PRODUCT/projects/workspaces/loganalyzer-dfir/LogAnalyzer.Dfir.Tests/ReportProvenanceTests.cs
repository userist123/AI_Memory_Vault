using LogAnalyzer.Dfir.Windows.Audit;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Legal research G2/G3: every report page says which program (with its SHA-256), which detection lists and which time zone produced it.</summary>
[Collection("ReportFooterObserver")]
public sealed class ReportProvenanceTests
{
    [Fact]
    public void Every_report_footer_carries_program_hash_lists_and_time_zone()
    {
        var seen = new List<string>();
        ReportFooter.Observer.Value = (_, text) => { lock (seen) seen.Add(text); };
        var path = Path.Combine(Path.GetTempPath(), $"la-prov-{Guid.NewGuid():N}.pdf");
        try
        {
            ChecksReportPdf.Write(path, "Test", "provenance", [], ["nota"]);
            Assert.Contains(seen, t => t.Contains("Generat de LogAnalyzer ") && t.Contains("liste de detecție") && t.Contains("fus orar al stației") && t.Contains("UTC"));
            Assert.DoesNotContain(seen, t => t.Contains("dotnet") || t.Contains("testhost"));
        }
        finally { ReportFooter.Observer.Value = null; if (File.Exists(path)) File.Delete(path); }
    }
}

public sealed class ReportProgramTextTests
{
    [Fact]
    public void Only_an_edition_of_the_application_is_named_with_its_file_and_hash()
    {
        var dir = Directory.CreateTempSubdirectory("la_prog_").FullName;
        try
        {
            var edition = Path.Combine(dir, "LogAnalyzer.Standalone.exe");
            var host = Path.Combine(dir, "dotnet.exe");
            File.WriteAllText(edition, "a"); File.WriteAllText(host, "b");
            Assert.Matches(@"^LogAnalyzer [\d.]+, LogAnalyzer\.Standalone\.exe SHA-256 CA978112CA1BBDCA…$", ReportFooter.ProgramText(edition));
            Assert.Matches(@"^LogAnalyzer [\d.]+$", ReportFooter.ProgramText(host));
            Assert.Matches(@"^LogAnalyzer [\d.]+$", ReportFooter.ProgramText(null));
        }
        finally { Directory.Delete(dir, true); }
    }
}

public sealed class ReportLimitationsTests
{
    [Fact]
    public void Limitations_are_always_stated_and_name_missing_admin_rights()
    {
        var f = new StationFacts { Host = "WS", PeriodStartUtc = DateTimeOffset.UtcNow.AddDays(-1), PeriodEndUtc = DateTimeOffset.UtcNow, CollectedUtc = DateTimeOffset.UtcNow, IsAdministrator = false };
        var l = ControlReportPdf.Limitations(f);
        Assert.StartsWith("Controlul a rulat FĂRĂ drepturi de administrator", l[0]);
        Assert.Contains(l, x => x.Contains("Lipsa unei urme nu dovedește"));
    }
}
