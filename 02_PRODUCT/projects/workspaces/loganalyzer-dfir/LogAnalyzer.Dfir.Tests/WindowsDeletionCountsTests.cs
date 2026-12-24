using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Native;
using LogAnalyzer.Dfir.Windows.Parsers;
using Xunit;
using static LogAnalyzer.Dfir.Tests.W11;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Event 151 of the Ntfs log: Windows counted the deleted files by itself, by program, without their names and without an account (plan E7).</summary>
public sealed class WindowsDeletionCountsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ladfir_ntfs151_").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private const string Provider = "Microsoft-Windows-Ntfs", NoFile = "Înregistrarea nu spune ce fișiere și nici ce cont";

    private static TimelineEvent On(TimelineEvent e, string host) => new() { Time = e.Time, Source = e.Source, EventId = e.EventId, Provider = e.Provider, EvidenceId = e.EvidenceId, Locator = e.Locator, Host = host, Summary = e.Summary, Fields = e.Fields };

    /// <summary>As Windows 11 build 22621 writes it.</summary>
    private static TimelineEvent Eleven(double minute, string total, string names, string desktop = "0", string documents = "0", string seconds = "3600", string other = "0", string? logged = null, string volume = "C:") =>
        Ev(WindowsDeletionCounts.Channel, 151, minute, Provider, ("VolumeName", volume), ("SecondsElapsed", seconds), ("TotalCountDeleteFile", total), ("TotalCountDeleteFileLogged", logged ?? total), ("ProcessNamesArray", names),
            ("CountDeletesInDesktopArray", desktop), ("CountDeletesInDocumentsArray", documents), ("CountDeletesInDownloadsArray", "0"), ("CountDeletesInOtherArray", other));

    /// <summary>As Windows 10 build 19041 writes it: one record for each program.</summary>
    private static TimelineEvent Ten(double minute, string total, string name, string own, string seconds = "3604") =>
        Ev(WindowsDeletionCounts.Channel, 151, minute, Provider, ("VolumeName", "C:"), ("SecondsElapsed", seconds), ("TotalCountDeleteFile", total), ("TotalCountDeleteFileLogged", total), ("ProcessName", name), ("CountDeleteFile", own));

    private static string All(params TimelineEvent[] t) => string.Join("\n", DeletionsText.Lines(Deletions.Of(t), [], TimeZoneInfo.Utc));
    private static string Brief(params TimelineEvent[] t) => string.Join("\n", DeletionsText.Lines(Deletions.Of(t), [], TimeZoneInfo.Utc, brief: true));
    private static CountedDeletions One(params TimelineEvent[] t) => Assert.Single(Deletions.Of(t).Counted.Told);

    // ---- the ordinary cases ----

    [Fact]
    public void The_report_says_what_Windows_11_counted_and_what_it_does_not_say()
    {
        var text = All(Eleven(60, "12", "explorer.exe", desktop: "9", documents: "3"));
        Assert.Contains("Windows a numărat singur: în cele 60 de minute dinainte de 2026-10-01 11:00 UTC, 12 fișiere au fost șterse din Desktop (9) și Documente (3) de programul „explorer.exe”. "
            + "Windows scrie numele programelor scurtat la 14 litere. Înregistrarea nu spune ce fișiere și nici ce cont (jurnalul Ntfs, evenimentul 151, EV-1).", text);
        Assert.StartsWith("Nicio înregistrare din caz nu numește fișiere ale utilizatorilor care au fost șterse; Windows a numărat însă ștergeri, fără să le numească.", text);
        Assert.DoesNotContain("verificați ce program", text);
        Assert.Contains("12 fișiere au fost șterse din Desktop (9) și Documente (3)", Brief(Eleven(60, "12", "explorer.exe", desktop: "9", documents: "3")));
        Assert.Contains("12 fișiere numărate de Windows în cele 60 de minute dinainte de", DeletionsText.Line(Deletions.Of([Eleven(60, "12", "explorer.exe", desktop: "12")]), []));
        Assert.Contains("un fișier a fost șters din Desktop de programul", All(Eleven(60, "1", "explorer.exe", desktop: "1")));
    }

    [Fact]
    public void The_records_of_Windows_10_for_one_count_are_told_once()
    {
        TimelineEvent[] t = [Ten(60, "30", "svchost.exe", "20"), Ten(60, "30", "explorer.exe", "7"), Ten(60, "30", "MicrosoftEdge.", "3"), Ten(125, "4", "svchost.exe", "4")];
        var text = All(t);
        Assert.Contains("30 de fișiere au fost șterse de 3 programe: „svchost.exe” (20), „explorer.exe” (7) și „MicrosoftEdge.” (3).", text);
        Assert.Contains("nu spune ce fișiere, din ce foldere și nici ce cont; pot fi și fișiere temporare", text);
        Assert.Equal(2, Deletions.Of(t).Counted.Told.Count);
        Assert.DoesNotContain("30", Brief(t));   // for a reader who is not a specialist, the number of temporary files says nothing
        Assert.Contains("„svchost.exe” (20); pentru 10 fișiere programul nu este scris", All(t[0]));   // the records of the other programs are not in the case
    }

    [Fact]
    public void Without_the_event_nothing_changes()
    {
        TimelineEvent[] t = [Row("RecycleBin", 12, path: @"D:\Acte\contract.docx", f: [("OriginalPath", @"D:\Acte\contract.docx"), ("OwnerSid", "S-1-5-21-1-2-3-1001")])];
        Assert.Same(WindowsCounts.None, Deletions.Of(t).Counted);
        Assert.DoesNotContain("numărat", All(t));
        Assert.DoesNotContain("Ntfs", All(t));
        Assert.DoesNotContain("numărat", All());
        Assert.Contains("nu are nicio înregistrare dintr-o sursă care arată ștergeri", All());
    }

    [Fact]
    public void The_count_is_never_a_deleted_file_and_changes_no_number()
    {
        var bin = Row("RecycleBin", 12, path: @"C:\Users\user\Desktop\contract.docx", f: [("OriginalPath", @"C:\Users\user\Desktop\contract.docx"), ("OwnerSid", "S-1-5-21-1-2-3-1001")]);
        DeletionReport without = Deletions.Of([bin]), with = Deletions.Of([bin, Eleven(60, "12", "explorer.exe", desktop: "12")]);
        Assert.Equal(without.Files, with.Files);
        Assert.Equal((without.Other, without.Unplaced, without.Lost, without.Commands.Count, without.FromBin.Count), (with.Other, with.Unplaced, with.Lost, with.Commands.Count, with.FromBin.Count));
        Assert.Equal(without.Missing, with.Missing);
        var text = All(bin, Eleven(60, "12", "explorer.exe", desktop: "12"));
        Assert.Contains("Numărul nu se adună la ștergerile spuse mai sus: pot fi aceleași fișiere.", text);   // it is not known whether Windows counts what goes to the bin
        Assert.Empty(DeletionFindings.Run([Eleven(60, "5000", "sterge.exe", desktop: "5000")], () => "F-0001"));   // no finding of its own
    }

    // ---- a program to look at ----

    [Theory]
    [InlineData("sterge.exe", "100", true)]
    [InlineData("sterge.exe", "99", false)]
    [InlineData("explorer.exe", "5000", false)]
    [InlineData("WINWORD.EXE", "5000", false)]
    [InlineData("msedgewebview2", "5000", false)]   // cut by Windows
    [InlineData("MicrosoftEdgeU", "5000", false)]
    public void Many_files_of_a_program_that_is_not_usual_ask_for_a_check(string program, string files, bool asks)
    {
        var text = All(Eleven(60, files, program, desktop: files));
        Assert.Equal(asks, text.Contains($"Programul „{program}” a șters astfel 100 de fișiere din folderele utilizatorului: verificați ce program este și cine l-a pornit."));
        Assert.Equal(asks, text.Contains("verificați ce program"));
    }

    [Fact]
    public void Thousands_of_files_on_Windows_10_ask_for_nothing() => Assert.DoesNotContain("verificați ce program", All(Ten(60, "8247", "sterge.exe", "8247")));

    // ---- beside the other sources ----

    /// <summary>A row of the change journal as this application reads it: with the volume and the number of the journal.</summary>
    private static TimelineEvent Usn(double minute, string path, string reason = "File delete | Close", string volume = "C:", string journal = "0x01dd6eca2b00544f", string evidence = "EV-2", string attributes = "Archive")
    {
        var e = Row("USN", minute, path: path, f: [("FileName", path[(path.LastIndexOf('\\') + 1)..]), ("Reason", reason), ("Volume", volume), ("JournalId", journal), ("Attributes", attributes)]);
        return evidence == e.EvidenceId ? e : new() { Time = e.Time, Source = e.Source, EvidenceId = evidence, Path = e.Path, Locator = e.Locator, Summary = e.Summary, Fields = e.Fields };
    }
    private static TimelineEvent Gone(double minute, string path) => Sysmon(23, minute, ("TargetFilename", path), ("Image", @"C:\Windows\explorer.exe"), ("User", @"FIRMA\ion.popescu"));

    /// <summary>A record of the journal before the interval of a count made at minute 60, and one after it: the journal holds all of it.</summary>
    private static readonly TimelineEvent[] Around = [Usn(-30, @"…\Windows\Temp\a.tmp"), Usn(75, @"…\Windows\Temp\b.tmp")];

    private const string Alone = "Cazul nu are o altă sursă despre care se știe că acoperă tot acest interval, deci numărul nu se poate compara.";

    [Fact]
    public void A_journal_that_holds_the_whole_interval_agrees_or_has_fewer()
    {
        TimelineEvent[] seen = [.. Around, Usn(10, @"…\Users\user\Desktop\a.docx"), Usn(20, @"…\Users\user\Documents\b.docx"), Gone(20.01, @"C:\Users\user\Documents\b.docx"), Usn(30, @"…\Windows\Temp\x.tmp"), Usn(-20, @"…\Users\user\Desktop\inainte.docx")];
        Assert.Contains(" Jurnalul de modificări al discului arată în același interval tot 2 ștergeri din aceste foldere.", All([.. seen, Eleven(60, "2", "explorer.exe", desktop: "1", documents: "1")]));
        var fewer = All([.. seen, Eleven(60, "7", "explorer.exe", desktop: "6", documents: "1")]);
        Assert.Contains(" Jurnalul de modificări al discului, care acoperă tot acest interval, arată 2 ștergeri din aceste foldere. Diferența singură nu arată că s-a ascuns o ștergere: ", fewer);
        var none = All([.. Around, Usn(-20, @"…\Users\user\Desktop\inainte.docx"), Eleven(60, "7", "explorer.exe", desktop: "7")]);
        Assert.Contains(" Jurnalul de modificări al discului, care acoperă tot acest interval, nu arată nicio ștergere din aceste foldere. Diferența singură nu arată că s-a ascuns o ștergere: ", none);
        foreach (var text in new[] { fewer, none }) { Assert.DoesNotContain("nicio altă sursă", text); Assert.DoesNotContain(Alone, text); }
    }

    /// <summary>A change journal that was wrapped, or that is of another disk, is not a proof that something was hidden (R30-1).</summary>
    [Fact]
    public void A_source_that_does_not_hold_the_whole_interval_is_never_compared()
    {
        const string desk = @"…\Users\user\Desktop\a.docx";
        foreach (var others in new TimelineEvent[][]
        {
            [],                                                                                        // only the count
            [Usn(59, desk)],                                                                           // the journal begins in the last minute
            [Usn(10, desk), Usn(75, @"…\Windows\Temp\b.tmp")],                                        // it begins after the interval does
            [Usn(-30, @"…\Windows\Temp\a.tmp"), Usn(10, desk)],                                       // it ends before the interval does
            [Gone(-30, @"C:\Users\user\Desktop\x.docx"), Gone(10, @"C:\Users\user\Desktop\a.docx"), Gone(75, @"C:\Users\user\Desktop\y.docx")],   // Sysmon writes only what its configuration asks
            [Usn(-30, @"…\x.tmp", volume: "E:"), Usn(75, @"…\y.tmp", volume: "E:")],                   // the journal of a stick
            [Usn(-30, @"…\x.tmp", volume: ""), Usn(10, desk, volume: ""), Usn(75, @"…\y.tmp", volume: "")],   // it is not known of which disk it is
            [Usn(-30, @"…\x.tmp"), Usn(75, @"…\y.tmp", journal: "0x01dd6eca2b009999")],                // deleted and made again: two journals with a hole between them
            [Usn(-30, @"…\x.tmp"), Usn(75, @"…\y.tmp", evidence: "EV-9")],                             // two copies made on two days
        })
        {
            TimelineEvent[] t = [.. others, Eleven(60, "7", "explorer.exe", desktop: "7")];
            var text = All(t);
            Assert.Contains(Alone, text);
            Assert.Null(One(t).Elsewhere);
            Assert.DoesNotContain("nicio ștergere din aceste foldere", text);
            Assert.DoesNotContain("nu apar", text);
            Assert.DoesNotContain("Diferența", text);
        }
        Assert.Contains(Alone, All([.. Around, Eleven(60, "7", "explorer.exe", desktop: "7", volume: "D:")]));             // the count is of another disk than the journal
        Assert.Contains(Alone, All([Usn(-30, @"…\x.tmp", volume: "E:"), Usn(75, @"…\y.tmp", volume: "E:"), Eleven(60, "7", "explorer.exe", desktop: "7", volume: "E:")]));   // the same letter can be another stick
        Assert.Contains(Alone, All([.. Around, Eleven(60, "7", "explorer.exe", desktop: "7", volume: @"\\?\Volume{1}")]));   // of a disk without a letter
        Assert.DoesNotContain("se poate compara", All(Ten(60, "30", "svchost.exe", "30")));                              // a count of temporary files too: nothing is compared with it
    }

    [Fact]
    public void Each_deletion_of_the_journal_is_counted_and_each_folder_is_compared_with_its_own_number()
    {
        // a program that writes and deletes the same file again and again within seconds
        var again = Enumerable.Range(0, 5).Select(i => Usn(10 + i / 60.0, @"…\Users\user\Desktop\a.docx", "File create | File delete | Close"));
        Assert.Equal(5, One([.. Around, .. again, Eleven(60, "5", "explorer.exe", desktop: "5")]).Elsewhere);
        // the same total from other folders is not the same files
        TimelineEvent[] desk = [.. Around, Usn(10, @"…\Users\user\Desktop\a.docx"), Usn(11, @"…\Users\user\Desktop\b.docx"), Usn(12, @"…\Users\user\Documents\c.docx")];
        Assert.Null(One([.. desk, Eleven(60, "3", "explorer.exe", desktop: "1", documents: "2")]).Elsewhere);
        Assert.Null(One([.. desk, Eleven(60, "7", "explorer.exe", desktop: "7")]).Elsewhere);   // the count has nothing from Documents, the journal has
        // the record keeps whole seconds: a deletion of the first second is in the count too
        Assert.Equal(1, One([.. Around, Usn(-0.01, @"…\Users\user\Desktop\a.docx"), Eleven(60, "1", "explorer.exe", desktop: "1")]).Elsewhere);
        // the same journal copied twice into the case is read once
        TimelineEvent[] copy = [.. Around, Usn(10, @"…\Users\user\Desktop\a.docx")];
        Assert.Equal(1, One([.. copy, .. copy.Select(e => Usn((e.Time.Utc!.Value - T0).TotalMinutes, e.Path, evidence: "EV-9")), Eleven(60, "2", "explorer.exe", desktop: "2")]).Elsewhere);
    }

    /// <summary>The journal as the application writes and reads it, up to the sentence of the report.</summary>
    [Fact]
    public void The_journal_read_from_the_station_says_its_volume()
    {
        List<TimelineEvent> Read(string name)
        {
            UsnRecord R(long usn, string file, uint reason, double minute, ulong id, ulong parent) => new(usn, file, reason, new DateTimeOffset(T0.AddMinutes(minute)), 0x20, id, parent, 0, 0, 2, 0, 80);
            var path = Path.Combine(_dir, name);
            using (var w = new StreamWriter(path))
                UsnJournalNative.WriteCsv(w, new UsnJournalInfo(7, 0, 900), [R(1, "Users", 0x80000100, -30, 10, 5), R(2, "user", 0x80000100, -29, 11, 10), R(3, "Desktop", 0x80000100, -28, 12, 11), R(4, "a.docx", 0x80000200, 10, 13, 12), R(5, "x.tmp", 0x80000100, 75, 14, 12)], TimeZoneInfo.Utc);
            var sink = new ListSink();
            new LogAnalyzer.Dfir.FileSystem.UsnJournalParser(TimeZoneInfo.Utc).Parse(new EvidenceItem { EvidenceId = "EV-U", CaseId = "C", Source = "USN", SourceType = "usn_journal", StoredPath = path }, path, sink, default);
            return sink.Events;
        }
        Assert.Contains("tot o ștergere din aceste foldere", All([.. Read("usn_C.csv"), Eleven(60, "1", "explorer.exe", desktop: "1")]));
        Assert.Contains(Alone, All([.. Read("usn_E.csv"), Eleven(60, "1", "explorer.exe", desktop: "1")]));
        Assert.Contains(Alone, All([.. Read("export.csv"), Eleven(60, "1", "explorer.exe", desktop: "1")]));
    }

    [Fact]
    public void Numbers_that_are_not_of_the_same_kind_stay_apart()
    {
        var count = Eleven(60, "7", "explorer.exe", desktop: "7");
        TimelineEvent named = Usn(10, @"…\Users\user\Desktop\a.docx");
        foreach (var t in new TimelineEvent[][]
        {
            [named, Usn(11, "b.docx"), count],                                             // the journal does not say its folder
            [named, Usn(11, @"…\Proiecte\b.docx"), count],
            [named, Usn(12, @"…\$RABC123.docx", "Rename: new name | Close"), count],      // sent to the bin
            [named, Eleven(60, "7", "explorer.exe", desktop: "5", other: "2")],            // folders that are not named
            [named, Eleven(60, "7", "explorer.exe", desktop: "7", seconds: "0")],
            [named, Usn(13, @"…\Users\user\Desktop\b.docx"), Eleven(60, "1", "explorer.exe", desktop: "1")],   // the others have more
            [named, Usn(14, @"…\Users\user\OneDrive\Documente\b.docx"), count],          // Documents can have been moved there
            [named, Usn(15, @"…\Users\user\Desktop\Vechi", attributes: "Directory"), count],   // whether Windows counts folders is not known
            [named, Gone(16, @"C:\Users\user\Desktop\c.docx"), count],                    // Sysmon has one that the journal does not
        }.Select(t => (TimelineEvent[])[.. Around, .. t]))
        {
            Assert.Null(One(t).Elsewhere);
            Assert.Contains("Numărul nu se adună la ștergerile spuse mai sus: pot fi aceleași fișiere.", All(t));
            Assert.DoesNotContain("Diferența", All(t));
        }
    }

    [Fact]
    public void A_command_that_deletes_says_that_Windows_counted_for_its_program_in_the_same_interval()
    {
        TimelineEvent Command(double minute) => new()
        {
            Time = Timestamp.FromUtc(T0.AddMinutes(minute), "", "test"), Source = "EventLog:Security", EventId = "4688", Provider = "Microsoft-Windows-Security-Auditing", EvidenceId = "EV-3", Locator = "EventRecordID=1", Summary = "t",
            Process = @"C:\Windows\System32\cmd.exe", Fields = { ["SubjectUserName"] = "ion.popescu", ["NewProcessName"] = @"C:\Windows\System32\cmd.exe", ["CommandLine"] = @"cmd /c del /q ""D:\Arhiva 2026\oferta.pdf""" },
        };
        string Said(params TimelineEvent[] t) => Assert.Single(DeletionFindings.Run(t, () => "F-0001")).Description;
        Assert.Contains("Windows a numărat singur 9 fișiere șterse de programul „cmd.exe” în cele 60 de minute dinainte de 2026-10-01 11:00 UTC, interval în care s-a dat și comanda; numărătoarea este despre Desktop și Documente de pe unitatea D: și nu spune ce fișiere (EV-1).",
            Said(Command(30), Eleven(60, "9", "cmd.exe", desktop: "8", documents: "1", volume: "D:")));
        Assert.DoesNotContain("numărat", Said(Command(-30), Eleven(60, "9", "cmd.exe", desktop: "9", volume: "D:")));       // before the interval
        Assert.DoesNotContain("numărat", Said(Command(30), Eleven(60, "9", "explorer.exe", desktop: "9", volume: "D:")));   // another program
        Assert.All(Assert.Single(DeletionFindings.Run([Command(30), Eleven(60, "9", "cmd.exe", desktop: "9", volume: "D:")], () => "F-0001")).SupportingEvidence, r => Assert.Equal("EV-3", r.EvidenceId));   // it does not prove the command
    }

    /// <summary>A count of C: cannot hold a file that a command deleted on D: (R30-3).</summary>
    [Fact]
    public void A_count_of_another_disk_is_not_told_beside_a_command()
    {
        static string Said(string what, params TimelineEvent[] counts) => Assert.Single(DeletionFindings.Run([new()
        {
            Time = Timestamp.FromUtc(T0.AddMinutes(30), "", "test"), Source = "EventLog:Security", EventId = "4688", Provider = "Microsoft-Windows-Security-Auditing", EvidenceId = "EV-3", Locator = "EventRecordID=1", Summary = "t",
            Process = @"C:\Windows\System32\cmd.exe", Fields = { ["SubjectUserName"] = "ion.popescu", ["NewProcessName"] = @"C:\Windows\System32\cmd.exe", ["CommandLine"] = $"cmd /c del /q {what}" },
        }, .. counts], () => "F-0001")).Description;
        var desk = Eleven(60, "9", "cmd.exe", desktop: "9");
        Assert.DoesNotContain("numărat", Said(@"""D:\Arhiva 2026\oferta.pdf""", desk));
        Assert.DoesNotContain("numărat", Said(@"""D:\Arhiva 2026\oferta.pdf""", Ten(60, "9", "cmd.exe", "9")));
        Assert.DoesNotContain("numărat", Said(@"""\\srv01\date\oferta.pdf""", desk));                                   // the server counts what is deleted on it
        Assert.DoesNotContain("numărat", Said(@"""D:\Arhiva 2026\oferta, final.pdf""", desk));                            // the name has a comma in it (R36-2)
        Assert.DoesNotContain("numărat", Said(@"""\\srv01\date\oferta, final.pdf""", desk));
        Assert.Contains("de pe unitatea C:", Said(@"""C:\Acte\oferta, final.pdf""", desk));
        Assert.DoesNotContain("numărat", Said(@"""C:\Acte\oferta.pdf""", Eleven(60, "9", "cmd.exe", desktop: "9", volume: "E:")));
        Assert.Contains("numărătoarea este despre Desktop de pe unitatea C: și nu spune ce fișiere (EV-1).", Said(@"""C:\Acte\oferta.pdf""", desk));
        Assert.Contains("numărătoarea este despre Desktop de pe unitatea C: și nu spune ce fișiere (EV-1).", Said("oferta.pdf", desk));   // the text does not say the disk
        Assert.Contains("numărătoarea este despre unitatea C: și nu spune ce fișiere și nici din ce foldere (EV-1).", Said("oferta.pdf", Ten(60, "9", "cmd.exe", "9")));
        Assert.Contains("unitatea D:", Said(@"""D:\Arhiva 2026\oferta.pdf""", desk, Eleven(60, "4", "cmd.exe", desktop: "4", volume: "D:")));   // of two counts, the one of its disk
    }

    // ---- the files whose program is written ----

    /// <summary>TotalCountDeleteFileLogged: „%7 of the deletions recorded their process names”. The others are of nobody (R30-4).</summary>
    [Fact]
    public void Only_the_files_whose_program_is_written_are_given_to_a_program()
    {
        var text = All(Eleven(60, "500", "sterge.exe", desktop: "500", logged: "3"));
        Assert.Contains("500 de fișiere au fost șterse din Desktop de programul „sterge.exe” (3); pentru 497 de fișiere programul nu este scris.", text);
        Assert.DoesNotContain("verificați ce program", text);
        Assert.Contains("Programul „sterge.exe” a șters astfel 150 de fișiere din folderele utilizatorului: verificați", All(Eleven(60, "500", "sterge.exe", desktop: "500", logged: "150")));

        var none = All(Eleven(60, "500", "sterge.exe", desktop: "500", logged: "0"));
        Assert.Contains("500 de fișiere au fost șterse din Desktop; înregistrarea scrie numele „sterge.exe”, dar și că pentru niciun fișier nu a notat programul.", none);
        Assert.DoesNotContain("verificați ce program", none);

        var two = All(Eleven(60, "500", "a.exe,b.exe", desktop: "300,200", logged: "3"));
        Assert.Contains("500 de fișiere au fost șterse din Desktop; înregistrarea spune programul numai pentru 3 dintre ele (scris astfel: „a.exe, b.exe”), iar pentru celelalte 497 nu îl spune.", two);
        Assert.DoesNotContain("verificați ce program", two);
        // however the ten files that are over are divided, most of them are of one program (R36-3)
        var most = All(Eleven(60, "500", "sterge.exe,b.exe", desktop: "480,20", logged: "490"));
        Assert.Contains("înregistrarea spune programul numai pentru 490 dintre ele (scris astfel: „sterge.exe, b.exe”)", most);
        Assert.Contains("Programul „sterge.exe” a șters astfel cel puțin 470 de fișiere din folderele utilizatorului: verificați ce program este și cine l-a pornit.", most);
        Assert.DoesNotContain("verificați ce program", All(Eleven(60, "500", "explorer.exe,b.exe", desktop: "480,20", logged: "490")));
        Assert.DoesNotContain("verificați ce program", All(Eleven(60, "300", "sterge.exe,b.exe", desktop: "150,150", logged: "240")));   // 90 of each
        Assert.Contains("numai pentru 3 dintre ele (scris astfel: „a.exe,b.exe”)", All(Eleven(60, "500", "a.exe,b.exe", desktop: "500", documents: "0,0", logged: "3")));   // lists of two lengths
        Assert.Contains("de 2 programe: „a.exe” (3) și „b.exe” (1); pentru 6 fișiere programul nu este scris", All(Eleven(60, "10", "a.exe,b.exe", desktop: "3,1", logged: "4")));

        // Windows 10: one record for each program
        TimelineEvent Old(string own, string logged) => Ev(WindowsDeletionCounts.Channel, 151, 60, Provider, ("VolumeName", "C:"), ("SecondsElapsed", "3600"), ("TotalCountDeleteFile", "30"), ("TotalCountDeleteFileLogged", logged), ("ProcessName", "sterge.exe"), ("CountDeleteFile", own));
        var row = Old("20", "3");
        Assert.Contains("30 de fișiere au fost șterse; înregistrarea spune programul numai pentru 3 dintre ele (scris astfel: „sterge.exe”), iar pentru celelalte 27 nu îl spune.", All(row));
        Assert.Contains("numai pentru 3 dintre ele", WindowsDeletionCounts.Row(Provider, 151, k => row.Fields.GetValueOrDefault(k)));
        Assert.DoesNotContain("a șters 20", WindowsDeletionCounts.Row(Provider, 151, k => row.Fields.GetValueOrDefault(k)));
        Assert.Contains("programul „sterge.exe” a șters 20 de fișiere", WindowsDeletionCounts.Row(Provider, 151, k => Old("20", "25").Fields.GetValueOrDefault(k)));
        // and it is not told beside a command of that program
        Assert.DoesNotContain("„sterge.exe” a șters", All(Eleven(60, "500", "sterge.exe", desktop: "500", logged: "0")));
    }

    /// <summary>The event is in the case, but this version does not know its fields: the case is not one without a source (R30-7).</summary>
    [Fact]
    public void A_record_with_other_fields_is_said_and_is_not_an_empty_case()
    {
        TimelineEvent[] t = [Ev(WindowsDeletionCounts.Channel, 151, 60, Provider, ("NumarDeFisiere", "12"), ("Volum", "C:"))];
        var text = All(t);
        Assert.StartsWith("Nu se poate spune: singurele înregistrări din caz care arată ștergeri sunt numărători făcute de Windows, iar ele nu au putut fi folosite.", text);
        Assert.Contains("O înregistrare în care Windows numără fișierele șterse (Ntfs 151) are alte câmpuri decât cele cunoscute și nu a putut fi citită: este în cronologia cazului.", text);
        Assert.DoesNotContain("nu are nicio înregistrare dintr-o sursă care arată ștergeri", text);
        Assert.DoesNotContain("nu are nicio înregistrare dintr-o sursă care arată ștergeri", All(Eleven(60, "3", "explorer.exe", desktop: "9")));   // numbers that do not add up are a record too
        // the reopened case says the same
        var path = Path.Combine(_dir, "deletions.json");
        SavedDeletions.From(Deletions.Of(t), t, _ => null)!.Write(path);
        Assert.Equal(text, string.Join("\n", DeletionsText.Lines(SavedDeletions.ReadFile(path)!.Over(t)!, [], TimeZoneInfo.Utc)));
    }

    // ---- hostile records ----

    [Theory]
    [InlineData("3", "9", "0", "3")]                    // the folders have more than the total
    [InlineData("-5", "-5", "0", "-5")]
    [InlineData("2147483648", "1", "0", "1")]           // over 2^31
    [InlineData("999999999999" + "99999999999", "1", "0", "1")]
    [InlineData("12", "12", "0", "13")]                 // more with a name than in all
    [InlineData("12", "-1", "0", "12")]
    [InlineData("12", "1,-2", "0", "12")]
    [InlineData("12", "1,2;3", "0", "12")]
    [InlineData("doisprezece", "1", "0", "1")]
    [InlineData("+12", "1", "0", "1")]
    public void Numbers_that_cannot_be_real_are_said_and_not_used(string total, string desktop, string documents, string logged)
    {
        TimelineEvent[] t = [Eleven(60, total, "explorer.exe", desktop, documents, logged: logged)];
        var d = Deletions.Of(t);
        Assert.Empty(d.Counted.Told);
        Assert.Equal(1, d.Counted.Unusable);
        Assert.Contains("O înregistrare în care Windows numără fișierele șterse (Ntfs 151) are numere care nu pot fi reale sau nu se potrivesc între ele: nu este folosită aici", All(t));
        Assert.Contains("numerele din înregistrare nu pot fi reale", WindowsDeletionCounts.Row(Provider, 151, k => t[0].Fields.GetValueOrDefault(k)));
    }

    [Fact]
    public void The_programs_of_Windows_10_with_more_files_than_the_count_are_not_used()
    {
        var d = Deletions.Of([Ten(60, "10", "a.exe", "9"), Ten(60, "10", "b.exe", "9"), Ten(180, "10", "a.exe", "11")]);
        Assert.Empty(d.Counted.Told);
        Assert.Equal(3, d.Counted.Unusable);
    }

    [Theory]
    [InlineData("a.exe,b.exe", "1,2", "0,4", "„b.exe” (6) și „a.exe” (1)")]
    [InlineData("[a.exe, b.exe]", "[1, 2]", "[0, 4]", "„b.exe” (6) și „a.exe” (1)")]
    [InlineData("a.exe;;b.exe", "1;2;0", "0;0;4", "„b.exe” (4), „nume nescris” (2) și „a.exe” (1)")]
    [InlineData("a,b.exe,c.exe", "1,2", "0,4", "de programele scrise astfel: „a,b.exe,c.exe” (câte fișiere a șters fiecare nu se poate spune)")]   // one name has the separator in it
    [InlineData("a.exe", "1,2", "0,4", "de programele scrise astfel: „a.exe”")]
    [InlineData("a.exe,b.exe", "1,2", "4", "de programele scrise astfel: „a.exe,b.exe”")]   // lists of two lengths
    [InlineData("a.exe,b.exe", "3", "4", "de programul „a.exe,b.exe”")]                     // one number: the whole text is one name
    [InlineData("a.exe b.exe", "1,2", "0,4", "de programele scrise astfel: „a.exe b.exe”")]
    [InlineData("", "3", "4", "; programul nu este scris")]
    public void Several_programs_in_a_record_are_told_apart_only_when_the_lists_have_one_length(string names, string desktop, string documents, string said) =>
        Assert.Contains(said, All(Eleven(60, "7", names, desktop, documents)));

    [Fact]
    public void Ten_thousand_names_are_read_and_a_few_are_told()
    {
        string names = string.Join(",", Enumerable.Range(0, 10_000).Select(i => $"p{i:D5}.exe")), ones = string.Join(",", Enumerable.Repeat("1", 9_999).Append("7"));
        var c = One(Eleven(60, "10006", names, desktop: ones, documents: string.Join(",", Enumerable.Repeat("0", 10_000))));
        Assert.Equal((10_000, 20, "p09999.exe"), (c.ProgramCount, c.Programs.Count, c.Programs[0].Name));
        var text = All(Eleven(60, "10006", names, desktop: ones));
        Assert.Contains("de 10.000 de programe: „p09999.exe” (7), ", text);
        Assert.Contains(" și altele", text);
        Assert.True(text.Length < 3_000, $"{text.Length} caractere");
        Assert.True(All(Eleven(60, "7", new string('x', 1_000_000), desktop: "7")).Length < 3_000);
    }

    [Theory]
    [InlineData("=cmd|' /C calc'!A0")]
    [InlineData("exe\u202Egpj.x")]
    [InlineData("a\r\nb\tc\u0007.exe")]
    [InlineData("\u2066\u200F\uFEFF.exe")]
    public void A_hostile_name_stays_text(string name)
    {
        var e = Ten(60, "8", name, "8");
        foreach (var text in new[] { All(e), WindowsDeletionCounts.Row(Provider, 151, k => e.Fields.GetValueOrDefault(k))!, All(Eleven(60, "8", name, desktop: "8")) })
        {
            Assert.DoesNotContain(text.Replace("\n", ""), c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format);
            Assert.All(text.Split('\n'), line => Assert.True(char.IsLetterOrDigit(line[0]), line));   // no line begins as a formula
        }
    }

    [Theory]
    [InlineData("0", "până la 2026-10-01 11:00 UTC (înregistrarea nu spune de când)")]
    [InlineData("", "până la 2026-10-01 11:00 UTC (înregistrarea nu spune de când)")]
    [InlineData("-3600", "până la 2026-10-01 11:00 UTC (înregistrarea nu spune de când)")]
    [InlineData("31536000", "(intervalul scris, de 31.536.000 de secunde, este prea lung ca să fie folosit)")]
    [InlineData("1", "în secunda dinainte de")]
    [InlineData("90", "în cele 90 de secunde dinainte de")]
    [InlineData("6556", "în cele 109 minute dinainte de")]
    [InlineData("86400", "în cele aproximativ 24 de ore dinainte de")]
    [InlineData("604800", "în cele aproximativ 7 zile dinainte de")]
    public void The_interval_is_told_as_it_was_written(string seconds, string said) => Assert.Contains(said, All(Eleven(60, "7", "explorer.exe", desktop: "7", seconds: seconds)));

    [Fact]
    public void Near_a_change_of_the_clock_the_hours_are_approximate()
    {
        var count = Eleven(60, "7", "explorer.exe", desktop: "7");
        TimelineEvent Changed(double minute, string before, string after) => Sec(4616, minute, ("PreviousTime", before), ("NewTime", after), ("ProcessName", @"C:\Windows\System32\svchost.exe"));
        var text = All(count, Changed(30, "2026-10-01T09:30:00Z", "2026-10-01T10:30:00Z"));
        Assert.Contains("în aproximativ 60 de minute dinainte de aproximativ 2026-10-01 11:00 UTC (ceasul stației a fost schimbat în jurul acestui interval), 7 fișiere", text);
        Assert.Contains("aproximativ", All(count, Changed(61, "2026-10-01T12:00:00Z", "2026-10-01T11:01:00Z")));                 // just after the record
        Assert.DoesNotContain("aproximativ", All(count, Changed(30, "2026-10-01T10:30:00.01Z", "2026-10-01T10:30:00.2Z")));      // the synchronisation of every day
        Assert.DoesNotContain("aproximativ", All(count, Changed(600, "2026-10-01T18:00:00Z", "2026-10-01T20:00:00Z")));                       // hours later
    }

    [Fact]
    public void The_first_and_the_last_hours_of_the_calendar_do_not_stop_the_analysis()
    {
        TimelineEvent At(DateTimeOffset t) { var e = Eleven(0, "7", "explorer.exe", desktop: "7", seconds: "604800"); return new() { Time = Timestamp.FromUtc(t.UtcDateTime, "", "test"), Source = e.Source, EventId = e.EventId, Provider = e.Provider, EvidenceId = e.EvidenceId, Locator = e.Locator, Summary = "t", Fields = e.Fields }; }
        TimelineEvent Clock(DateTimeOffset t) => new() { Time = Timestamp.FromUtc(t.UtcDateTime, "", "test"), Source = "EventLog:Security", EventId = "4616", EvidenceId = "EV-1", Locator = "1", Summary = "t", Fields = { ["PreviousTime"] = "0001-01-01T00:00:00Z", ["NewTime"] = "9999-12-31T23:59:59Z" } };
        Assert.Contains("7 fișiere", All(At(DateTimeOffset.MinValue.AddMinutes(1)), At(DateTimeOffset.MaxValue.AddMinutes(-1)), Clock(DateTimeOffset.MinValue), Clock(DateTimeOffset.MaxValue)));
    }

    [Fact]
    public void The_same_record_imported_twice_is_told_once()
    {
        var e = Eleven(60, "7", "explorer.exe", desktop: "7");
        var again = new TimelineEvent { Time = e.Time, Source = e.Source, EventId = e.EventId, Provider = e.Provider, EvidenceId = "EV-9", Locator = e.Locator, Summary = e.Summary, Fields = e.Fields };
        Assert.Equal((1, 0), (Deletions.Of([e, again]).Counted.Told.Count, Deletions.Of([e, again]).Counted.More));
        TimelineEvent ten = Ten(60, "30", "svchost.exe", "30"), tenAgain = new() { Time = ten.Time, Source = ten.Source, EventId = ten.EventId, Provider = ten.Provider, EvidenceId = "EV-9", Locator = ten.Locator, Summary = "t", Fields = ten.Fields };
        Assert.Equal(0, Deletions.Of([ten, tenAgain]).Counted.Unusable);   // twice 30 is not 60 out of 30
        Assert.Contains("30 de fișiere au fost șterse de programul „svchost.exe”", All(ten, tenAgain));
    }

    [Fact]
    public void The_records_of_two_computers_are_not_put_together()
    {
        TimelineEvent[] t = [On(Ten(60, "30", "a.exe", "20"), "LAB-PC-01"), On(Ten(60, "30", "b.exe", "30"), "LAB-PC-02")];
        var d = Deletions.Of(t);
        Assert.Equal((2, 0), (d.Counted.Told.Count, d.Counted.Unusable));   // 20 + 30 would be more than 30
        var text = All(t);
        Assert.Contains("Pe stația „LAB-PC-01” Windows a numărat singur", text);
        Assert.Contains("Pe stația „LAB-PC-02” Windows a numărat singur", text);
        var clock = On(Sec(4616, 30, ("PreviousTime", "2026-10-01T09:30:00Z"), ("NewTime", "2026-10-01T10:30:00Z")), "LAB-PC-02");
        Assert.Equal([false, true], Deletions.Of([.. t, clock]).Counted.Told.OrderBy(c => c.Station).Select(c => c.ClockMoved));   // the clock of the other one
    }

    [Fact]
    public void Both_shapes_in_one_log_and_more_counts_than_the_report_tells()
    {
        TimelineEvent[] t = [Ten(60, "8000", "svchost.exe", "8000"), Ten(120, "9000", "svchost.exe", "9000"), Ten(180, "10", "svchost.exe", "10"), Eleven(240, "7", "explorer.exe", desktop: "7"), Eleven(300, "150", "sterge.exe", desktop: "150"), Eleven(360, "0", "explorer.exe", logged: "0")];
        var d = Deletions.Of(t);
        Assert.Equal([9000L, 7L, 150L], d.Counted.Told.Select(c => c.Total));   // by their hour; the count with a program to look at and those of the user's folders before the large ones of Windows 10
        Assert.Equal((2, 0), (d.Counted.More, d.Counted.Unusable));             // nothing deleted is nothing to tell
        Assert.Contains("Încă 2 numărători făcute de Windows sunt în cronologia cazului.", All(t));
        Assert.Contains("„sterge.exe”", Brief(t));
    }

    [Fact]
    public void Another_provider_with_the_same_number_is_not_read()
    {
        Assert.Null(WindowsDeletionCounts.Row("Microsoft-Windows-Altceva", 151, _ => "1"));
        Assert.Null(WindowsDeletionCounts.Row(Provider, 142, _ => "1"));
        Assert.Null(WindowsDeletionCounts.Row(Provider, 151, _ => null));
        Assert.Same(WindowsCounts.None, Deletions.Of([Ev("System", 151, 1, Provider, ("TotalCountDeleteFile", "5"), ("ProcessName", "a.exe"), ("CountDeleteFile", "5"))]).Counted);
    }

    // ---- the reopened case ----

    [Fact]
    public void A_reopened_case_keeps_what_the_journal_showed_and_for_how_many_files_the_program_is_written()
    {
        TimelineEvent[] live = [.. Around, Usn(10, @"…\Users\user\Desktop\a.docx"), Eleven(60, "2", "a.exe,b.exe", desktop: "1,1", logged: "1")];
        var path = Path.Combine(_dir, "deletions.json");
        SavedDeletions.From(Deletions.Of(live), live, _ => null)!.Write(path);
        string Reopened() => string.Join("\n", DeletionsText.Lines(SavedDeletions.ReadFile(path)!.Over(live)!, [], TimeZoneInfo.Utc));
        var said = All(live);
        Assert.Contains("înregistrarea spune programul numai pentru unul dintre ele (scris astfel: „a.exe, b.exe”), iar pentru celălalt nu îl spune.", said);
        Assert.Contains("care acoperă tot acest interval, arată o ștergere din aceste foldere. Diferența singură nu arată că s-a ascuns o ștergere", said);
        Assert.Equal(said, Reopened());
        // a number kept by a version that did not check whether the journal holds the interval is not told
        File.WriteAllText(path, File.ReadAllText(path).Replace("\"InJournal\"", "\"Elsewhere\""));
        Assert.DoesNotContain("acoperă tot acest interval", Reopened());
    }

    [Fact]
    public void A_reopened_case_says_the_same()
    {
        TimelineEvent[] live = [Eleven(60, "150", "sterge.exe", desktop: "150"), Ten(120, "30", "svchost.exe", "20"), Eleven(200, "3", "x", desktop: "9"), Eleven(260, "500", "sterge.exe,b.exe", desktop: "480,20", logged: "490")];
        var path = Path.Combine(_dir, "deletions.json");
        SavedDeletions.From(Deletions.Of(live), live, _ => null)!.Write(path);
        var bare = live.Select(e => new TimelineEvent { Time = e.Time, Source = e.Source, EvidenceId = e.EvidenceId, EventId = e.EventId, Locator = e.Locator, Summary = e.Summary }).ToList();
        var said = All(live);
        Assert.Contains("„sterge.exe”", said);
        Assert.Contains("cel puțin 470 de fișiere", said);
        Assert.Equal(said, string.Join("\n", DeletionsText.Lines(SavedDeletions.ReadFile(path)!.Over(bare)!, [], TimeZoneInfo.Utc)));
        Assert.Null(SavedDeletions.ReadFile(path)!.Over([.. bare.AsEnumerable().Reverse()]));   // never over another timeline
        Assert.Contains("Cazul păstrează 4 înregistrări", string.Join("\n", DeletionsText.Lines(Deletions.Of(bare), [], TimeZoneInfo.Utc)));

        var json = File.ReadAllText(path);
        foreach (var (from, to) in new[] { ("\"total\": 150", "\"total\": -150"), ("\"name\": \"sterge.exe\"", "\"name\": null"), ("\"counted_unusable\": 1", "\"counted_unusable\": -1"), ("\"countedUnusable\": 1", "\"countedUnusable\": -1") })
        {
            if (!json.Contains(from)) continue;
            File.WriteAllText(path, json.Replace(from, to));
            Assert.Throws<InvalidDataException>(() => SavedDeletions.ReadFile(path));
        }
        Assert.Contains("\"total\": 150", json);
        // a case of the version before has no counts, and it is read
        File.WriteAllText(path, """{ "schema_version": "1.0", "files": [], "fromBin": [], "commands": [], "read": [], "missing": [] }""");
        Assert.Empty(SavedDeletions.ReadFile(path)!.Over(bare)!.Counted.Told);
    }

    // ---- the row of the timeline and its meaning ----

    private sealed record Record(string Xml) : IEvtxRecord
    {
        public int Id => 151;
        public string? ProviderName => Provider;
        public string? LogName => WindowsDeletionCounts.Channel;
        public string? MachineName => "LAB-PC";
        public string? UserId => "S-1-5-18";
        public int? ProcessId => 4;
        public long? RecordId => 7;
        public long? FileTime => T0.ToFileTimeUtc();
        public DateTime? TimeCreated => T0.ToLocalTime();
        public EvtxParser.XmlOutcome ReadFields(Dictionary<string, string> fields) => EvtxParser.ReadFields(() => Xml, fields);
        public string? FormatDescription() => null;
        public void Dispose() { }
    }

    private sealed class Records(params IEvtxRecord[] records) : IEvtxReader
    {
        private readonly Queue<IEvtxRecord> _left = new(records);
        public IEvtxRecord? Read() => _left.TryDequeue(out var r) ? r : null;
        public void Dispose() { }
    }

    private const string Xml = "<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><Provider Name='Microsoft-Windows-Ntfs'/><EventID>151</EventID><Channel>Microsoft-Windows-Ntfs/Operational</Channel><Computer>LAB-PC</Computer></System>"
        + "<EventData><Data Name='VolumeCorrelationId'>{11111111-2222-3333-4444-555555555555}</Data><Data Name='VolumeNameLength'>2</Data><Data Name='VolumeName'>C:</Data><Data Name='IsBootVolume'>true</Data><Data Name='SecondsElapsed'>3600</Data>"
        + "<Data Name='TotalCountDeleteFile'>12</Data><Data Name='TotalCountDeleteFileLogged'>12</Data><Data Name='ProcessNamesArray'>explorer.exe</Data><Data Name='CountDeletesInDesktopArray'>9</Data><Data Name='CountDeletesInDocumentsArray'>3</Data></EventData></Event>";

    [Fact]
    public void The_row_of_the_timeline_is_a_sentence_and_keeps_the_fields()
    {
        var path = Path.Combine(_dir, "Ntfs.evtx");
        File.WriteAllBytes(path, EvtxTestLog.Of(EvtxTestLog.Records(1)));
        var sink = new ListSink();
        new EvtxParser(null, _ => new Records(new Record(Xml)), _ => throw new InvalidOperationException())
            .Parse(new EvidenceItem { EvidenceId = "EV-1", CaseId = "C", Source = "Copie", SourceType = "EventLog:Copie", StoredPath = path }, path, sink, default);
        var e = Assert.Single(sink.Events);
        Assert.Equal("Microsoft-Windows-Ntfs 151: Windows a numărat singur: în cele 60 de minute dinainte, 12 fișiere au fost șterse din Desktop (9) și Documente (3) de programul „explorer.exe”. " + NoFile + ".", e.Summary);
        Assert.Equal("9", e.Fields["CountDeletesInDesktopArray"]);
        Assert.Contains("12 fișiere au fost șterse din Desktop (9) și Documente (3) de programul „explorer.exe”", All(e));
    }

    [Fact]
    public void The_details_of_the_event_say_what_it_means()
    {
        var a = ForensicEventKnowledgeService.GetAssessment(new ParsedEvent { EventId = 151, ProviderName = Provider, XmlData = Xml, TimeCreated = T0 });
        Assert.Equal("Fișiere șterse, numărate de Windows", a.TitleRo);
        Assert.Contains("12 fișiere au fost șterse din Desktop (9) și Documente (3) de programul „explorer.exe”. " + NoFile, a.ThreatScenarioRo);
        var meaning = new List<string>();
        Core.Services.Details.ItemMeaning.Explain(Eleven(60, "12", "explorer.exe", desktop: "12"), meaning);
        Assert.Contains(meaning, m => m.Contains("nu spune ce fișiere și nici ce cont"));
    }
}
