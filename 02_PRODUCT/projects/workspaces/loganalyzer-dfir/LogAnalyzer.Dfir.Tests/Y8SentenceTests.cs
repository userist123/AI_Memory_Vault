using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Privacy;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Wave 8, Y8: the investigation's sentences are true, grammatical and told on one clock.</summary>
public class Y8SentenceTests
{
    private static readonly DateTimeOffset T = new(2026, 11, 11, 8, 43, 0, TimeSpan.Zero);
    private static readonly TimeZoneInfo Bucharest = TimeZoneInfo.FindSystemTimeZoneById("Europe/Bucharest");

    private static Finding F(string rule, string title, Severity severity = Severity.High, string user = "", Confidence confidence = Confidence.High) => new()
    {
        FindingId = "F-1", RuleId = rule, Title = title, Severity = severity, Classification = Classification.Direct, Confidence = confidence, Description = "", Category = "x",
        User = user, Host = "LAB-PC", FirstSeenUtc = T,
    };

    [Fact]
    public void No_rule_of_the_catalogue_is_announced_by_its_title()
    {
        Assert.All(RuleContracts.All, c =>
        {
            var told = PlainStory.Tell(F(c.RuleId, "Titlu tehnic: obiect", Severity.Medium), null, Bucharest);
            Assert.DoesNotContain("S-a observat", told);
            Assert.DoesNotContain("Titlu tehnic", told);
            Assert.DoesNotContain("{o}", told);
            Assert.DoesNotMatch(@"calculatorul LAB-PC, (A|Un|O|Pe|În|Au|Există) ", told);
        });
    }

    [Fact]
    public void A_program_run_from_a_stick_stands_under_the_account_the_evidence_names()
    {
        var run = F("EXEC-FROM-REMOVABLE", "Program rulat de pe un suport amovibil: Situatie_lunara.pdf.exe", user: "operator.demo");
        Assert.Equal("Pe 11 noiembrie 2026, la ora 10:43, pe calculatorul LAB-PC, cineva, folosind contul „operator.demo”, a rulat de pe un suport amovibil programul „Situatie_lunara.pdf.exe”.",
            PlainStory.Tell(run, null, Bucharest));
        var story = Assert.Single(PeopleStory.Build([run], null, f => PlainStory.Tell(f, null, Bucharest)));
        Assert.Equal(PersonStoryKind.Person, story.Kind);
    }

    [Fact]
    public void A_program_only_seen_on_a_stick_is_not_told_as_run_by_anyone()
    {
        var seen = F("EXEC-FROM-REMOVABLE", "Program de pe un suport amovibil (doar văzut): x.exe", user: "operator.demo", confidence: Confidence.Medium);
        var told = PlainStory.Tell(seen, null, Bucharest);
        Assert.Contains("nu este dovedit că a rulat", told);
        Assert.DoesNotContain("operator.demo", told);
    }

    [Theory]
    [InlineData(1, "Dintre ele, unul este program sau script: p1.exe.")]
    [InlineData(2, "Dintre ele, 2 programe sau scripturi: p1.exe; p2.exe.")]
    [InlineData(19, "Dintre ele, 19 programe sau scripturi: p1.exe; ")]
    [InlineData(20, "Dintre ele, 20 de programe sau scripturi: p1.exe; ")]
    [InlineData(101, "Dintre ele, 101 programe sau scripturi: p1.exe; ")]
    public void Programs_among_the_files_are_counted_in_Romanian_and_the_first_of_them_named(int n, string expected)
    {
        var text = Wp14Rules.ProgramsAmong([.. Enumerable.Range(1, n).Select(i => $"p{i}.exe")]);
        Assert.StartsWith(expected, text);
        Assert.Equal(Math.Min(n, 20), text.Split(".exe").Length - 1);
        Assert.EndsWith(n > 20 ? $"p20.exe și încă {n - 20}." : $"p{n}.exe.", text);
    }

