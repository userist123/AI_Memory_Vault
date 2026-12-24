using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.Flow;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Presentation;
using LogAnalyzer.Dfir.Registers;
using Xunit;
using static LogAnalyzer.Dfir.Tests.W11;
using static LogAnalyzer.Dfir.Tests.W14;

namespace LogAnalyzer.Dfir.Tests;

[CollectionDefinition("MediaRegisterFeature", DisableParallelization = true)]
public sealed class MediaRegisterFeatureCollection;

/// <summary>What the application says about a stick: only the moments the traces show, and no advice that leads to the switched-off register.</summary>
[Collection("MediaRegisterFeature")]
public class MediaStatementsTests
{
    private static readonly TimeZoneInfo Bucharest = TimeZoneInfo.FindSystemTimeZoneById("Europe/Bucharest");

    private static TimelineEvent Trace(double minute, string semantics)
    {
        var u = Usb("STICK1", minute, letter: "E");
        return new TimelineEvent { Time = u.Time, Source = u.Source, Fields = u.Fields, EvidenceId = u.EvidenceId, Locator = u.Locator, Summary = u.Summary, TimeSemantics = semantics };
    }

    private static List<TimelineEvent> InstallThenConnectThenRemoval() =>
    [
        Trace(0, UsbDeviceTimes.FirstInstall),
        Trace(10_000, "USB device last arrival (DEVPKEY 0066)"),
        Trace(10_040, "USB device last removal (DEVPKEY 0067)"),
        Sec(4624, 9_990, ("TargetUserName", "ana"), ("TargetLogonId", "0x1"), ("LogonType", "2")),
        Sec(4688, 10_010, ("SubjectUserName", "ana"), ("NewProcessName", @"E:\tool.exe")),
    ];

    private static string Moment(double minute) => Wp14Rules.PlainMoment(new DateTimeOffset(T0.AddMinutes(minute), TimeSpan.Zero));

    private static Finding One(List<Finding> f, string rule) => Assert.Single(f, x => x.RuleId == rule);

    [Fact]
    public void Two_connections_are_counted_with_their_times_never_told_as_one_long_connection()
    {
        var found = Go(InstallThenConnectThenRemoval());
        var history = One(found, "MEDIA-HISTORY").PlainWhat;
        Assert.DoesNotContain("prima dată la începutul acestui interval", history);
        // wave 10: the driver installation is told apart and no longer counted as a proven connection; wave 19 (P3-19): the one connection is told with its beginning and its end
        Assert.Contains($"a fost văzut prima dată {Moment(0)} (instalarea driverului) și are o conectare dovedită, de 40 de minute, ", history);
        var from = LogAnalyzer.Dfir.Language.CaseClock.Local(new DateTimeOffset(T0.AddMinutes(10_000), TimeSpan.Zero));
        Assert.Contains($", între orele {from:HH:mm} și {from.AddMinutes(40):HH:mm} (este posibil", history);
        Assert.DoesNotContain("între orele", PlainStory.Tell(One(found, "MEDIA-HISTORY"), null, Bucharest).Split("o conectare dovedită")[0]);
        Assert.DoesNotContain("de 2 ori", PlainStory.Tell(One(found, "MEDIA-UNKNOWN"), null, Bucharest));
    }

    [Fact]
    public void A_removal_is_not_a_connection_and_a_session_is_said_only_for_the_connections_it_covers()
    {
        var found = Go(InstallThenConnectThenRemoval());
        var usage = One(found, "MEDIA-USAGE");
        // wave 10: one proven connection; the installation is said on its own
        Assert.Contains(": 1 conectare și instalarea driverului, spusă separat.", usage.Description);
        Assert.Contains("1 conectare dovedită; driverul a fost instalat ", usage.PlainWhat);
        Assert.Contains("; la cea de ", usage.PlainWhat);
        Assert.Contains("pentru celelalte momente probele nu arată", usage.PlainWhat);
        var after = One(found, "MEDIA-AFTER-CONNECT");
        Assert.Contains("1 fapt asociat în timp", after.Title);
        Assert.DoesNotContain("F-0", string.Join(" ", found.SelectMany(f => f.RecommendedNextSteps)));
        Assert.Contains(found.SelectMany(f => f.RecommendedNextSteps), step => step.StartsWith("Verificați și constatarea „Ce a urmat după conectarea", StringComparison.Ordinal));
    }

    [Fact]
    public void Overlapping_windows_count_an_event_once()
    {
        var found = Go([Trace(0, UsbDeviceTimes.FirstInstall), Trace(30, "USB device last arrival (DEVPKEY 0066)"),
            Sec(4688, 40, ("SubjectUserName", "ana"), ("NewProcessName", @"E:\tool.exe"))]);
        Assert.Contains("1 fapt asociat în timp", One(found, "MEDIA-AFTER-CONNECT").Title);
    }

