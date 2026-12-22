using System.IO;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Infrastructure;
using LogAnalyzer.Infrastructure.Services;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>The import gives the analysis the events its rules read (one list for both), and says how much of the session was analysed.</summary>
public sealed class SessionAnalysisInputTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-w5-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static readonly DateTime T0 = new(2026, 11, 20, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void A_new_member_of_the_domain_administrators_reaches_the_analysis()
    {
        var db = new DatabaseService(_dir, Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());
        db.InitializeDatabase();
        // „vault credentials were read” (5379) is written thousands of times and no rule reads it: it must not take the place of the others
        var noise = Enumerable.Range(1, 300).Select(i => new ParsedEvent { EventId = 5379, ProviderName = "Microsoft-Windows-Security-Auditing", MachineName = "SRV-AD01", TimeCreated = T0.AddMinutes(i), Message = "Credential Manager credentials were read." });
        var added = new ParsedEvent
        {
            EventId = 4728, ProviderName = "Microsoft-Windows-Security-Auditing", MachineName = "SRV-AD01", TimeCreated = T0, Message = "A member was added to a security-enabled global group.",
            XmlData = "<Event><EventData><Data Name='MemberName'>CN=Ana,CN=Users,DC=lab,DC=local</Data><Data Name='MemberSid'>S-1-5-21-1-2-3-1105</Data><Data Name='TargetUserName'>Domain Admins</Data>" +
                      "<Data Name='TargetDomainName'>LAB</Data><Data Name='TargetSid'>S-1-5-21-1-2-3-512</Data><Data Name='SubjectUserName'>admin.lab</Data><Data Name='SubjectDomainName'>LAB</Data></EventData></Event>",
        };
        db.SaveEvents(noise.Append(added));

        var ids = AnalysisEngine.EventIds.ToList();
        var given = db.GetEvents(AnalysisEngine.MaxEvents, 0, null!, null!, ids).ToList();
        Assert.Equal(4728, Assert.Single(given).EventId);
        var issue = Assert.Single(new AnalysisEngine().AnalyzeEvents(given));
        Assert.Equal(("Medium", "T1098"), (issue.Severity, issue.MitreTechniqueId));
        Assert.Contains("Domain Admins", issue.Explanation);
        Assert.Equal("", AnalysisEngine.ScopeText(given.Count, db.GetEventsCount(null!, null!, ids), 0, db.GetRegistryArtifactsCount(null!)));
    }

    [Fact]
    public void The_view_model_asks_with_the_list_of_the_engine_and_tells_the_scope()
    {
        string Source(string file)
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
                if (Path.Combine(dir.FullName, "LogAnalyzer.App", "ViewModels", file) is var path && File.Exists(path)) return File.ReadAllText(path);
            throw new DirectoryNotFoundException("LogAnalyzer.App");
        }
        var import = Source("MainViewModel.cs");
        Assert.Contains("var (eventsForAnalysis, registryForAnalysis) = SessionAnalysisInput();", import);
        Assert.Contains("+ _sessionAnalysisScope;", import);
        Assert.DoesNotContain("new List<int> { 1102", import);   // no second list of its own
        Assert.Contains("AnalysisEngine.EventIds", Source("MainViewModel.SessionAnalysis.cs"));
    }

    [Fact]
    public void The_result_line_says_how_much_was_analysed_only_when_something_was_left_out()
    {
        Assert.Equal("", AnalysisEngine.ScopeText(20_000, 20_000, 10_000, 10_000));
        Assert.Equal("", AnalysisEngine.ScopeText(0, 0, 0, 0));
        Assert.Equal(" Regulile de aici au analizat cele mai noi 20.000 din 57.312 evenimente pe care le citesc; investigația completă le analizează pe toate.", AnalysisEngine.ScopeText(20_000, 57_312, 12, 12));
        Assert.Equal(" Din 12.345 de valori de registru au fost analizate numai primele 10.000.", AnalysisEngine.ScopeText(5, 5, 10_000, 12_345));
    }
}
