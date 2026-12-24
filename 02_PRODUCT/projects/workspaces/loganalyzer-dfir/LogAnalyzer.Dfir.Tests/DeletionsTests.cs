using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Tests.Demo;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;
using static LogAnalyzer.Dfir.Tests.W11;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Tester T8, point 2: the first question of a client is „cine mi-a șters fișierele”, and no page answered it, although the case held the deletions and the command.</summary>
public sealed class DeletionsTests(DemoFixture demo) : IClassFixture<DemoFixture>
{
    private const string Docs = @"D:\Contabilitate\", Sid = "S-1-5-21-1-2-3-1001";

    private static TimelineEvent Usn(double minute, string name, string reason = "File delete | Close", string path = "", bool fields = true)
    {
        var e = Row("USN", minute, path: path, f: fields ? [("FileName", name), ("Reason", reason)] : []);
        return new TimelineEvent
        {
            Time = e.Time, Source = e.Source, EvidenceId = "EV-000020", Locator = e.Locator, Path = path.Length > 0 ? path : name, Fields = e.Fields,
            Summary = $"USN: {name} — {LogAnalyzer.Dfir.FileSystem.UsnJournalParser.InWords(reason)} (în jurnal: {reason})",
        };
    }

    private static TimelineEvent Bin(double minute, string path, string sid = Sid) => Row("RecycleBin", minute, path: path, f: [("OriginalPath", path), ("OwnerSid", sid)]);

    private static TimelineEvent Typed(string command) => new()
    {
        Time = Timestamp.Unknown(), Source = LogAnalyzer.Dfir.Scripting.PsReadLineHistoryParser.EventSource, EventId = "Command", EvidenceId = "EV-000021", Locator = "line=1",
        Summary = "Comandă PowerShell în istoricul PSReadLine: " + command, Fields = { ["Command"] = command, ["RawLine"] = command },
    };

    private static TimelineEvent Audit(int id, double minute, string handle, string path = "", string mask = "0x10000", string account = "ion.popescu") => Sec(id, minute,
        ("SubjectUserName", account), ("SubjectDomainName", "FIRMA"), ("SubjectLogonId", "0x3e9"), ("HandleId", handle), ("ProcessId", "0x10"), ("ProcessName", @"C:\Windows\explorer.exe"),
        ("ObjectType", path.Length > 0 ? "File" : ""), ("ObjectName", path), ("AccessMask", path.Length > 0 ? mask : ""));

    private static List<string> Lines(params TimelineEvent[] t) => [.. DeletionsText.Lines(Deletions.Of(t), [], TimeZoneInfo.Utc)];
    private static List<string> Brief(params TimelineEvent[] t) => [.. DeletionsText.Lines(Deletions.Of(t), [], TimeZoneInfo.Utc, brief: true)];
    private static string All(params TimelineEvent[] t) => string.Join("\n", Lines(t));

    private static List<Finding> Found(params TimelineEvent[] t)
    {
        int n = 0;
        return DeletionFindings.Run(t, () => $"F-{++n:D4}");
    }

    // ---- the command ----

    [Theory]
    [InlineData(@"Remove-Item D:\Contabilitate\facturi.xlsx", @"D:\Contabilitate\facturi.xlsx")]
    [InlineData(@"Remove-Item -Recurse -Force -Path 'D:\Contabilitate'", @"D:\Contabilitate")]
    [InlineData(@"rm $env:USERPROFILE\Documents\contract.docx -ErrorAction SilentlyContinue", @"$env:USERPROFILE\Documents\contract.docx")]
    [InlineData(@"cmd /c del /f /q ""D:\Arhiva 2026\*.pdf""", @"D:\Arhiva 2026\*.pdf")]
    [InlineData(@"rmdir /s /q D:\Proiecte", @"D:\Proiecte")]
    [InlineData(@"Get-ChildItem D:\Contabilitate -Recurse | Remove-Item -Force", @"D:\Contabilitate")]
    [InlineData(@"sdelete64.exe -p 3 -s D:\Contabilitate", @"D:\Contabilitate")]
    [InlineData(@"cipher /w:D:\Contabilitate", @"D:\Contabilitate")]
    [InlineData("Clear-RecycleBin -Force", CopyCommands.RecycleBin)]
    [InlineData("del contract.docx", "contract.docx")]
    public void A_command_that_deletes_a_users_file_is_a_finding_and_a_line(string command, string target)
    {
        var f = Assert.Single(Found(Typed(command)));
        Assert.Equal(DeletionFindings.RuleId, f.RuleId);
        Assert.Contains(target, f.Title);
        Assert.Contains(target, All(Typed(command)));
        Assert.NotEmpty(f.SupportingEvidence);
    }

