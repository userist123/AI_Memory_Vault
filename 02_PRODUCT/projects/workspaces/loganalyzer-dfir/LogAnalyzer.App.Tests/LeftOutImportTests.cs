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

    [Fact]
    public void A_folder_made_of_what_only_the_case_reads_is_asked_about_first()
    {
        var vm = (MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));
        var asked = new List<string>();
        vm.Ask = (question, _) => { asked.Add(question); return false; };
        Assert.False(vm.TakesTheFolderToTheCase("probe", ["SYSTEM", "a.pf", "b.lnk", "c.evtx"]));
        Assert.Contains("Din 4 fișiere ale folderului, 3 sunt", Assert.Single(asked));
        Assert.False(vm.TakesTheFolderToTheCase("probe", ["SYSTEM", "a.evtx", "b.evtx"]));
        Assert.Single(asked);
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
