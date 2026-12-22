using LogAnalyzer.Dfir.Windows.Audit;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The working list printed before the measures are agreed: it can never be taken for the report.</summary>
public sealed class ControlWorkListPdfTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-worklist-" + Guid.NewGuid().ToString("N"));
    public ControlWorkListPdfTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public void The_working_list_is_marked_on_every_page_and_no_report_consumer_finds_it()
    {
        var facts = new StationFacts { Host = "LAB-PC", CollectedUtc = new DateTimeOffset(2026, 12, 22, 8, 0, 0, TimeSpan.Zero) };
        var report = new ControlReport { Facts = facts };
        var rows = new List<CorrectiveAction>();
        for (int i = 1; i <= 29; i++)
        {
            report.Checks.Add(new ControlCheck($"P{i:00}", "Politici", $"Verificarea {i}", ControlStatus.Neconform, "Prima propoziție a probei. A doua propoziție.", [], "Recomandarea " + i));
            rows.Add(new CorrectiveAction { CheckId = $"P{i:00}", Title = $"Verificarea {i}", OpenedUtc = facts.CollectedUtc });
        }
        var path = ControlWorkListPdf.PathFor(_dir, "LAB-PC", facts.CollectedUtc);
        var printed = new List<string>();
        ControlWorkListPdf.TextObserver.Value = printed.Add;
        ControlWorkListPdf.Write(path, report, rows, "", null);
        ControlWorkListPdf.TextObserver.Value = null;

        Assert.True(new FileInfo(path).Length > 1000);
        Assert.Contains(ControlWorkListPdf.Banner, printed);
        Assert.Contains("Prima propoziție a probei. (…)", printed);
        Assert.Contains("Propunerea aplicației, neacceptată:", printed);
        Assert.All(rows, r => Assert.Equal("", r.Measure));                          // printing proposes on paper only
        // the consumers of control reports: previous controls (CONTROL_* with control_report.json) and the officer's signature (PDF with a signature field)
        Assert.Empty(ControlArchive.List(_dir, out var problems));
        Assert.Empty(problems);
        Assert.DoesNotContain("CONTROL_", path);
        Assert.DoesNotContain("Raport", Path.GetFileName(path));
        var bytes = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(path));
        Assert.DoesNotContain("/FT /Sig", bytes);
    }
}
