using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Reporting;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.UI.Services;
using LogAnalyzer.UI.ViewModels;
using Xunit;
namespace LogAnalyzer.App.Tests;

/// <summary>Review R10b, findings 4 and 6-9: what the investigation page says about the case on the screen is what the report of that case says.</summary>
[Collection("CollectAllState")]
public sealed class InvestigationPageOfTheCaseTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
    private readonly GapsTestKit _k = new();

    public void Dispose()
    {
        CaseClock.ShowCase(null);
        InvestigationViewModel.SigningSettingsPathOverride = null;
        CollectAllState.Instance.Clear();
        _k.Dispose();
    }

    private LoadedCase CaseIn(string zone, string id)
    {
        var ws = CaseWorkspace.Create(Path.Combine(_k.Dir, id), new CaseInfo { CaseId = id, Name = id, CreatedAtUtc = T0, Timezone = zone, Scope = GapsTestKit.Scope() });
        return CaseLoader.OpenAsync(ws.Root).GetAwaiter().GetResult().Case!;
    }

    [Fact]
    public void Two_cases_opened_one_after_the_other_tell_each_its_own_time()
    {
        var vm = new InvestigationViewModel();
        vm.ShowLoaded(CaseIn("Asia/Tokyo", "C-1"));
        Assert.Equal("2026-12-01 17:00 (UTC 08:00)", CaseClock.At(T0));
        vm.ShowLoaded(CaseIn("America/New_York", "C-2"));
        Assert.Equal("2026-12-01 03:00 (UTC 08:00)", CaseClock.At(T0));
        vm.ShowLoaded(CaseIn("", "C-3"));   // no zone recorded: the clock of this computer, not of the case shown before
        Assert.Equal(TimeZoneInfo.Local.Id, CaseClock.Zone.Id);
    }

    [Fact]
    public void The_notes_of_an_event_and_the_people_are_told_on_the_clock_of_the_case()
    {
        var loaded = CaseIn("Asia/Tokyo", "C-4");
        loaded.Result.Timeline.Add(GapsTestKit.Ev("EventLog:Security", 1, "4625", user: "ana"));
        loaded.Result.Findings.AddRange([Of("F-1", "ana", StandardState.Contradicted), Of("F-2", "ana", StandardState.Supported)]);
        var vm = new InvestigationViewModel();
        vm.ShowLoaded(loaded);
        vm.SelectedTimelineEvent = vm.Timeline[0];
        vm.AnnotationText = "văzut";
        vm.AddAnnotationCommand.Execute(null);
        var now = CaseClock.At(DateTimeOffset.UtcNow)[..10];
        Assert.Contains(vm.SelectedEventNotes, n => n.Contains("văzut") && n.Contains("(UTC ") && n.Contains(now));

        var onPage = vm.PeopleStories.SelectMany(s => s.Lines).Select(l => l.Sentence).ToList();
        Assert.Contains(onPage, l => l.Contains("17:00") && l.Contains("CONTRAZISĂ"));
        Assert.Contains(onPage, l => l.Contains("17:00") && !l.Contains("CONTRAZISĂ"));
        // the report prints the same list
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");
        Assert.Equal(InvestigationReportText.PeopleStories(loaded.Result.Findings, zone, AccountResolver.FromEvents(loaded.Result.Timeline)).SelectMany(s => s.Lines).Select(l => l.Sentence), onPage);
    }

    private static Finding Of(string id, string user, StandardState state) => new()
    {
        FindingId = id, RuleId = "R-" + id, Title = "t", Description = "d", Severity = Severity.High, User = user, PlainWhat = $"a copiat fișierul {id}.docx", FirstSeenUtc = T0, LastSeenUtc = T0,
        Verification = new FindingVerification(state, "", "", null),
    };

    [Fact]
    public async Task The_preview_shows_the_pseudonyms_that_the_masked_files_have()
    {
        var loaded = CaseIn("UTC", "CASE-PC01-20261222-101500");
        loaded.Result.Timeline.AddRange([GapsTestKit.Ev("EventLog:Security", 1, "4625", user: "ana"), GapsTestKit.Ev("EventLog:Security", 2, "4624", user: "maria")]);
        loaded.Result.Findings.Add(Of("F-1", "vasile", StandardState.Supported));
        var vm = new InvestigationViewModel();
        vm.ShowLoaded(loaded);
        await vm.PreviewRedactionCommand.ExecuteAsync(null);
        var masker = InvestigationMasking.MaskerFor(loaded.Result);
        Assert.Equal([masker.User("ana"), masker.User("maria")], vm.RedactionPreviewRows.Where(r => r.Where.StartsWith("cronologie")).Select(r => r.After.Split(" | ")[1]));
        Assert.Contains("Previzualizare", vm.RedactionPreviewLine);
    }

    [Fact]
    public void Signing_settings_that_were_locked_when_the_page_was_made_are_read_again_before_a_save()
    {
        var path = Path.Combine(_k.Dir, "report_signing.json");
        new ReportSigningSettings { PrivateKeyPath = "cheie.pem", Signer = "Laborator A", TrustedPublicKeys = ["AAA"] }.Save(path);
        InvestigationViewModel.SigningSettingsPathOverride = path;
        InvestigationViewModel vm;
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            vm = new InvestigationViewModel();
            Assert.Equal("", vm.SignerName);
            vm.SignerName = "Laborator B";
            vm.SaveSigningSettingsCommand.Execute(null);
            Assert.Contains("nu poate fi citit", vm.ReportStatus);
            Assert.DoesNotContain("Reîncarcă", vm.ReportStatus);   // this page has no such button
            Assert.Contains("„Salvează setările semnăturii”", vm.ReportStatus);
        }
        vm.SaveSigningSettingsCommand.Execute(null);
        Assert.Contains("Nu s-a salvat încă nimic", vm.ReportStatus);
        Assert.Contains("„Laborator A”", vm.ReportStatus);
        Assert.DoesNotContain("Reîncarcă", vm.ReportStatus);
        Assert.Equal(("cheie.pem", "Laborator B", "AAA"), (vm.SigningKeyPath, vm.SignerName, vm.TrustedKeysText));
        Assert.Equal("Laborator A", ReportSigningSettings.Load(path).Signer);   // the file is untouched until the operator has seen it
        vm.SaveSigningSettingsCommand.Execute(null);
        var saved = ReportSigningSettings.Load(path);
        Assert.Equal(("cheie.pem", "Laborator B", "AAA"), (saved.PrivateKeyPath, saved.Signer, string.Join(";", saved.TrustedPublicKeys)));
        Assert.Contains("au fost salvate", vm.ReportStatus);
    }

    [Fact]
    public void Signing_settings_that_could_be_read_are_saved_at_the_first_press()
    {
        var path = Path.Combine(_k.Dir, "report_signing.json");
        new ReportSigningSettings { Signer = "Laborator A" }.Save(path);
        InvestigationViewModel.SigningSettingsPathOverride = path;
        var vm = new InvestigationViewModel();
        Assert.Equal("Laborator A", vm.SignerName);
        vm.SignerName = "Laborator B";
        vm.SaveSigningSettingsCommand.Execute(null);
        Assert.Contains("au fost salvate", vm.ReportStatus);
        Assert.Equal("Laborator B", ReportSigningSettings.Load(path).Signer);
    }

    [Fact]
    public void The_last_time_of_an_alert_made_from_a_finding_is_the_one_the_finding_knows()
    {
        var first = T0.UtcDateTime;
        var issue = new DetectedIssue { CreatedAt = first, LastSeenUtc = first.AddDays(2) };
        Assert.Equal((first, first.AddDays(2)), ExportText.Times(issue));
        Assert.Contains("Primul eveniment (UTC): 2026-12-01T08:00:00Z; ultimul: 2026-12-03T08:00:00Z.", ExportText.Facts(issue));
        issue.RelatedEvents.Add(new ParsedEvent { TimeCreated = first.AddDays(3) });   // a later attached event still counts
        Assert.Equal((first, first.AddDays(3)), ExportText.Times(issue));
        Assert.Equal((first, first), ExportText.Times(new DetectedIssue { CreatedAt = first, LastSeenUtc = first.AddDays(-1) }));
        Assert.Equal((first, first), ExportText.Times(new DetectedIssue { CreatedAt = first }));
        Assert.Null(ExportText.Times(new DetectedIssue()));
    }
}
