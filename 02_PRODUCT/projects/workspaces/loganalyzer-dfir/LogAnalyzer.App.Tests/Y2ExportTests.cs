using System.Text.Json;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>What leaves the application carries the event times and the severity, and states a figure only when its source was read.</summary>
public sealed class Y2ExportTests
{
    private static readonly DateTime At = new(2026, 3, 1, 10, 0, 0, DateTimeKind.Utc);

    private static DetectedIssue Issue(params DateTime[] times) => new()
    {
        Title = "Alertă", Severity = "High", Explanation = "Ce s-a întâmplat.",
        RelatedEvents = times.Select(t => new ParsedEvent { EventId = 1102, TimeCreated = t }).ToList(),
    };

    private static string Note(string stix) => JsonDocument.Parse(stix).RootElement.GetProperty("objects").EnumerateArray()
        .Single(o => o.GetProperty("type").GetString() == "note").GetProperty("content").GetString()!;

    [Fact]
    public void Stix_carries_the_event_time_and_the_severity()
    {
        var one = Note(StixMispExportService.BuildStix21([Issue(At.ToLocalTime())], []));
        Assert.Contains("Severitate: Ridicată.", one);
        Assert.Contains("Ora evenimentului (UTC): 2026-03-01T10:00:00Z.", one);
        var two = Note(StixMispExportService.BuildStix21([Issue(At.AddHours(1), At)], []));
        Assert.Contains("Primul eveniment (UTC): 2026-03-01T10:00:00Z; ultimul: 2026-03-01T11:00:00Z.", two);
        Assert.Contains("Ora evenimentului: necunoscută.", Note(StixMispExportService.BuildStix21([Issue()], [])));
    }

    [Fact]
    public void Misp_carries_first_and_last_seen_and_only_when_known()
    {
        static JsonElement Attribute(DetectedIssue i) => JsonDocument.Parse(StixMispExportService.BuildMispJson([i], [], "op"))
            .RootElement.GetProperty("Event").GetProperty("Attribute").EnumerateArray().Single();
        var dated = Attribute(Issue(At, At.AddMinutes(5)));
        Assert.Equal("2026-03-01T10:00:00Z", dated.GetProperty("first_seen").GetString());
        Assert.Equal("2026-03-01T10:05:00Z", dated.GetProperty("last_seen").GetString());
        Assert.Equal("Alertă (Ridicată)", dated.GetProperty("value").GetString());
        Assert.False(Attribute(Issue()).TryGetProperty("first_seen", out _));
    }

    [Fact]
    public void The_time_column_of_the_pdf_never_invents_a_time()
    {
        Assert.Equal("2026-03-01 10:00:00", PdfReportService.TimeCell(Issue(At)));
        Assert.Equal(EventTimeText.Unknown, PdfReportService.TimeCell(Issue()));
    }

    private static readonly ParsedEvent Privilege = new() { EventId = 4672, TimeCreated = At, ProviderName = "Microsoft-Windows-Security-Auditing" };
    private static readonly ParsedEvent Device = new()
    {
        EventId = 6416, TimeCreated = At, ProviderName = "Microsoft-Windows-Security-Auditing",
        XmlData = "<Event><EventData><Data Name=\"DeviceId\">HID\\VID_1</Data><Data Name=\"ClassName\">Keyboard</Data></EventData></Event>",
    };

    private static (string Csv, string Html) Reports(params ParsedEvent[] read)
    {
        var scope = AdReportScope.From(read, read.Length);
        var summary = new AdAuditSummary { TotalAdEventsAnalyzed = read.Length };
        var sam = new StandaloneSamSummary();
        return (new AdAuditReportService().GenerateCsvReport(summary, [], [], sam, [], scope),
                new AdAuditHtmlReportService().GenerateHtmlReport(summary, sam, [], [], [], [], isAirGapped: true, scope: scope));
    }

    [Fact]
    public void Zero_usb_sticks_is_stated_only_when_a_source_of_devices_was_read()
    {
        var without = Reports(Privilege);
        Assert.Contains("Dispozitive de stocare USB văzute în evenimente,neevaluat", without.Csv);
        Assert.Contains("Medii USB în evenimente</div><div class=\"card-val\" style=\"color:#F59E0B;\">neevaluat<", without.Html);
        Assert.Contains("Indicii Kerberos/AD,neevaluat", without.Csv);
        Assert.Contains("Conturi Create,0", without.Csv);
        Assert.Contains("indiciile Kerberos/AD (neevaluate)", without.Html);
        var with = Reports(Privilege, Device);
        Assert.Contains("Dispozitive de stocare USB văzute în evenimente,0", with.Csv);
        Assert.DoesNotContain(AdReportScope.NoDeviceSource, with.Html);
    }

    [Fact]
    public void The_matrix_does_not_count_what_was_not_read()
    {
        var rows = new ComplianceAuditEngine().Evaluate([Privilege], new AdAuditSummary(), new StandaloneSamSummary(), 0, 0);
        Assert.Contains("văzute în evenimente: neevaluat.", rows.Single(r => r.Framework.StartsWith("GDPR")).EvidenceSummary);
        Assert.Contains("(EID 4740): 0,", rows.Single(r => r.Framework.StartsWith("PCI")).EvidenceSummary);
        Assert.Contains("comenzile și scripturile rulate", rows.Single(r => r.Framework.Contains("NIS2")).EvidenceSummary);
        Assert.Contains("(EID 4740): neevaluat,", new ComplianceAuditEngine().Evaluate([], new AdAuditSummary(), new StandaloneSamSummary(), 0, 0)
            .Single(r => r.Framework.StartsWith("PCI")).EvidenceSummary);
    }
}