    [Theory]
    [InlineData(@"Remove-Item $env:TEMP\setup.zip")]
    [InlineData(@"del /q C:\Windows\Temp\*.*")]
    [InlineData(@"rmdir /s /q D:\cod\proiect\bin")]
    [InlineData(@"rm -r node_modules")]
    [InlineData(@"Remove-Item 'HKCU:\Software\Demo'")]
    [InlineData(@"Remove-Item D:\Contabilitate -Recurse -WhatIf")]
    [InlineData(@"Remove-Item D:\Contabilitate\a.docx -Stream Zone.Identifier")]
    [InlineData(@"Remove-Item $f")]
    [InlineData(@"echo del D:\Contabilitate\a.docx")]
    [InlineData(@"Remove-Item C:\Users\user\AppData\Local\Programe\Cache\x.pdf")]
    [InlineData(@"cipher /e D:\Contabilitate")]
    public void Ordinary_cleaning_is_not_a_finding(string command)
    {
        Assert.Empty(Found(Typed(command)));
        Assert.DoesNotContain("omandă de ștergere", All(Typed(command)));
    }

    [Fact]
    public void A_command_that_deletes_is_not_told_as_a_copy() => Assert.Empty(CopyCommands.Read(@"Remove-Item E:\facturi.zip"));

    [Fact]
    public void The_finding_takes_the_account_and_the_hour_from_the_record()
    {
        var f = Assert.Single(Found(Sec(4688, 5, ("NewProcessName", @"C:\Windows\System32\cmd.exe"), ("CommandLine", @"cmd /c del /q D:\Contabilitate\facturi.xlsx"), ("SubjectUserName", "ion.popescu"), ("SubjectDomainName", "FIRMA"))));
        Assert.EndsWith("ion.popescu", f.User);
        Assert.Equal(Severity.Medium, f.Severity);
        Assert.Equal(T0.AddMinutes(5), f.FirstSeenUtc!.Value.UtcDateTime);
        Assert.Contains("Oamenii își șterg des propriile fișiere", string.Join(" ", f.AlternativeExplanations));
    }

    private static string Journaled(double minute)
    {
        var when = PlainStory.When(T0.AddMinutes(minute), T0.AddMinutes(minute), CaseClock.Zone);
        return "a fost șters " + char.ToLowerInvariant(when[0]) + when[1..];
    }

    /// <summary>Testers P3-1 and T10-1: the hour at which the disk journal shows the file deleted was printed as the hour of the command, in the sentence and in „Când”.</summary>
    [Fact]
    public void The_hour_of_the_deletion_is_told_apart_and_never_as_the_hour_of_the_command()
    {
        var f = Assert.Single(Found(Typed(@"Remove-Item D:\Contabilitate\facturi.xlsx"), Usn(7, "facturi.xlsx")));
        Assert.Null(f.FirstSeenUtc);
        Assert.Null(f.LastSeenUtc);
        Assert.Equal(@"Cineva (probele nu arată contul) a dat, la o oră care nu este înregistrată, o comandă care șterge „D:\Contabilitate\facturi.xlsx”; jurnalul discului arată că un fișier cu acest nume "
            + Journaled(7) + ".", PlainStory.Tell(f, null, TimeZoneInfo.Utc));
        Assert.Equal(["EV-000020", "EV-000021"], f.SupportingEvidence.Select(e => e.EvidenceId).Order());
        // two deletions of the same name: which of them was the command's is not known, and none is told
        var two = Assert.Single(Found(Typed(@"Remove-Item D:\Contabilitate\facturi.xlsx"), Usn(7, "facturi.xlsx"), Usn(90, "facturi.xlsx")));
        Assert.Null(two.FirstSeenUtc);
        Assert.EndsWith("„D:\\Contabilitate\\facturi.xlsx”", two.PlainWhat);
        // a command with its own hour keeps it, and the journal is not told in its sentence
        var own = Assert.Single(Found(Sec(4688, 5, ("NewProcessName", @"C:\Windows\System32\cmd.exe"), ("CommandLine", @"cmd /c del /q D:\Contabilitate\facturi.xlsx"), ("SubjectUserName", "ion.popescu")), Usn(7, "facturi.xlsx")));
        Assert.Equal((T0.AddMinutes(5), T0.AddMinutes(5)), (own.FirstSeenUtc!.Value.UtcDateTime, own.LastSeenUtc!.Value.UtcDateTime));
        Assert.Equal(@"a dat o comandă care șterge „D:\Contabilitate\facturi.xlsx”", own.PlainWhat);
    }