    [Theory]
    [InlineData(1, "Singurul serviciu instalat (7045)")]
    [InlineData(2, "Toate cele 2 servicii instalate (7045)")]
    [InlineData(20, "Toate cele 20 de servicii instalate (7045)")]
    public void Installed_services_are_counted_in_Romanian(int n, string start) => Assert.StartsWith(start, AntiForensics.InstalledServicesPresent(n));

    [Theory]
    [InlineData(1, "o zi")]
    [InlineData(8, "8 zile, 8 ore și 5 minute")]
    [InlineData(21, "21 de zile")]
    public void A_clock_jump_is_told_in_words(int days, string expected) =>
        Assert.Equal(expected, TimeManipulation.Human(days == 8 ? new TimeSpan(8, 8, 5, 0) : TimeSpan.FromDays(days)));

    [Theory]
    [InlineData("pwsh.dll", "pwsh.exe", false)]
    [InlineData("Cmd.Exe", "cmd.exe", false)]
    [InlineData("cmd.exe.mui", "cmd.exe", false)]
    [InlineData("psexec.c", "PsExec.exe", false)]
    [InlineData("psexec.c", "PsExec64.exe", false)]
    [InlineData("psexec.c", "svchost.exe", true)]
    [InlineData("cmd.exe", "svchost.exe", true)]
    [InlineData("pwsh.dll", "update.exe", true)]
    [InlineData("cmd.exe", "cmd.scr", true)]
    public void A_dotnet_host_or_PsExec_under_its_own_name_is_not_a_renamed_utility(string original, string file, bool renamed) =>
        Assert.Equal(renamed, AntiForensics.IsRenamedUtility(original, file));

    [Theory]
    [InlineData("12", @"C:\Windows\System32\svchost.exe", AntiForensicResult.NotDetected)]
    [InlineData("2", @"C:\Windows\System32\svchost.exe", AntiForensicResult.Detected)]   // the local store: injected svchost is still seen
    [InlineData("6", @"C:\Windows\System32\svchost.exe", AntiForensicResult.Detected)]
    [InlineData("", @"C:\Windows\System32\svchost.exe", AntiForensicResult.Detected)]
    [InlineData("12", @"C:\Windows\System32\netsh.exe", AntiForensicResult.Detected)]
    public void The_firewall_service_emptying_an_internal_store_is_not_manipulation(string store, string program, AntiForensicResult expected)
    {
        var e = W11.Ev("Microsoft-Windows-Windows Firewall With Advanced Security/Firewall", 2059, 0, "", ("ModifyingApplication", program), ("ModifyingUser", "S-1-5-19"), ("Store Type", store));
        Assert.Equal(expected, AntiForensics.Evaluate([e], []).Single(c => c.Id == "AF16").Result);
    }

    [Fact]
    public void An_old_chain_step_without_a_zone_is_still_told_as_UTC() =>
        Assert.StartsWith("[08:44 UTC] primul", LogAnalyzer.Dfir.Windows.Investigation.InvestigationReportPdf.ChainStepText("[08:44] primul"));

    [Theory]
    [InlineData(EvidenceStatus.Partial, "Nu există jurnale arhivate și nici Windows.old pe această stație", true, false, "")]
    [InlineData(EvidenceStatus.Partial, "Niciun suport extern NTFS conectat la colectare", true, true, "")]
    [InlineData(EvidenceStatus.Failed, "Access is denied: acces refuzat", true, false, "Rulare ca administrator sau import manual al probei")]
    [InlineData(EvidenceStatus.Failed, "Access is denied: acces refuzat", true, true, "Import manual al probei")]
    [InlineData(EvidenceStatus.Partial, "x.db: necopiat, fiindcă nu există o copie de umbră comună", true, true, "Import manual al probei")]
    public void A_gap_says_whether_the_source_is_absent_or_unread_and_offers_only_a_real_alternative(EvidenceStatus status, string error, bool elevation, bool elevated, string alternative)
    {
        var gap = LogAnalyzer.Dfir.Windows.Investigation.GapWording.Of("EventLogCollector", status, [error], elevation, elevated);
        Assert.Equal(alternative, gap.AlternativeSource);
        Assert.Contains(alternative.Length == 0 ? "nu există pe această stație" : "nu a putut fi citită", gap.Impact);
    }

