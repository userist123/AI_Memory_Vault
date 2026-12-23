using System.IO;
using System.Runtime.CompilerServices;
using LogAnalyzer.Infrastructure.Parsers;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Testers T8 and reviewer R16B: every file an import does not read is named with the page that reads it, and what is said at the end is true of the import.</summary>
public sealed class LeftOutImportTests
{
    [Fact]
    public void Every_file_not_read_is_named_also_one_without_extension()
    {
        var said = MainViewModel.LeftOutFiles(["SYSTEM", "SOFTWARE", "hosts", "SincronizareDemo", "History", "A.EXE-1.pf", "nota.pdf"]);
        Assert.Contains("citite de „Investigație completă (caz)”: SYSTEM; SOFTWARE; hosts; History; A.EXE-1.pf.", said);
        Assert.Contains(".csv: SincronizareDemo; nota.pdf.", said);
        Assert.Equal("", MainViewModel.LeftOutFiles([]));
    }

    /// <summary>T11-3: a folder with registry hives, but mostly with logs, was loaded without the offer; one such file is enough now.</summary>
    [Fact]
    public void A_folder_with_something_only_the_case_reads_is_asked_about_first()
    {
        var vm = (MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));
        var asked = new List<string>();
        vm.Ask = (question, _) => { asked.Add(question); return false; };
        void Offer(params string[] files) => Assert.False(vm.TakesTheFolderToTheCase("probe", files, MainViewModel.OnlyForTheCase(files)));
        Offer("SYSTEM", "a.pf", "b.lnk", "c.evtx");
        Assert.StartsWith("Din 4 fișiere ale folderului, acest import nu citește 3, pe care le citește „Investigație completă (caz)”: SYSTEM; a.pf; b.lnk.", Assert.Single(asked));
        Offer("SYSTEM", "a.evtx", "b.evtx");
        Assert.StartsWith("Din 3 fișiere ale folderului, acest import nu citește unul, pe care îl citește „Investigație completă (caz)”: SYSTEM.", asked[1]);
        Offer("a.evtx", "b.csv", "NTUSER.DAT", "nota.pdf");
        Assert.Equal(2, asked.Count);                                  // nothing there is for the case alone
    }

    /// <summary>T11-23: these were „necitite, fiindcă acest import citește numai .evtx…”, as if nothing in the program read them. By their name, or by what is in them.</summary>
    [Fact]
    public void The_message_names_the_case_page_for_every_kind_of_file_the_case_reads()
    {
        var folder = Directory.CreateTempSubdirectory("la-case-files");
        try
        {
            string Put(string name, string content)
            {
                var file = Path.GetFullPath(Path.Combine(folder.FullName, name));
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, content);
                return file;
            }
            string[] forCase =
            [
                Put("documente/5f7b5f1e01b83767.automaticDestinations-ms", "x"), Put("documente/5f7b5f1e01b83767.customDestinations-ms", "x"), Put("text/ConsoleHost_history.txt", "whoami\n"),
                Put("text/pfirewall.log", "#Version: 1.5\n"), Put("text/setupapi.dev.log", "[Device Install Log]\n"), Put("text/hosts", "127.0.0.1 localhost\n"), Put("retea/conn.log", "#separator \\x09\n"),
                Put("sarcini/SincronizareDemo", "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\"><Actions/></Task>"),
            ];
            string[] forNobody = [Put("nota.pdf", "x"), Put("registru/SAM", "x"), Put("captura.pcap", "x"), Put("text/altceva.txt", "x")];
            var said = MainViewModel.LeftOutFiles([.. forCase, .. forNobody]);
            var (read, unread) = (said[..said.IndexOf("Necitite, fiindcă", StringComparison.Ordinal)], said[said.IndexOf("Necitite, fiindcă", StringComparison.Ordinal)..]);
            foreach (var file in forCase) Assert.Contains(Path.GetFileName(file), read);
            foreach (var file in forNobody) Assert.Contains(Path.GetFileName(file), unread);     // no parser of the case takes a SAM hive or an old capture: nothing is promised
            Assert.Equal(forCase.Order(), MainViewModel.OnlyForTheCase(MainViewModel.FilesOf(folder.FullName, out _)).Order());
        }
        finally { folder.Delete(true); }
    }

    /// <summary>T11-3: a hive on a disk is hidden and of the system, and a file of a scheduled task has no extension: the folder is read whole, and what is not gone into is named.</summary>
    [Fact]
    public void Every_file_of_a_folder_is_found_hidden_or_without_extension_and_links_are_named_not_followed()
    {
        var folder = Directory.CreateTempSubdirectory("la-folder");
        var elsewhere = Directory.CreateTempSubdirectory("la-elsewhere");
        try
        {
            string[] names = [".ascuns", "SYSTEM", "a.evtx", Path.Combine(".sub", "NTUSER.DAT"), Path.Combine(".sub", "mai jos", "SincronizareDemo")];
            foreach (var name in names)
            {
                var file = Path.Combine(folder.FullName, name);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, "x");
                if (OperatingSystem.IsWindows()) File.SetAttributes(file, FileAttributes.Hidden | FileAttributes.System);
            }
            File.WriteAllText(Path.Combine(elsewhere.FullName, "in alta parte.evtx"), "x");
            Assert.Equal(names.Order(), MainViewModel.FilesOf(folder.FullName, out var problem).Select(f => Path.GetRelativePath(folder.FullName, f)).Order());
            Assert.Equal("", problem);
            Directory.CreateSymbolicLink(Path.Combine(folder.FullName, "legatura"), elsewhere.FullName);
            Directory.CreateSymbolicLink(Path.Combine(folder.FullName, ".sub", "inapoi"), folder.FullName);
            Assert.Equal(names.Order(), MainViewModel.FilesOf(folder.FullName, out problem).Select(f => Path.GetRelativePath(folder.FullName, f)).Order());
            Assert.Contains("2 legături spre alte locuri nu au fost urmate: ", problem);
            Assert.Contains("legatura", problem);
        }
        finally
        {
            folder.Delete(true);
            elsewhere.Delete(true);
        }
    }

    [Fact]
    public void The_timeline_of_a_case_and_the_journal_are_sent_to_their_page()
    {
        var file = Path.Combine(Path.GetTempPath(), $"la-{Guid.NewGuid():N}-timeline.csv");
        try
        {
            File.WriteAllText(file, "TimeUtc,TimeSemantics,Source,EventId,Summary,EvidenceId\n2026-04-25T10:00:00Z,x,USB,1,y,EV-1\n");
            var report = new CsvImportReport();
            var rows = new TriageCsvParser().ParseArtifactAsync(file, report, default).ToBlockingEnumerable().ToList();
            Assert.Empty(rows);
            Assert.Contains("deschideți cazul cu «Deschide un caz»", report.Problem("timeline.csv"));
            Assert.False(report.UnknownColumns);
        }
        finally { File.Delete(file); }
        Assert.Equal("Îl citește „Investigație completă (caz)”", CsvImportReport.PageThatReads("jurnal-usn-volum-C.csv"));
        Assert.Null(CsvImportReport.PageThatReads("lista.csv"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("necunoscut")]
    [InlineData("2026-02-01 10:00:00")]
    public void A_first_time_that_is_empty_unreadable_or_of_another_form_does_not_hide_the_order_of_day_and_month(string first)
    {
        var file = Path.Combine(Path.GetTempPath(), $"la-{Guid.NewGuid():N}.csv");
        try
        {
            File.WriteAllText(file, "Level,Date and Time,Source,Event ID,Task Category\n"
                + $"Information,{first},s,4624,Logon\nInformation,13/02/2026 10:00:00,s,4624,Logon\nInformation,14/02/2026 10:00:00,s,4624,Logon\n");
            var report = new CsvImportReport();
            var rows = new TriageCsvParser().ParseArtifactAsync(file, report, default).ToBlockingEnumerable().ToList();
            Assert.Equal(first.StartsWith("2026", StringComparison.Ordinal) ? 3 : 2, rows.Count);
            Assert.DoesNotContain("nicio zi peste 12", report.Problem("a.csv") + string.Join(" ", report.Notes));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void One_file_refused_whole_is_not_called_some_files_imported_in_part()
    {
        Assert.StartsWith("Un fișier nu a fost importat:", MainViewModel.ImportReportText(["a.csv (CSV): nu recunosc coloanele. Din acest fișier nu este nimic în pagini."], []));
        Assert.StartsWith("Un fișier nu a fost importat complet:", MainViewModel.ImportReportText(["a.csv (CSV): 3 rânduri citite, 1 rând lăsat deoparte."], []));
    }

    [Fact]
    public void The_sentence_about_a_case_never_gets_the_problems_of_an_import()
    {
        const string about = MainViewModel.AboutTheImport + "ATENȚIE: 1 problemă la import.";
        Assert.Equal("Investigație finalizată.", MainViewModel.SayAfterAnalysis("Investigație finalizată.", "Investigație finalizată.", about));
        Assert.Equal("Analiza s-a terminat. " + about, MainViewModel.SayAfterAnalysis("Analiza s-a terminat.", "", about));
    }

    [Fact]
    public void The_quick_jump_says_how_many_pages_it_has_no_room_for()
    {
        Assert.Equal("", MainViewModel.MoreLine(MainViewModel.PaletteMaxMatches));
        Assert.Equal("și încă 3 pagini: scrieți o parte din nume.", MainViewModel.MoreLine(MainViewModel.PaletteMaxMatches + 3));
    }
}
