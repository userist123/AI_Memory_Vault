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

    [Fact]
    public void The_disk_journal_gives_the_hour_that_the_typed_history_does_not_write()
    {
        var f = Assert.Single(Found(Typed(@"Remove-Item D:\Contabilitate\facturi.xlsx"), Usn(7, "facturi.xlsx")));
        Assert.Equal(T0.AddMinutes(7), f.FirstSeenUtc!.Value.UtcDateTime);
        Assert.Equal(["EV-000020", "EV-000021"], f.SupportingEvidence.Select(e => e.EvidenceId).Order());
        // two deletions of the same name: which of them was the command's is not known
        Assert.Null(Assert.Single(Found(Typed(@"Remove-Item D:\Contabilitate\facturi.xlsx"), Usn(7, "facturi.xlsx"), Usn(90, "facturi.xlsx"))).FirstSeenUtc);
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
        // the logons of two stations: whose they are for this disk is not known
        Assert.DoesNotContain("Conecta", With(S("ion.popescu", 0, 120), S("ana.ionescu", 0, 120, host: "LAB-PC2")));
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
        Assert.NotNull(f.FirstSeenUtc);   // from the journal of the disk: the history has no hour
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