    private static NtfsTimestomp.Hit Hit(string path) => new(NtfsTimestomp.Level.Medium, NtfsTimestomp.Kind.Mismatch,
        new TimelineEvent { Time = Timestamp.FromUtc(T.UtcDateTime, "t", "test"), Source = "MFT", EventId = "", EvidenceId = "EV", Summary = "s", Path = path },
        null, null, null, T.UtcDateTime.AddYears(-1), T.UtcDateTime, null, false);

    [Fact]
    public void A_program_planted_among_the_data_files_of_a_burst_stays_its_own_finding()
    {
        var hits = Enumerable.Range(0, 30).Select(i => Hit($@"\Program Files\Kit\{i}.xml")).Append(Hit(@"\Program Files\Kit\evil.exe")).ToList();
        Assert.Equal(@"\Program Files\Kit\evil.exe", Assert.Single(Wp14Rules.BurstOutliers(hits, [], [])).Path);
    }

    [Fact]
    public void In_a_burst_of_programs_only_the_one_that_ran_or_has_another_finding_leaves()
    {
        var hits = Enumerable.Range(0, 30).Select(i => Hit($@"\Program Files\Kit\{i}.exe")).ToList();
        Assert.Empty(Wp14Rules.BurstOutliers(hits, [], []));
        var ran = new TimelineEvent { Time = Timestamp.FromUtc(T.UtcDateTime, "t", "test"), Source = "Prefetch", EventId = "", EvidenceId = "EV", Summary = "s", Path = @"\VOLUME{1}\PROGRAM FILES\KIT\7.EXE" };
        Assert.Equal(@"\Program Files\Kit\7.exe", Assert.Single(Wp14Rules.BurstOutliers(hits, [ran], [])).Path);
        var other = new Finding { FindingId = "F-9", RuleId = "PERSIST-TASK", Title = "x", Severity = Severity.High, Classification = Classification.Direct, Confidence = Confidence.High, Description = "", Category = "x", File = @"C:\Program Files\Kit\3.exe" };
        Assert.Equal(@"\Program Files\Kit\3.exe", Assert.Single(Wp14Rules.BurstOutliers(hits, [], [other])).Path);
    }

    /// <summary>First run on a Windows 11 desktop: 50 findings with the same words about the programs of one installed kit, each a „medie”.</summary>
    [Fact]
    public void The_programs_of_a_kit_are_explained_by_its_burst_and_only_the_one_that_ran_leaves()
    {
        var hits = Enumerable.Range(0, 300).Select(i => Hit($@"\Kit\c\{i}.h")).Concat(Enumerable.Range(0, 20).Select(i => Hit($@"\Kit\c\{i}.exe"))).ToList();
        Assert.Empty(Wp14Rules.BurstOutliers(hits, [], []));
        var ran = new TimelineEvent { Time = Timestamp.FromUtc(T.UtcDateTime, "t", "test"), Source = "Prefetch", EventId = "", EvidenceId = "EV", Summary = "s", Path = @"\VOLUME{1}\KIT\C\7.EXE" };
        Assert.Equal(@"\Kit\c\7.exe", Assert.Single(Wp14Rules.BurstOutliers(hits, [ran], [])).Path);
        Assert.Equal(19, Wp14Rules.BurstOutliers([.. hits.Take(319)], [], []).Count);      // fewer programs than a burst: each is told
    }

    [Fact]
    public void Scripts_told_with_the_same_words_are_one_line_with_their_number_and_codes()
    {
        Finding S(string id, int times) => new()
        {
            FindingId = id, RuleId = "PS-SUSPICIOUS", Title = "t", Severity = Severity.Medium, Classification = Classification.Candidate, Confidence = Confidence.Medium, Description = "", Category = "x",
            User = "packer", Host = "LAB-PC", FirstSeenUtc = T.AddMinutes(times), PlainWhat = $"a rulat un script PowerShell marcat ca suspect; același script a rulat de {times} de ori",
        };
        using var clock = CaseClock.Use(Bucharest);
        var story = Assert.Single(PeopleStory.Build([S("F-1", 40), S("F-2", 55)], null, f => PlainStory.Tell(f, null, Bucharest)));
        var line = Assert.Single(story.Lines);
        Assert.Contains("2 scripturi diferite", line.Sentence);
        Assert.Contains("F-1, F-2", line.Sentence);
        Assert.Contains("2 constatări", story.Title);
    }