    [Fact]
    public void Several_commands_say_for_how_many_the_hour_is_not_known()
    {
        var none = Assert.Single(Found(Typed(@"Remove-Item D:\Contabilitate\a.xlsx"), Typed(@"Remove-Item D:\Contabilitate\b.xlsx"), Usn(7, "b.xlsx")));
        Assert.Null(none.FirstSeenUtc);
        Assert.Equal(@"a dat, la ore care nu sunt înregistrate, 2 comenzi care șterg „D:\Contabilitate\a.xlsx” și altele; jurnalul discului arată că un fișier cu numele „b.xlsx” " + Journaled(7), none.PlainWhat);
        TimelineEvent Run(double minute, string file) => Sec(4688, minute, ("NewProcessName", @"C:\Windows\System32\cmd.exe"), ("CommandLine", @"cmd /c del /q D:\Contabilitate\" + file));
        var mixed = Assert.Single(Found(Run(5, "a.xlsx"), Typed(@"Remove-Item D:\Contabilitate\b.xlsx"), Usn(7, "b.xlsx")));
        Assert.Equal((T0.AddMinutes(5), T0.AddMinutes(5)), (mixed.FirstSeenUtc!.Value.UtcDateTime, mixed.LastSeenUtc!.Value.UtcDateTime));
        Assert.Equal(@"a dat 2 comenzi care șterg „D:\Contabilitate\a.xlsx” și altele; pentru una dintre ele ora nu este înregistrată; jurnalul discului arată că un fișier cu numele „b.xlsx” " + Journaled(7), mixed.PlainWhat);
    }

    // ---- the section ----

    [Fact]
    public void The_disk_journal_says_what_and_when_and_that_it_does_not_say_who()
    {
        var text = All(Usn(1, "facturi 2026.xlsx"), Usn(2, "contract.docx"));
        Assert.Contains("Au fost șterse 2 fișiere: „facturi 2026.xlsx”, „contract.docx”", text);
        Assert.Contains("EV-000020", text);
        Assert.Contains("Jurnalul discului nu arată contul", text);
        Assert.DoesNotContain("Din contul", text);
        Assert.Contains("A fost șters un fișier: „contract.docx”", All(Usn(2, "contract.docx")));
    }

    [Fact]
    public void Files_of_Windows_and_of_the_programs_are_counted_not_listed()
    {
        var text = All(Usn(1, "contract.docx"), Usn(2, "SETUP.EXE-1A2B0004.pf"), Usn(3, "~WRD0001.tmp"), Usn(4, "f_00a1", path: @"C:\Users\user\AppData\Local\Google\Chrome\User Data\Default\Cache\f_00a1"), Usn(5, "x.cab", path: @"C:\Windows\SoftwareDistribution\Download\x.cab"));
        Assert.Contains("Alte 4 ștergeri sunt de fișiere ale Windows", text);
        Assert.DoesNotContain("SETUP.EXE", text);
        Assert.DoesNotContain("~WRD0001", text);
    }

    private const string RunTrace = "SITUATIE_LUNARA.PDF.EXE-1A2B0004.pf";
    private static Finding Ran(string process = @"C:\Users\user\Downloads\Situatie_lunara.pdf.exe") => new() { FindingId = "F-0019", RuleId = "TEST", Title = "t", Description = "x", Severity = Severity.High, Process = process };
    private static string With(Finding f, bool brief, params TimelineEvent[] t) => string.Join("\n", DeletionsText.Lines(Deletions.Of(t), [f], TimeZoneInfo.Utc, brief: brief));

    /// <summary>Tester P3-5: „O altă ștergere este a unui fișier al Windows…” covered the trace that the program of a serious finding had run.</summary>
    [Fact]
    public void The_deleted_run_trace_of_a_program_with_its_own_finding_is_named()
    {
        var text = With(Ran(), false, Usn(1, "contract.docx"), Usn(2, RunTrace));
        Assert.Contains("A fost ștearsă și urma de rulare (fișierul Prefetch) a programului „Situatie_lunara.pdf.exe” (F-0019), ", text);
        Assert.Contains("(jurnalul de modificări al discului, EV-000020). Windows șterge și singur asemenea urme, iar jurnalul discului nu arată cine a șters.", text);
        Assert.DoesNotContain("O altă ștergere", text);
        Assert.Contains("A fost șters un fișier: „contract.docx”", text);   // the trace is not counted among the files of the user
        // the trace of another program stays counted, not named; a finding found false names nothing
        Assert.Contains("O altă ștergere este a unui fișier al Windows", With(Ran(), false, Usn(2, RunTrace), Usn(3, "NOTEPAD.EXE-11112222.pf")));
        var no = Ran();
        no.Verification = new(StandardState.Contradicted, "test");
        Assert.Contains("O altă ștergere este a unui fișier al Windows", With(no, false, Usn(2, RunTrace)));
        // nothing of the user was deleted: that is still said, and the trace too
        var only = With(Ran(), false, Usn(2, RunTrace));
        Assert.StartsWith("Nu s-au găsit ștergeri de fișiere ale utilizatorilor", only);
        Assert.Contains("A fost ștearsă și urma de rulare", only);
        // Windows keeps at most 29 characters of the name
        Assert.Contains("„Raport_situatie_lunara_contabilitate.exe” (F-0019)", With(Ran(@"E:\Raport_situatie_lunara_contabilitate.exe"), false, Usn(2, "RAPORT_SITUATIE_LUNARA_CONTAB-1A2B0004.pf")));
    }

    [Fact]
    public void The_run_trace_is_named_in_the_short_answer_on_the_page_and_in_a_reopened_case()
    {
        var brief = With(Ran(), true, Usn(1, "contract.docx"), Usn(2, RunTrace));
        var line = brief.Split('\n').Single(l => l.Contains("urma de rulare"));
        Assert.Contains("a programului „Situatie_lunara.pdf.exe” (F-0019)", line);
        Assert.False(InvestigationReportPdfShort.IsTechnical(line), line);
        Assert.Contains("urma de rulare a programului „Situatie_lunara.pdf.exe” (F-0019) (Windows șterge și singur asemenea urme)", DeletionsText.Line(Deletions.Of([Usn(1, "contract.docx"), Usn(2, RunTrace)]), [Ran()]));
        // the record that names the account is told with it
        var known = With(Ran(), false, Sysmon(23, 1, ("User", @"FIRMA\ion.popescu"), ("Image", @"C:\Windows\System32\cmd.exe"), ("TargetFilename", @"C:\Windows\Prefetch\" + RunTrace)), Usn(1.01, RunTrace, path: @"C:\Windows\Prefetch\" + RunTrace));
        Assert.Contains(@"Din contul „FIRMA\ion.popescu” a fost ștearsă și urma de rulare", known);
        Assert.DoesNotContain("O altă ștergere", known);
        var file = Path.Combine(Path.GetTempPath(), "x4_" + Guid.NewGuid().ToString("N") + ".csv");
        try
        {
            TimelineCsv.Write(file, [Usn(1, "contract.docx"), Usn(2, RunTrace)]);
            Assert.Contains("A fost ștearsă și urma de rulare (fișierul Prefetch) a programului „Situatie_lunara.pdf.exe” (F-0019)", With(Ran(), false, [.. TimelineCsv.Read(file)]));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void A_document_replaced_when_it_was_saved_is_not_told_as_deleted()
    {
        var text = All(Usn(1, "raport.docx"), Usn(1.01, "raport.docx", "Rename: new name | Close"));
        Assert.DoesNotContain("A fost șters un fișier", text);
        Assert.StartsWith("Nu s-au găsit ștergeri de fișiere ale utilizatorilor în ce s-a putut citi", text);
    }

    [Fact]
    public void The_bin_names_the_account_of_its_owner()
    {
        var t = new[] { Bin(1, Docs + "a.xlsx"), Bin(2, Docs + "b.xlsx") };
        var known = string.Join("\n", DeletionsText.Lines(Deletions.Of(t), [], TimeZoneInfo.Utc, s => s == Sid ? @"FIRMA\ion.popescu" : null));
        Assert.Contains(@"Din contul „FIRMA\ion.popescu” au fost trimise în Coșul de reciclare 2 fișiere: „D:\Contabilitate\a.xlsx”, „D:\Contabilitate\b.xlsx”", known);
        Assert.Contains("Contul arată sub ce nume s-a lucrat, nu ce om era la tastatură.", known);
        Assert.Contains($"Din contul cu SID {Sid} ", All(t));
        // no name in the case: the short report does not print the number
        Assert.Contains("Dintr-un cont al cărui nume nu este în caz ", string.Join("\n", Brief(t)));
    }

    [Fact]
    public void The_audit_is_a_deletion_only_with_its_confirmation()
    {
        var confirmed = All(Audit(4663, 1, "0x44", Docs + "facturi.xlsx"), Audit(4660, 1, "0x44"));
        Assert.Contains(@"Din contul „FIRMA\ion.popescu” a fost șters un fișier: „D:\Contabilitate\facturi.xlsx”", confirmed);
        Assert.Contains("explorer.exe", confirmed);
        var asked = All(Audit(4663, 1, "0x44", Docs + "facturi.xlsx"));
        Assert.Contains("s-a folosit dreptul de ștergere pe un fișier", asked);
        Assert.Contains("la mutarea sau redenumirea", asked);
        Assert.DoesNotContain("a fost șters", asked);
        // reading a file is no deletion
        Assert.DoesNotContain("facturi.xlsx", All(Audit(4663, 1, "0x44", Docs + "facturi.xlsx", mask: "0x1")));
    }

    [Fact]
    public void Sysmon_names_the_account_and_the_program_and_the_journal_does_not_tell_it_again()
    {
        var text = All(Sysmon(23, 1, ("User", @"FIRMA\ion.popescu"), ("Image", @"C:\Windows\System32\cmd.exe"), ("TargetFilename", Docs + "facturi.xlsx")), Usn(1.01, "facturi.xlsx"));
        Assert.Contains(@"Din contul „FIRMA\ion.popescu” a fost șters un fișier", text);
        Assert.Contains("cmd.exe", text);
        Assert.DoesNotContain("Jurnalul discului nu arată contul", text);
    }

    [Fact]
    public void Who_was_logged_on_is_said_as_what_it_is()
    {
        static LogAnalyzer.Dfir.Identity.HostSession S(string account, double from, double? to, string type = "2", string host = "LAB-PC") => new(host, "0x1", Sid, account, type, "", "", "",
            T0.AddMinutes(from).ToString("o"), to is { } t ? T0.AddMinutes(t).ToString("o") : "", false, "", "", "EV-1", "");
        string With(params LogAnalyzer.Dfir.Identity.HostSession[] s) => string.Join("\n", DeletionsText.Lines(Deletions.Of([Usn(60, "contract.docx")]), [], TimeZoneInfo.Utc, null, s));
        var one = With(S("ion.popescu", 0, 120), S("ana.ionescu", 0, 30), S("svc.backup", 0, 120, "5"));
        Assert.Contains("Conectat atunci la stație, după jurnalul Security: „ion.popescu”; aceasta nu arată cine a șters.", one);
        Assert.DoesNotContain("ana.ionescu", one);
        Assert.DoesNotContain("svc.backup", one);
        Assert.DoesNotContain("Din contul", one);
        // tester P3-9: without a logoff the log shows the last logon before, not that the account was still logged on
        var open = With(S("ion.popescu", 0, null), S("ana.ionescu", -60, -30));
        Assert.Contains($"Ultima autentificare dinainte, după jurnalul Security: „ion.popescu”, la {CaseClock.At(T0, TimeZoneInfo.Utc)}; jurnalul nu arată când s-a închis sesiunea și nici cine a șters.", open);
        Assert.DoesNotContain("Conectat", open);
        Assert.DoesNotContain("ana.ionescu", open);
        // somebody else logged on after, and that session is closed: the open one is not „the last”
        var after = With(S("ion.popescu", 0, null), S("ana.ionescu", 10, 30));
        Assert.Contains("Autentificat mai devreme, după jurnalul Security: „ion.popescu”, la ", after);
        Assert.DoesNotContain("Conectat", after);
        // one session shown by its logoff, another without: each is told as what the log shows
        var both = With(S("ion.popescu", 0, 120), S("ana.ionescu", 10, null));
        Assert.Contains("Conectat atunci la stație, după jurnalul Security: „ion.popescu”; aceasta nu arată cine a șters. Ultima autentificare dinainte, după jurnalul Security: „ana.ionescu”, la ", both);
        Assert.DoesNotContain("Conecta", With(S("ion.popescu", 70, null)));   // after the deletion
        // the logons of two stations: whose they are for this disk is not known
        Assert.DoesNotContain("Conecta", With(S("ion.popescu", 0, 120), S("ana.ionescu", 0, 120, host: "LAB-PC2")));
    }

    /// <summary>The rows of a journal as „fsutil usn readjournal” writes them, read by the parser of the application.</summary>
    private static TimelineEvent[] Journal(params (int Second, string Name, string Reason, string Id)[] rows)
    {
        var file = Path.Combine(Path.GetTempPath(), "v4_" + Guid.NewGuid().ToString("N") + ".csv");
        try
        {
            File.WriteAllLines(file,
            [
                "USN Journal ID    : 0x01dc84b0d77fa447", "First USN         : 100", "Next USN          : 900", "",
                "Usn,File name,File name length,Reason #,Reason,Time stamp,File attributes #,File attributes,File ID,Parent file ID,Source info #,Source info,Security ID,Major version,Minor version,Record length",
                .. rows.Select((r, i) => $"{100 + i},\"{r.Name}\",{r.Name.Length * 2},0x00000000,\"{r.Reason}\",\"01-Oct-26 10:00:{r.Second:D2}\",0x00000020,\"Archive\",{r.Id},P1,0x00000000,\"*NONE*\",0,3,0,96"),
            ]);
            var sink = new ListSink();
            new LogAnalyzer.Dfir.FileSystem.UsnJournalParser(TimeZoneInfo.Utc).Parse(new EvidenceItem { EvidenceId = "EV-000020", CaseId = "C", Source = "usn", SourceType = "usn_journal", StoredPath = file }, file, sink, default);
            return [.. sink.Events];
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void A_file_deleted_on_the_desktop_is_told_by_the_name_it_had_before_the_bin()
    {
        var t = Journal((1, "contract.docx", "Rename: old name", "F1"), (1, "$RABC123.docx", "Rename: new name", "F1"), (1, "$RABC123.docx", "Rename: new name | Close", "F1"),
            (9, "$RABC123.docx", "File delete | Close", "F1"), (9, "$RZZZ999.xlsx", "File delete | Close", "F2"));
        Assert.StartsWith("USN: contract.docx → $RABC123.docx — șters (trimis în Coșul de reciclare)", t[0].Summary);
        Assert.DoesNotContain("File delete", t[0].Summary);   // the words by which the verifier knows that a file is gone
        var file = Path.Combine(Path.GetTempPath(), "v4_" + Guid.NewGuid().ToString("N") + ".csv");
        try
        {
            TimelineCsv.Write(file, t);
            foreach (var text in new[] { All(t), All([.. TimelineCsv.Read(file)]) })
            {
                Assert.Contains("A fost trimis în Coșul de reciclare un fișier: „contract.docx”, la 2026-10-01 10:00", text);
                Assert.Contains("Din Coșul de reciclare au fost eliminate definitiv 2 fișiere: „contract.docx”, la 2026-10-01 10:00", text);
                Assert.Contains("la 1 dintre ele numele de dinainte nu este în jurnal", text);
                Assert.Contains("Jurnalul discului nu arată contul", text);
            }
        }
        finally { File.Delete(file); }
        // told by the bin itself, with the account: not a second time without it
        Assert.DoesNotContain("Jurnalul discului nu arată contul", All([.. t.Take(1), Bin(1.0 / 60, Docs + "contract.docx")]));
    }

    [Fact]
    public void A_file_taken_back_out_of_the_bin_is_not_told_as_deleted()
    {
        var text = All(Journal((1, "contract.docx", "Rename: old name", "F1"), (1, "$RABC123.docx", "Rename: new name | Close", "F1"), (9, "$RABC123.docx", "Rename: old name", "F1"), (9, "contract.docx", "Rename: new name | Close", "F1")));
        Assert.StartsWith("Nu s-au găsit ștergeri de fișiere ale utilizatorilor", text);
        Assert.Contains("Un fișier a fost scos înapoi din Coșul de reciclare", text);
    }

    [Fact]
    public void A_deletion_whose_owner_is_not_known_is_never_told_as_one_of_Windows()
    {
        foreach (var text in new[] { All(Usn(1, "Contabilitate")), string.Join("\n", Brief(Usn(1, "Contabilitate"))) })
        {
            Assert.Contains("Jurnalul discului mai arată o ștergere de fișiere sau foldere al căror nume nu spune ale cui sunt", text);
            Assert.DoesNotContain("ale Windows", text);
        }
        // on another drive than the one of Windows the place says it
        Assert.Contains("„D:\\Proiecte\\plan.dat”", All(Usn(1, "plan.dat", path: @"D:\Proiecte\plan.dat")));
    }

    [Fact]
    public void A_handle_given_again_to_another_file_does_not_tell_the_first_one_as_deleted()
    {
        var text = All(Audit(4663, 1, "0x44", Docs + "facturi.xlsx"), Audit(4656, 2, "0x44", Docs + "alt.tmp"), Audit(4660, 2, "0x44"));
        Assert.DoesNotContain("a fost șters un fișier", text);
        Assert.Contains("s-a folosit dreptul de ștergere pe un fișier: „D:\\Contabilitate\\facturi.xlsx”", text);
    }

    [Fact]
    public void A_file_that_left_the_bin_for_good_is_said()
    {
        Assert.Contains("Din Coșul de reciclare a fost eliminat definitiv un fișier", All(Usn(1, "$RABC123.docx")));
        Assert.Contains("au fost eliminate definitiv 2 fișiere", All(Usn(1, "$RABC123.docx"), Usn(1, "$RABC124.docx")));
    }

    [Fact]
    public void A_case_without_deletions_says_where_it_was_looked_and_what_would_have_shown_them()
    {
        var text = All(Usn(1, "contract.docx", "File create | Close"));
        Assert.StartsWith("Nu s-au găsit ștergeri de fișiere ale utilizatorilor în ce s-a putut citi: jurnalul de modificări al discului.", text);
        Assert.Contains("Aceasta nu dovedește că nu s-a șters nimic.", text);
        Assert.Contains("Coșul de reciclare (fișierele șterse obișnuit, cu contul fiecăruia)", text);
        Assert.Contains("auditul fișierelor (contul și programul care a șters", text);
        Assert.StartsWith("Nu se poate spune: cazul nu are nicio înregistrare dintr-o sursă care arată ștergeri.", All(Row("Prefetch", 1, "x.exe")));
    }

    [Fact]
    public void A_reopened_case_never_denies_a_deletion_that_it_can_no_longer_read()
    {
        var t = new List<TimelineEvent>
        {
            Usn(1, "contract.docx"), Typed(@"Remove-Item D:\Contabilitate\facturi.xlsx"), Bin(3, Docs + "a.xlsx"),
            Audit(4663, 1, "0x44", Docs + "b.xlsx"), Audit(4660, 1, "0x44"),
        };
        var file = Path.Combine(Path.GetTempPath(), "v4_" + Guid.NewGuid().ToString("N") + ".csv");
        try
        {
            TimelineCsv.Write(file, t);
            var text = All([.. TimelineCsv.Read(file)]);
            Assert.Contains("„contract.docx”", text);
            Assert.Contains(@"D:\Contabilitate\facturi.xlsx", text);
            Assert.Contains(@"A fost trimis în Coșul de reciclare un fișier: „D:\Contabilitate\a.xlsx”", text);
            Assert.Contains("al cărui cont este Coșul nu se știe din ce păstrează cazul", text);
            Assert.Contains("analizând din nou cazul", text);
            TimelineCsv.Write(file, t.Skip(3));
            var only = All([.. TimelineCsv.Read(file)]);
            Assert.StartsWith("Nu se poate spune din ce păstrează cazul.", only);
            Assert.DoesNotContain("Nu s-au găsit ștergeri", only);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void The_short_answer_has_at_most_five_lines_without_code_names()
    {
        var t = new[]
        {
            Bin(1, Docs + "a.xlsx"), Audit(4663, 1, "0x44", Docs + "b.xlsx"), Audit(4660, 1, "0x44"), Usn(1, "contract.docx"), Usn(1, "$RABC123.docx"), Usn(2, "x.tmp"), Typed(@"Remove-Item D:\Contabilitate\facturi.xlsx"),
            Sysmon(23, 1, ("User", @"FIRMA\ana.ionescu"), ("Image", @"C:\Windows\System32\cmd.exe"), ("TargetFilename", Docs + "c.xlsx")),
        };
        foreach (var lines in new[] { Brief(t), Brief(Usn(1, "contract.docx")), Brief(Typed(@"Remove-Item D:\Contabilitate\facturi.xlsx")), Brief(Usn(1, "contract.docx", "File create")), Brief() })
        {
            Assert.InRange(lines.Count, 1, DeletionsText.BriefLines);
            Assert.All(lines, l => Assert.False(InvestigationReportPdfShort.IsTechnical(l), l));
        }
        // whatever is left out, not the line that keeps the account apart from the person
        Assert.Equal("Contul arată sub ce nume s-a lucrat, nu ce om era la tastatură.", Brief(t)[^1]);
    }

    // ---- the journal in words ----

    [Theory]
    [InlineData("File delete | Close", "șters")]
    [InlineData("File create | Close", "creat")]
    [InlineData("Rename: new name | Close", "redenumit sau mutat")]
    [InlineData("Data extend | Data overwrite | Close", "conținut schimbat")]
    [InlineData("Named data extend | Close", "proprietăți schimbate")]
    [InlineData("Close", "folosit")]
    public void The_reason_of_the_journal_is_told_in_words(string reason, string words) => Assert.Equal(words, LogAnalyzer.Dfir.FileSystem.UsnJournalParser.InWords(reason));

    // ---- the demonstration ----

    [Fact]
    public void The_demonstration_answers_the_question_on_the_first_page()
    {
        var page = demo.PdfText[..demo.PdfText.IndexOf("Ce nu s-a putut verifica", StringComparison.Ordinal)];
        Assert.Contains(DeletionsText.Heading, page);
        Assert.Contains("sincronizare-demo.zip", page);
        Assert.Contains("Jurnalul discului nu arată contul", page);
        Assert.Contains(demo.Result.Timeline, e => e.Source == "USN" && e.Summary.Contains("șters") && e.Summary.Contains("sincronizare-demo.zip"));
        int n = 0;
        var f = Assert.Single(DeletionFindings.Run(demo.Result.Timeline, () => $"F-{++n:D4}"));
        Assert.Contains("sincronizare-demo.zip", f.Title);
        Assert.Null(f.FirstSeenUtc);   // the history has no hour, and the hour of the disk journal is the deletion's, not the command's
        Assert.Contains("la o oră care nu este înregistrată", f.PlainWhat);
        // the trace of the program that posed as a document is named, not counted among the files of Windows; the last logon has no logoff in the log
        var flat = System.Text.RegularExpressions.Regex.Replace(page, @"\s+", " ");
        Assert.Contains("urma de rulare", flat);
        Assert.Contains("Ultima autentificare dinainte", flat);
        Assert.DoesNotContain("Conectat atunci", flat);
    }

    /// <summary>T8-21: the short report told a step as a riddle and spoke to the specialist about himself.</summary>
    [Fact]
    public void The_short_report_says_what_the_other_finding_shows()
    {
        var numbers = InvestigationReportPdfShort.NumbersOfTitles(demo.Result.Findings);
        var steps = demo.Result.Findings.SelectMany(f => f.RecommendedNextSteps.Where(s => s.StartsWith("Verificați și constatarea „Ce a urmat după conectarea", StringComparison.Ordinal))
            .Select(s => InvestigationReportPdfShort.MeasureFor(new Finding { FindingId = f.FindingId, RuleId = "TEST", Title = f.Title, Description = f.Description, RecommendedNextSteps = [s] }, numbers))).Distinct().ToList();
        Assert.NotEmpty(steps);
        Assert.All(steps, s => Assert.Matches(@"^Verificați și constatarea F-\d{4}: arată ce s-a pornit, s-a deschis și s-a descărcat pe stație de la 10 minute înainte până la 2 ore după conectarea suportului\.$", s));
        Assert.DoesNotContain("Cereți", InvestigationReportPdfShort.SpecialistMeasure);
    }

    [Fact]
    public void The_line_of_the_page_says_the_same()
    {
        var line = InvestigationReportText.DeletedLine(demo.Result.Findings, demo.Result.Timeline);
        Assert.StartsWith("Ce s-a șters și de cine? Șterse: ", line);
        Assert.Contains("care nu arată contul", line);
        Assert.StartsWith("Ce s-a șters și de cine? Nu se poate spune", InvestigationReportText.DeletedLine([], []));
    }
}
