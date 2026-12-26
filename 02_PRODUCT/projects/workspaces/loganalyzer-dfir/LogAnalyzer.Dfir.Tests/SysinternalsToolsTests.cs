using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;
using LogAnalyzer.Dfir.Tests.Synthetic;
using LogAnalyzer.Dfir.Windows.Parsers;
using Xunit;
using static LogAnalyzer.Dfir.Tests.W11;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The licences of the Sysinternals tools in the registry of an account: SDelete, PsExec and the others (plan E7).</summary>
public sealed class SysinternalsToolsTests : IDisposable
{
    private static readonly DateTime Written = T0.AddMinutes(30);
    private readonly string _dir = Directory.CreateTempSubdirectory("ladfir_eula_").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private (List<TimelineEvent> Rows, ParseResult Result) Parse(Action<RegfBuilder.Key> fill, string original = @"C:\Users\user\NTUSER.DAT")
    {
        var root = new RegfBuilder.Key("ROOT", Written);
        fill(root);
        var file = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".DAT");
        File.WriteAllBytes(file, RegfBuilder.Build(root, "NTUSER.DAT"));
        var sink = new ListSink();
        using (CaseClock.Use(TimeZoneInfo.Utc))
        {
            var r = new UserHiveParser().Parse(new EvidenceItem { EvidenceId = "EV-7", CaseId = "C", Source = "Registry", SourceType = "ntuser_hive", StoredPath = file, OriginalPath = original }, file, sink, default);
            return (sink.Events.Where(e => e.Source == SysinternalsTools.EventSource).ToList(), r);
        }
    }

    private static void Tool(RegfBuilder.Key root, string tool, uint accepted = 1) => root.Sub(SysinternalsTools.UserKey + "\\" + tool).Value("EulaAccepted", RawDword, BitConverter.GetBytes(accepted));
    private const int RawDword = 4;

    private static string Report(params TimelineEvent[] t) => string.Join("\n", DeletionsText.Lines(Deletions.Of(t), [], TimeZoneInfo.Utc));

    [Fact]
    public void Each_tool_has_a_row_with_the_last_write_of_its_key()
    {
        var (rows, r) = Parse(k => { Tool(k, "SDelete"); Tool(k, "PsExec"); Tool(k, "ProcDump"); Tool(k, "Process Explorer"); });
        Assert.Equal(["ProcDump", "Process Explorer", "PsExec", "SDelete"], rows.Select(e => e.Fields["Tool"]).Order());
        Assert.DoesNotContain(r.Gaps, g => g.Artifact == SysinternalsTools.EventSource);
        var wipe = rows.Single(e => e.Fields["Tool"] == "SDelete");
        Assert.Equal((new DateTimeOffset(Written), "ultima scriere a cheii", "user", "1"), (wipe.Time.Utc!.Value, wipe.TimeSemantics, wipe.User, wipe.Fields["EulaAccepted"]));
        Assert.Equal("Unealta SDelete (Sysinternals), care șterge fișiere fără posibilitate de recuperare, are licența acceptată în profilul „user”. Cheia apare când unealta este pornită prima dată, dar o poate scrie și un script; nu arată ce a făcut unealta.", wipe.Summary);
        Assert.Contains("care rulează comenzi pe alte calculatoare", rows.Single(e => e.Fields["Tool"] == "PsExec").Summary);
        Assert.Contains("salvează memoria unui program", rows.Single(e => e.Fields["Tool"] == "ProcDump").Summary);
        Assert.StartsWith("Unealta Process Explorer (Sysinternals) are licența acceptată", rows.Single(e => e.Fields["Tool"] == "Process Explorer").Summary);
        Assert.All(rows, e => Assert.Equal(("", ""), (e.Process, e.Path)));   // a licence is not a start of the program
    }

    [Fact]
    public void A_profile_without_the_key_says_nothing()
    {
        var (rows, r) = Parse(k => k.Sub(@"Software\Altceva"));
        Assert.Empty(rows);
        Assert.DoesNotContain(r.Gaps, g => g.Artifact == SysinternalsTools.EventSource);
        Assert.DoesNotContain("SDelete", Report());
    }

    [Fact]
    public void A_licence_that_was_only_shown_or_cannot_be_read_is_never_told_as_accepted()
    {
        var (rows, _) = Parse(k =>
        {
            Tool(k, "SDelete", 0);
            k.Sub(SysinternalsTools.UserKey + @"\PsExec").Value("EulaAccepted", RegfBuilder.String, "1");
            k.Sub(SysinternalsTools.UserKey + @"\ProcDump").Value("EulaAccepted", RawDword, new byte[] { 1, 0 });
            k.Sub(SysinternalsTools.UserKey + @"\Autoruns");
        });
        Assert.All(rows, e => Assert.DoesNotContain("are licența acceptată", e.Summary));
        Assert.Contains("și-a afișat licența, care nu a fost acceptată în profilul „user”", rows.Single(e => e.Fields["Tool"] == "SDelete").Summary);
        Assert.Contains("nu este de tipul cunoscut", rows.Single(e => e.Fields["Tool"] == "PsExec").Summary);
        Assert.Contains("nu este de tipul cunoscut", rows.Single(e => e.Fields["Tool"] == "ProcDump").Summary);
        Assert.Contains("are o cheie care nu spune dacă licența a fost acceptată", rows.Single(e => e.Fields["Tool"] == "Autoruns").Summary);
        Assert.Contains("În profilul „user” a fost afișată, dar nu acceptată, licența uneltei SDelete", Report([.. rows]));
    }

    [Fact]
    public void Ten_thousand_keys_are_limited_and_said()
    {
        var (rows, r) = Parse(k => { var tools = k.Sub(SysinternalsTools.UserKey); for (int i = 0; i < 10_000; i++) tools.Sub($"T{i:D5}"); });
        Assert.Equal(SysinternalsTools.MaxTools, rows.Count);
        var gap = Assert.Single(r.Gaps, g => g.Artifact == SysinternalsTools.EventSource);
        Assert.Contains("10.000 de chei în lista uneltelor Sysinternals, peste limita de 500", gap.Reason);
    }

    [Theory]
    [InlineData("a\u202Ecod.exe")]
    [InlineData("x\r\n=cmd|' /C calc'!A0")]
    [InlineData("\u0007\u200F")]
    public void A_hostile_name_stays_text(string name)
    {
        var e = Assert.Single(Parse(k => Tool(k, name)).Rows);
        Assert.DoesNotContain(e.Summary + e.Fields["Tool"], c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format);
        Assert.StartsWith("Unealta ", e.Summary);
    }

    [Fact]
    public void A_name_of_255_characters_is_kept_whole()
    {
        var e = Assert.Single(Parse(k => Tool(k, new string('n', 255))).Rows);
        Assert.Equal(255, e.Fields["Tool"].Length);
    }

    [Theory]
    [InlineData(@"C:\Windows\ServiceProfiles\LocalService\NTUSER.DAT", "în profilul „LocalService”", "LocalService")]
    [InlineData(@"C:\Windows\System32\config\systemprofile\NTUSER.DAT", "în profilul „SYSTEM”", "SYSTEM")]
    [InlineData(@"D:\copie\NTUSER.DAT", "într-un profil al cărui cont nu este cunoscut", "")]
    public void The_registry_of_a_service_account_is_named_as_such(string original, string said, string user)
    {
        var e = Assert.Single(Parse(k => Tool(k, "SDelete"), original).Rows);
        Assert.Contains(said, e.Summary);
        Assert.Equal(user, e.User);
    }

    // ---- where such tools are judged ----

    [Fact]
    public void The_deletion_report_tells_who_has_a_tool_that_deletes_beyond_recovery_and_calls_nothing_deleted()
    {
        var rows = Parse(k => { Tool(k, "SDelete"); Tool(k, "PsExec"); }).Rows;
        var d = Deletions.Of(rows);
        Assert.Empty(d.Files);
        Assert.Empty(d.Commands);
        var text = Report([.. rows]);
        Assert.Contains("În profilul „user” a fost acceptată licența uneltei SDelete, care șterge fișiere fără posibilitate de recuperare; ultima scriere a cheii: 2026-10-01 10:30 UTC (Sysinternals, EV-7). Cheia apare când unealta este pornită prima dată, dar o poate scrie și un script; nu arată ce s-a șters.", text);
        Assert.DoesNotContain("PsExec", text);
        Assert.Empty(DeletionFindings.Run(rows, () => "F-0001"));   // a licence is not a command
        // the reopened case says the same
        var path = Path.Combine(_dir, "deletions.json");
        SavedDeletions.From(d, rows, _ => null)!.Write(path);
        var bare = rows.Select(e => new TimelineEvent { Time = e.Time, Source = e.Source, EvidenceId = e.EvidenceId, Locator = e.Locator, User = e.User, Summary = e.Summary }).ToList();
        Assert.Equal(text, string.Join("\n", DeletionsText.Lines(SavedDeletions.ReadFile(path)!.Over(bare)!, [], TimeZoneInfo.Utc)));
    }

    private static TimelineEvent Wipe(double minute, string account = "user") => Sec(4688, minute, ("SubjectUserName", account), ("SubjectDomainName", "FIRMA"), ("NewProcessName", @"D:\unelte\sdelete64.exe"), ("CommandLine", @"sdelete64 -p 3 ""D:\Acte\contract.docx"""));

    [Fact]
    public void The_finding_about_a_command_of_SDelete_cites_the_key_only_when_it_was_written_with_it()
    {
        var key = Parse(k => Tool(k, "SDelete")).Rows;   // 10:30
        var with = Assert.Single(DeletionFindings.Run([Wipe(30.5), .. key], () => "F-0001"));
        Assert.Contains("Licența uneltei SDelete (Sysinternals) este acceptată în profilul „user”, ultima scriere a cheii: 2026-10-01 10:30 UTC (EV-7).", with.Description);
        Assert.Contains(with.SupportingEvidence, r => r.EvidenceId == "EV-7");
        var later = Assert.Single(DeletionFindings.Run([Wipe(300), .. key], () => "F-0001"));   // the key is of an earlier run
        Assert.Contains("Licența uneltei SDelete", later.Description);
        Assert.DoesNotContain(later.SupportingEvidence, r => r.EvidenceId == "EV-7");
        Assert.DoesNotContain("Licența", Assert.Single(DeletionFindings.Run([Wipe(30.5, "maria"), .. key], () => "F-0001")).Description);                       // the key of another account
        Assert.DoesNotContain("Licența", Assert.Single(DeletionFindings.Run([Wipe(30.5), .. Parse(k => Tool(k, "SDelete", 0)).Rows], () => "F-0001")).Description);   // not accepted
    }

    [Fact]
    public void The_finding_about_PSEXESVC_cites_a_licence_accepted_in_the_same_minutes_and_says_what_it_shows()
    {
        var service = Sys(7045, 30.5, "Service Control Manager", ("ServiceName", "PSEXESVC"), ("ImagePath", @"%SystemRoot%\PSEXESVC.exe"), ("AccountName", "LocalSystem"));
        var key = Parse(k => Tool(k, "PsExec")).Rows;
        var f = One(Run([service, .. key]), "REMOTE-PSEXEC");
        Assert.Contains("Licența uneltei PsExec (Sysinternals) este acceptată în profilul „user”, ultima scriere a cheii: 2026-10-01 10:30 UTC (EV-7), la cel mult două minute de instalarea serviciului. "
            + "Cheia arată că unealta a fost pornită din acel profil sau că un script a scris-o; nu arată cine a intrat pe calculator de la distanță.", f.Description);
        Assert.Contains(f.SupportingEvidence, r => r.EvidenceId == "EV-7");
        Assert.DoesNotContain("Licența", One(Run([service]), "REMOTE-PSEXEC").Description);
        Assert.DoesNotContain(Run(key), f => f.RuleId == "REMOTE-PSEXEC");   // the key alone is not a finding
    }

    private static TimelineEvent At(TimelineEvent e, DateTime utc, string account = "coleg.vechi") => new()
    {
        Time = Timestamp.FromUtc(utc, "", "test"), Source = e.Source, EvidenceId = e.EvidenceId, Locator = e.Locator, User = account, Summary = e.Summary.Replace("„user”", $"„{account}”"),
        Fields = new(e.Fields, StringComparer.OrdinalIgnoreCase) { [SysinternalsTools.AccountField] = account },
    };

    /// <summary>A colleague who once started PsExec has nothing to do with the one who came in years later (R30-2).</summary>
    [Fact]
    public void An_old_licence_names_nobody_in_a_finding_whose_account_is_not_known()
    {
        var service = Sys(7045, 30.5, "Service Control Manager", ("ServiceName", "PSEXESVC"), ("ImagePath", @"%SystemRoot%\PSEXESVC.exe"), ("AccountName", "LocalSystem"));
        var share = Sec(5145, 30.4, ("ShareName", @"\\*\ADMIN$"), ("RelativeTargetName", "PSEXESVC.exe"), ("SubjectUserName", "admin.retea"), ("SubjectDomainName", "FIRMA"), ("IpAddress", "192.0.2.9"));
        var licences = Parse(k => { Tool(k, "PsExec"); Tool(k, "SDelete"); }).Rows;
        var old = licences.Select(k => At(k, new DateTime(2022, 3, 4, 8, 0, 0, DateTimeKind.Utc))).ToList();
        var f = One(Run([service, share, .. old]), "REMOTE-PSEXEC");
        Assert.Equal(Severity.High, f.Severity);
        Assert.DoesNotContain("coleg.vechi", f.Description + f.PlainWhat);
        Assert.DoesNotContain("Licența", f.Description);
        Assert.DoesNotContain(f.SupportingEvidence, r => r.EvidenceId == "EV-7");
        Assert.DoesNotContain("coleg.vechi", One(Run([service, .. licences.Select(k => At(k, T0.AddMinutes(33)))]), "REMOTE-PSEXEC").Description);   // two minutes and a half after it
        Assert.Contains("„coleg.vechi”", One(Run([service, .. licences.Select(k => At(k, T0.AddMinutes(32)))]), "REMOTE-PSEXEC").Description);

        // the same for a command that deletes and whose record has no account
        var command = Sec(4688, 30.5, ("NewProcessName", @"D:\unelte\sdelete64.exe"), ("CommandLine", @"sdelete64 -p 3 ""D:\Acte\contract.docx"""));
        Assert.DoesNotContain("coleg.vechi", Assert.Single(DeletionFindings.Run([command, .. old], () => "F-0001")).Description);
        Assert.Contains("nu arată cine a dat comanda.", Assert.Single(DeletionFindings.Run([command, .. licences], () => "F-0001")).Description);
    }

    /// <summary>The same account name on two computers: the key of one says nothing about a command given on the other.</summary>
    [Fact]
    public void A_licence_of_another_computer_is_not_cited_beside_a_command()
    {
        static TimelineEvent On(TimelineEvent e, string host) => new()
        {
            Time = e.Time, Source = e.Source, EventId = e.EventId, Provider = e.Provider, EvidenceId = e.EvidenceId, Locator = e.Locator, User = e.User, Process = e.Process, Path = e.Path, Host = host, Summary = e.Summary, Fields = e.Fields,
        };
        TimelineEvent[] acts =
        [
            On(Wipe(30.5), "LAB-PC-01"), On(Sys(7045, 30.5, "Service Control Manager", ("ServiceName", "PSEXESVC"), ("ImagePath", @"%SystemRoot%\PSEXESVC.exe"), ("AccountName", "LocalSystem")), "LAB-PC-01"),
            On(Sec(4624, 5, ("TargetUserName", "user"), ("LogonType", "2")), "LAB-PC-02"),
        ];
        foreach (var (host, cited) in new[] { ("LAB-PC-01", true), ("LAB-PC-02", false) })
        {
            var t = acts.Concat(Parse(k => { Tool(k, "SDelete"); Tool(k, "PsExec"); }).Rows.Select(k => On(k, host))).ToList();
            foreach (var f in new[] { Assert.Single(DeletionFindings.Run(t, () => "F-0001")), One(Run([.. t]), "REMOTE-PSEXEC") })
            {
                Assert.Equal(cited, f.Description.Contains("Licența uneltei", StringComparison.Ordinal));
                Assert.Equal(cited, f.SupportingEvidence.Any(r => r.EvidenceId == "EV-7"));
            }
        }
    }

    [Fact]
    public void The_source_has_a_name_and_a_meaning_everywhere()
    {
        Assert.Equal("Uneltele Sysinternals ale unui cont", TimelineSourceNames.Title(SysinternalsTools.EventSource));
        Assert.Equal("registrul (Sysinternals)", LogAnalyzer.Verification.ArtifactKinds.FamilyLabel(SysinternalsTools.EventSource));
        var meaning = new List<string>();
        Core.Services.Details.ItemMeaning.Explain(Parse(k => Tool(k, "SDelete")).Rows[0], meaning);
        Assert.Contains(meaning, m => m.Contains("licența unei unelte Sysinternals"));
        Assert.Contains(meaning, m => m.Contains("ultima scriere a cheii"));
    }
}