    [Fact]
    public void The_masked_report_masks_the_new_rule_sentences()
    {
        var f = new Finding
        {
            FindingId = "F-1", RuleId = "PERSIST-STARTUP-FOLDER", Title = @"Pornire automată: C:\Users\ionescu\AppData\x.exe", Severity = Severity.High,
            Classification = Classification.Candidate, Confidence = Confidence.Medium, Description = "", Category = "x",
        };
        var sentence = PlainStory.Tell(f, null, Bucharest);
        Assert.Contains("folderul de pornire automată", sentence);
        Assert.Contains("ionescu", sentence);
        var masked = PiiMasker.FromTimeline([], caseUser: "ionescu").Mask(sentence);
        Assert.DoesNotContain("ionescu", masked);
        Assert.Contains("folderul de pornire automată", masked);
    }

    [Theory]
    [InlineData("RunKey", false)]
    [InlineData("HostsFile", false)]
    [InlineData("Artifact:AnyDeskConnectionTrace", false)]
    [InlineData("Security", true)]
    [InlineData("Microsoft-Windows-PowerShell/Operational", true)]
    public void Only_an_event_log_is_named_as_the_channel_and_no_time_source_is_told_without_a_time(string channel, bool shown)
    {
        var f = new Finding
        {
            FindingId = "F-1", RuleId = "HOSTS-ENTRY", Title = "t", Severity = Severity.Medium, Classification = Classification.Candidate, Confidence = Confidence.Medium, Description = "", Category = "x",
        };
        f.SupportingEvidence.Add(new EvidenceRef("EV-1", "line=5", "Fișierul hosts, rândul 5", Channel: channel));
        var text = string.Join("\n", InvestigationReportText.MistakeBlockOf(f, Bucharest, _ => []).Lines);
        Assert.Contains("Fișierul hosts, rândul 5", text);
        Assert.Equal(shown, text.Contains("canal: " + channel));
        Assert.DoesNotContain("Ora din:", text);
    }

    [Fact]
    public void One_omitted_finding_is_told_in_the_singular() =>
        Assert.Equal("… și încă o constatare, nelistată aici.", new PersonStory("x", PersonStoryKind.Person, [], 0, 1).OmittedLine);

    [Theory]
    [InlineData("UTC")]
    [InlineData("America/New_York")]
    public void The_same_evidence_gives_the_same_texts_on_any_computer_when_the_case_is_in_Bucharest(string machine)
    {
        using var clock = CaseClock.Use(Bucharest);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(machine);
        var events = new[] { Sec(4720, 0), Sec(4720, 90) };
        var texts = Texts(events);
        Assert.Contains("(UTC", texts);
        Assert.DoesNotMatch(@"\d{2}:\d{2}(:\d{2})? UTC", texts);
        using (CaseClock.Use(zone)) Assert.NotEqual(texts, Texts(events));   // the texts do follow the case's clock
    }

    private static TimelineEvent Sec(int id, double minutes) => W11.Sec(id, minutes, ("TargetUserName", "labbackup"), ("TargetDomainName", "LAB"),
        ("TargetSid", "S-1-5-21-1-2-3-1105"), ("SubjectUserName", "admin1"), ("SubjectDomainName", "LAB"));

    private static string Texts(IEnumerable<TimelineEvent> events) =>
        string.Join("\n", W11.Run(events.ToList()).Select(f => f.Title + " | " + f.Description + " | " + f.PlainWhat))
        + CaseClock.At(T) + Correlation.ChainSteps([F("PERSIST-TASK", "x")]);
}
