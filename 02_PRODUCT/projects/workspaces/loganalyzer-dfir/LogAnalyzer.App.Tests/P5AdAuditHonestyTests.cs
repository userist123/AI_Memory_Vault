using System.IO;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>The Active Directory page: every row and number comes from a Windows event the application reads; a missing value is said as missing.</summary>
public sealed class P5AdAuditHonestyTests
{
    private static readonly DateTime At = new(2026, 3, 1, 10, 0, 0, DateTimeKind.Utc);

    private static ParsedEvent Ev(int id, string message = "", string? provider = null, string? xml = null) =>
        new() { EventId = id, Message = message, ProviderName = provider, XmlData = xml, TimeCreated = At, MachineName = "LAB-PC" };

    private static string RepoFile(params string[] parts)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "LogAnalyzer.App", "MainWindow.xaml"))) return File.ReadAllText(Path.Combine([dir.FullName, .. parts]));
        throw new DirectoryNotFoundException();
    }

    [Fact]
    public void The_page_has_no_cloud_tab_and_names_the_log_ids_and_audit_policy_of_each_tab()
    {
        var x = RepoFile("LogAnalyzer.App", "Views", "ActiveDirectoryAuditView.xaml");
        foreach (var banned in new[] { "Entra", "Azure", "cloud", "NIS2 ", "Auditare completă", "Punctaj risc", "Conformitate la nivel" })
            Assert.DoesNotContain(banned, x, StringComparison.Ordinal);
        foreach (var needed in new[] { "4769", "4662", "5136", "4663", "5145", "515", "516", "4625", "DNSServer", "Kerberos Service Ticket Operations", "Directory Service Changes", "Detailed File Share" })
            Assert.Contains(needed, x, StringComparison.Ordinal);
    }

    /// <summary>T14-7: „Modificări grupuri de administratori: 0”, while an account had just been added to the administrators of the station (4732). The card says which groups it counts and where the others are.</summary>
    [Fact]
    public void The_card_of_the_groups_says_exactly_what_it_counts()
    {
        var x = RepoFile("LogAnalyzer.App", "Views", "ActiveDirectoryAuditView.xaml");
        int number = x.IndexOf("{Binding AdGroupTile}", StringComparison.Ordinal);
        var card = x[x.LastIndexOf("<Border ", number, StringComparison.Ordinal)..x.IndexOf("</Border>", number, StringComparison.Ordinal)];
        Assert.Contains("Text=\"Adăugări în grupurile de administratori ai domeniului\"", card);
        Assert.Contains("„Administrators” de pe controlerele de domeniu (EID 4732)", card);
        Assert.Contains("Pentru o stație: „Conturi locale și USB”.", card);
        Assert.DoesNotContain("Modificări grupuri", x, StringComparison.Ordinal);
    }

    [Fact]
    public void Dns_record_rows_come_only_from_the_dns_audit_log_and_invent_no_name_or_zone()
    {
        var engine = new DnsAuditEngine();
        // 257..260 are query events of the analytic log, not record changes
        Assert.Empty(engine.Analyze([Ev(257, "DNS Server response"), Ev(258, "DNS Server record"), Ev(515, "other", "Some-Provider")]));
        var row = Assert.Single(engine.Analyze([Ev(515, "A resource record was created.", "Microsoft-Windows-DNSServer")]));
        Assert.Equal("necunoscut", row.RecordName);
        Assert.Equal("necunoscut", row.ZoneName);
    }

    [Fact]
    public void Missing_fields_are_unknown_not_invented()
    {
        var file = new FileServerAuditEngine().Analyze([Ev(5145, "Share Name:\t\t\\\\*\\salarii")]);
        var row = Assert.Single(file);
        Assert.Equal("necunoscut", row.AccessedBy);
        Assert.DoesNotContain("Neautorizat", row.ActivityType);
        var delta = Assert.Single(new AdAttributeDeltaEngine().ExtractDeltas([Ev(5136, "A directory object was modified.")]));
        Assert.Equal("necunoscut", delta.ObjectDn);
        Assert.Equal("necunoscut", delta.ModifiedBy);
        Assert.Equal("necunoscut", delta.AttributeName);
    }

    [Fact]
    public void Account_counters_of_the_report_are_counted_from_events()
    {
        var s = new KerberosAdAttackEngine().GetSummary([Ev(4720), Ev(4738), Ev(4726), Ev(4724), Ev(4740), Ev(5136, "objectClass: user"), Ev(5136, "objectClass: groupPolicyContainer")]);
        Assert.Equal((1, 1, 1, 1, 1, 1), (s.UserAccountsCreated, s.UserAccountsModified, s.UserAccountsDeleted, s.PasswordResets, s.AccountLockouts, s.GpoPolicyChanges));
    }

    [Fact]
    public void The_orientation_matrix_never_says_conform_or_non_conform_and_shows_no_unverified_clause_number()
    {
        var rows = new ComplianceAuditEngine().Evaluate([], new AdAuditSummary { PrivilegedGroupChanges = 3, KerberosAttacksDetected = 5 }, new StandaloneSamSummary { UsbStorageEventsCount = 1 }, 4, 2);
        Assert.DoesNotContain(rows, r => r.Status is ComplianceStatus.Conform or ComplianceStatus.NonConform);
        Assert.DoesNotContain(rows, r => r.ArticleOrControl.Contains("7.4") || r.ArticleOrControl.Contains("8.3") || r.EvidenceSummary.Contains("8.3"));
    }

    [Fact]
    public void The_ad_reports_state_only_what_was_counted()
    {
        var src = RepoFile("LogAnalyzer.Core", "Services", "AdAuditPdfReportService.cs")
            + RepoFile("LogAnalyzer.Core", "Services", "AdAuditHtmlReportService.cs") + RepoFile("LogAnalyzer.Core", "Services", "AdAuditReportService.cs");
        foreach (var banned in new[] { "+ 120", "imutabile", "ADAUDIT", "ADAudit", "RiskWeight", "Azure", "Punctaj Risc", "Scor Risc" })
            Assert.DoesNotContain(banned, src, StringComparison.Ordinal);
    }
}