    private static string AllText(IEnumerable<Finding> found) => string.Join("\n", found.SelectMany(f =>
        new[] { f.Title, f.Description, f.PlainWhat, f.ClassificationReason, f.AirGap?.ToString() ?? "" }.Concat(f.RecommendedNextSteps).Concat(f.MissingEvidence)));

    [Fact]
    public void An_undetermined_stick_says_why_once_in_one_sentence()
    {
        var text = One(Go(InstallThenConnectThenRemoval()), "MEDIA-UNKNOWN").Description;
        Assert.Contains("Stare: NEDETERMINAT — aplicația nu cunoaște evidența suporturilor", text);
        Assert.DoesNotContain("evidența unității nu este cunoscută aplicației", text);
    }

    [Fact]
    public void With_the_register_switched_off_nothing_sends_the_reader_to_it()
    {
        var found = Go(InstallThenConnectThenRemoval());
        var text = AllText(found);
        Assert.DoesNotContain("registrul de medii", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("registru nedefinit", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("UNKNOWN", One(found, "MEDIA-UNKNOWN").Description);
        Assert.Contains("comparați seria STICK1", One(found, "MEDIA-UNKNOWN").Description);
        Assert.Equal(MediaWording.CompareBySerial, RuleContracts.For("MEDIA-UNKNOWN")!.NextSteps[0]);
        Assert.DoesNotContain(ManualChecks.All, c => (c.Question + c.How + c.ComparedWith).Contains("registrul de medii", StringComparison.OrdinalIgnoreCase)
            || (c.How + c.ComparedWith).Contains("Registrul de medii"));
    }

    [Fact]
    public void With_the_register_switched_on_the_register_texts_return()
    {
        MediaRegisterFeature.Enabled = true;
        try
        {
            Assert.Contains("registru nedefinit", One(Go([Usb("AA001")]), "MEDIA-UNKNOWN").Description);
            Assert.Equal("Definiți registrul de medii.", RuleContracts.For("MEDIA-UNKNOWN")!.NextSteps[0]);
            Assert.Contains(ManualChecks.All, c => c.Question.Contains("registrul de medii"));
            var row = new TransferRegister();
            row.Rows.Add(new TransferRow { RegistrationNumber = "T-1", MediumSerial = "AA001" });
            Assert.Single(TransferChecks.Check(row, null));
            Assert.Contains("registrul de medii", TransferChecks.NoFindingLine(1));
        }
        finally { MediaRegisterFeature.Enabled = MediaRegisterFeature.DefaultEnabled; }
    }

    [Fact]
    public void With_the_register_switched_off_no_transfer_is_reported_for_it_and_zero_transfers_claim_nothing()
    {
        var reg = new TransferRegister();
        reg.Rows.Add(new TransferRow { RegistrationNumber = "T-1", MediumSerial = "AA001" });
        Assert.Empty(TransferChecks.Check(reg, TransferChecks.CheckedAgainst(new MediaRegister())));
        Assert.StartsWith("Nu există transferuri înregistrate în perioada", TransferChecks.NoFindingLine(0));
        Assert.StartsWith("Mediul folosit nu a fost verificat:", TransferChecks.NoFindingLine(2));
    }

    [Fact]
    public void No_contract_shows_a_rule_id_an_english_code_or_a_singular_imperative()
    {
        foreach (var on in new[] { false, true })
        {
            MediaRegisterFeature.Enabled = on;
            try
            {
                var ids = RuleContracts.All.Select(r => r.RuleId).ToList();
                foreach (var c in RuleContracts.All)
                    foreach (var t in new[] { c.Meaning }.Concat(c.Limitations).Concat(c.MissingEvidence).Concat(c.NextSteps))
                    {
                        Assert.False(ids.Any(id => Regex.IsMatch(t, $@"(?<![\w-]){Regex.Escape(id)}(?![\w-])")) || Regex.IsMatch(t, @"\b(MEDIA|AIRGAP|REMOTE|USER-ACTIVITY)-"), $"{c.RuleId}: id de regulă în „{t}”");
                        Assert.False(Regex.IsMatch(t, @"\b(UNKNOWN|AUTHORIZED|High|Low|Medium)\b"), $"{c.RuleId}: cod englezesc în „{t}”");
                        Assert.False(Regex.IsMatch(t, @"(?<![\p{L}])(Deschide(?!/)|Caută|Compară|Verifică|Vezi|tu)(?![\p{L}])"), $"{c.RuleId}: singular în „{t}”");
                    }
            }
            finally { MediaRegisterFeature.Enabled = MediaRegisterFeature.DefaultEnabled; }
        }
    }

    [Fact]
    public void The_reader_is_addressed_in_the_plural_and_times_follow_the_clock_of_the_case()
    {
        Assert.Equal("Cum se verifică", ManualVerification.Heading);
        using (CaseClock.Use(Bucharest))
        {
            var text = One(Go(InstallThenConnectThenRemoval()), "MEDIA-HISTORY").Title;
            Assert.Matches(@"\d{2}:\d{2} \(UTC \d{2}:\d{2}\)", text);
        }
    }
}
